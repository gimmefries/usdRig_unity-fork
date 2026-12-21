"""Writes the files the Unity package imports beside a baked rig: the sidecar (<name>.rigmesh) and,
optionally, the Humanoid table (<name>.humanoid.json).

Runs under usdRig's own Python (its OpenUSD build with the `rigexec` module), never inside Unity:

    python prepare_rig.py <stage.usda> <out folder> [--rig /Biped/Rig] [--name Biped]
                          [--humanoid <table.json>] [--usdrig <commit>]

The .rigexec itself is baked by usdRig's rigExecBake (prepare_biped.bat runs both). This script opens
the same stage, compiles the rig with `rigexec` and writes, for every mesh the rig moves, its polygons
as authored (quads stay quads, polygons of five or more corners are fanned), its UVs (primvars:st,
face-varying or per point), its material slots with each material's UsdPreviewSurface colour,
roughness and metallic, and where it sits in the asset; then every control with its channels,
defaults, hard limits, rotation order and signs, unit scale, guide and rest frame.

Everything is in the rig's own space, as the baked file is: the Biped is Y-up, centimetres,
right-handed, polygons wound counter-clockwise seen from outside. The Unity package converts to
Unity's space where values cross into the engine (Runtime/RigSpace.cs), and nowhere else.

The header names the usdRig commit the rig files were made with ("madeWith": {"usdRig": <full commit>}):
--usdrig, else the USDRIG_COMMIT that usdrig_env.bat sets (the checkout's git HEAD, or the bundle's
bundle-manifest.json git_sha). It must be the commit rigExecBake was built from: the Unity package refuses
a .rigmesh that names no commit or another commit than its native library was built against.

The file: the 8 bytes b"RIGMESH1", a little-endian uint32 header length, 4 zero bytes, the header
(UTF-8 JSON, padded with spaces to a multiple of 8 bytes), then the arrays the header places by byte
offset from the end of the header, each little-endian and 8-byte aligned.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import shutil
import struct
import sys
from pathlib import Path

import numpy as np
from pxr import Usd, UsdGeom, UsdShade

import rigexec

MAGIC = b"RIGMESH1"
VERSION = 1
UNITS = {"length": "centimetre", "up": "y", "handedness": "right", "winding": "counter-clockwise"}
CONTROL_TYPE = "RigExecControl"
STANDARD_CHANNELS = (
    ("avars:tx", "translate"), ("avars:ty", "translate"), ("avars:tz", "translate"),
    ("avars:rx", "rotate"), ("avars:ry", "rotate"), ("avars:rz", "rotate"),
    ("avars:sx", "scale"), ("avars:sy", "scale"), ("avars:sz", "scale"),
)
# avars that configure a transform rather than animate it.
NOT_CHANNELS = {"avars:rotationOrder", "avars:rotationSign", "avars:unitScaleFactor", "avars:defaultSpace", "avars:rspin"}
SCALAR_TYPES = {"double", "float", "int", "bool", "half"}
# A material whose surface is not a UsdPreviewSurface (the Biped's eye shader) is drawn in this colour.
NEUTRAL = (0.8, 0.8, 0.8, 1.0)


def _get(prim: Usd.Prim, name: str, fallback):
    attr = prim.GetAttribute(name)
    value = attr.Get() if attr else None
    return fallback if value is None else value


# ---------------------------------------------------------------------------------------- controls

def _guide(prim: Usd.Prim) -> dict:
    opacity_attr = prim.GetAttribute("guide:displayOpacity")
    orient = _get(prim, "guide:orient", None)
    shape_attr = prim.GetAttribute("guide:shape")
    guide = {
        "shape": _get(prim, "guide:shape", "circle"),
        "authored": bool(shape_attr and shape_attr.HasAuthoredValue()),
        "drawMode": _get(prim, "guide:drawMode", "wire"),
        "planeNormal": _get(prim, "guide:planeNormal", "Y"),
        "scale": [float(_get(prim, f"guide:scale{axis}", 1.0)) for axis in "XYZ"],
        "offset": [float(v) for v in _get(prim, "guide:offset", (0.0, 0.0, 0.0))],
        "orient": ([float(orient.GetReal()), *(float(v) for v in orient.GetImaginary())]
                   if orient is not None else [1.0, 0.0, 0.0, 0.0]),
        "color": [float(v) for v in _get(prim, "guide:displayColor", (1.0, 0.85, 0.2))],
        "opacity": float(_get(prim, "guide:displayOpacity", 1.0)),
        "opacitySource": str(opacity_attr.GetConnections()[0]) if opacity_attr and opacity_attr.GetConnections() else None,
        "opacityInvert": bool(_get(prim, "guide:displayOpacityInvert", False)),
        "opacityMin": float(_get(prim, "guide:displayOpacityMin", 0.15)),
    }
    # usdRig's rule: a guide multiplier that is not finite and positive on every axis draws nothing.
    # Rigs use it to hide their internal controls, so it also says which controls are an animator's.
    guide["drawn"] = all(math.isfinite(s) and s > 0.0 for s in guide["scale"])
    if guide["shape"] == "custom":
        guide["points"] = [[float(c) for c in p] for p in _get(prim, "guide:points", [])]
        guide["counts"] = [int(n) for n in _get(prim, "guide:curveVertexCounts", [])]
    return guide


def _channels(prim: Usd.Prim) -> list[dict]:
    channels, listed = [], set()

    def add(attr: Usd.Attribute, kind: str) -> None:
        value = attr.Get()
        # usdRig states a channel's range as customData limits = {hard = {minimum, maximum}}.
        hard = (attr.GetCustomData().get("limits") or {}).get("hard") or {}
        low, high = hard.get("minimum"), hard.get("maximum")
        channels.append({"attr": attr.GetName(), "input": f"{prim.GetPath()}.{attr.GetName()}", "kind": kind,
                         "default": float(value) if value is not None else 0.0,
                         # A connection outranks an authored value: the baked runtime ignores a set on it.
                         "driven": bool(attr.GetConnections()),
                         "hasMin": low is not None, "hasMax": high is not None,
                         "min": float(low) if low is not None else 0.0, "max": float(high) if high is not None else 0.0})
        listed.add(attr.GetName())

    for name, kind in STANDARD_CHANNELS:
        attr = prim.GetAttribute(name)
        if attr and attr.IsDefined():
            add(attr, kind)
    for attr in prim.GetAttributes():
        name = attr.GetName()
        if (not name.startswith("avars:") or name in listed or name in NOT_CHANNELS
                or str(attr.GetTypeName()) not in SCALAR_TYPES):
            continue
        if attr.HasAuthoredValue() or attr.GetConnections():
            add(attr, "custom")
    return channels


def _parent_control(prim: Usd.Prim, known: set[str]) -> str:
    parent = prim.GetParent()
    while parent and not parent.IsPseudoRoot():
        if parent.GetTypeName() == CONTROL_TYPE and str(parent.GetPath()) in known:
            return str(parent.GetPath())
        parent = parent.GetParent()
    return ""


def control_table(stage: Usd.Stage, paths: list[str], rest: np.ndarray) -> list[dict]:
    """Each control with its channels and rest frame (16 numbers, row-major for row vectors, rig space)."""
    known, table = set(paths), []
    for index, path in enumerate(paths):
        prim = stage.GetPrimAtPath(path)
        guide = _guide(prim)
        table.append({
            "path": path, "name": prim.GetName(), "parent": _parent_control(prim, known), "animator": guide["drawn"],
            "guide": json.dumps(guide, sort_keys=True),
            "rotationOrder": str(_get(prim, "avars:rotationOrder", "XYZ")),
            "rotationSign": [-1.0 if float(v) < 0.0 else 1.0 for v in _get(prim, "avars:rotationSign", (1.0, 1.0, 1.0))],
            "unitScaleFactor": float(_get(prim, "avars:unitScaleFactor", 1.0)),
            # A custom guide's polylines, flat, for readers without nested arrays.
            "guidePoints": [float(c) for point in guide.get("points", []) for c in point],
            "guideCounts": [int(n) for n in guide.get("counts", [])],
            "channels": _channels(prim),
            "rest": [float(x) for x in rest[index].ravel()]})
    return table


# ------------------------------------------------------------------------------------------ meshes

def _surface(material: UsdShade.Material) -> tuple[tuple, float, float]:
    """A material's UsdPreviewSurface colour (rgb, opacity), roughness and metallic; NEUTRAL otherwise.
    Only constant inputs are read: a value a texture or another node drives keeps the input's own value."""
    shader = material.ComputeSurfaceSource()[0] if material else None
    if not shader or shader.GetIdAttr().Get() != "UsdPreviewSurface":
        return NEUTRAL, 0.5, 0.0

    def value(name: str, fallback):
        found = shader.GetInput(name)
        got = found.Get() if found else None
        return fallback if got is None else got
    color = value("diffuseColor", (0.18, 0.18, 0.18))
    return ((*(float(c) for c in color), float(value("opacity", 1.0))),
            float(value("roughness", 0.5)), float(value("metallic", 0.0)))


def _face_materials(mesh: UsdGeom.Mesh, faces: int, slot_of) -> np.ndarray:
    """The material slot of each face: the mesh's binding, then its material subsets over it."""
    material = np.full(faces, slot_of(UsdShade.MaterialBindingAPI(mesh.GetPrim()).ComputeBoundMaterial()[0]),
                       dtype=np.int64)
    for subset in UsdShade.MaterialBindingAPI(mesh.GetPrim()).GetMaterialBindSubsets():
        bound = UsdShade.MaterialBindingAPI(subset.GetPrim()).ComputeBoundMaterial()[0]
        material[np.asarray(subset.GetIndicesAttr().Get() or [], dtype=np.int64)] = slot_of(bound)
    return material


def _corner_uv(mesh: UsdGeom.Mesh, indices: np.ndarray) -> np.ndarray | None:
    """A UV per corner from primvars:st (face-varying, or per point), None where the mesh has none."""
    primvar = UsdGeom.PrimvarsAPI(mesh.GetPrim()).GetPrimvar("st")
    if not primvar or not primvar.HasValue():
        return None
    values = primvar.ComputeFlattened()
    if values is None:
        return None
    values = np.asarray(values, dtype=np.float64).reshape(-1, 2)
    interpolation = primvar.GetInterpolation()
    if interpolation == UsdGeom.Tokens.faceVarying and len(values) == len(indices):
        return values
    if interpolation in (UsdGeom.Tokens.vertex, UsdGeom.Tokens.varying):
        return values[indices]
    return None


def render_mesh(points_path: str, point_count: int, counts: np.ndarray, indices: np.ndarray,
                corner_uv: np.ndarray | None, face_material: np.ndarray, slots: int) -> dict:
    """Render vertices (a body point and a UV each, split only where a point carries more than one UV)
    and per material slot the quads and the triangles that index them."""
    uv = np.zeros((len(indices), 2), dtype=np.float32) if corner_uv is None else corner_uv.astype(np.float32)
    key = np.empty(len(indices), dtype=[("point", "<i8"), ("u", "<u4"), ("v", "<u4")])
    key["point"], key["u"], key["v"] = indices, uv[:, 0].view("<u4"), uv[:, 1].view("<u4")
    unique, first, corner_vertex = np.unique(key, return_index=True, return_inverse=True)
    corner_vertex = corner_vertex.ravel()
    start = np.concatenate([[0], np.cumsum(counts)[:-1]])
    submeshes = []
    for slot in range(slots):
        mine = face_material == slot
        quads = np.nonzero(mine & (counts == 4))[0]
        if len(quads):
            submeshes.append((slot, "quads", corner_vertex[(start[quads, None] + np.arange(4)).ravel()]))
        triangles = []
        three = np.nonzero(mine & (counts == 3))[0]
        if len(three):
            triangles.append(start[three, None] + np.arange(3))
        for polygon in np.nonzero(mine & (counts > 4))[0]:
            step = np.arange(1, counts[polygon] - 1)
            triangles.append(start[polygon] + np.stack([np.zeros_like(step), step, step + 1], axis=1))
        if triangles:
            submeshes.append((slot, "triangles", corner_vertex[np.concatenate(triangles).ravel()]))
    return {"points": points_path, "pointCount": int(point_count), "vertexPoint": unique["point"],
            "uv": uv[first], "polygonsSplit": int((counts > 4).sum()), "submeshes": submeshes}


# ------------------------------------------------------------------------------------------- write

def usdrig_commit(given: str | None) -> str:
    """The usdRig commit to stamp: `given`, else $USDRIG_COMMIT; a plain refusal when neither names one."""
    commit = (given or os.environ.get("USDRIG_COMMIT") or "").strip().lower()
    if not re.fullmatch(r"[0-9a-f]{7,40}", commit):
        raise SystemExit("no usdRig commit to write into the .rigmesh: pass --usdrig <the commit rigExecBake was built "
                         "from>, or run through prepare_biped.bat (Scripts\\usdrig_env.bat sets USDRIG_COMMIT)"
                         + (f"; {commit!r} is not a commit" if commit else ""))
    return commit


def write(path: Path, meshes: list[dict], materials: list[str], colors: list[tuple], roughness: list[float],
          metallic: list[float], controls: list[dict], rigexec_name: str, made_with: dict) -> None:
    blobs: list[bytes] = []
    offset = 0

    def place(array: np.ndarray, dtype: str) -> dict:
        nonlocal offset
        data = np.ascontiguousarray(array, dtype=dtype).tobytes()
        where = {"offset": offset, "count": int(np.asarray(array).size)}
        blobs.append(data + b"\0" * (-len(data) % 8))
        offset += len(blobs[-1])
        return where

    described = []
    for mesh in meshes:
        described.append({
            "points": mesh["points"], "pointCount": mesh["pointCount"], "vertexCount": len(mesh["vertexPoint"]),
            "vertexPoint": place(mesh["vertexPoint"], "<i4"), "uv": place(mesh["uv"], "<f4"),
            # Every mesh names the same slots, so a submesh's material indexes one list for the character.
            "materials": materials, "materialColors": [float(c) for color in colors for c in color],
            "materialRoughness": roughness, "materialMetallic": metallic,
            "polygonsSplit": mesh["polygonsSplit"], "xform": mesh["xform"],
            "submeshes": [{"material": slot, "topology": topology, **place(corners, "<i4")}
                          for slot, topology, corners in mesh["submeshes"]]})
    header = json.dumps({"version": VERSION, "rigexec": rigexec_name, "units": UNITS, "meshes": described,
                         "controls": controls, "madeWith": made_with}, separators=(",", ":")).encode("utf-8")
    header += b" " * (-len(header) % 8)
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "wb") as out:
        out.write(MAGIC + struct.pack("<I", len(header)) + b"\0" * 4 + header)
        for blob in blobs:
            out.write(blob)


def prepare(stage_path: Path, out: Path, rig_path: str, name: str, commit: str) -> dict:
    rigexec.load_schema_plugin()
    stage = Usd.Stage.Open(str(stage_path))
    if not stage or not stage.GetPrimAtPath(rig_path):
        raise SystemExit(f"no rig {rig_path} in {stage_path}")
    rig = rigexec.Rig(stage, rig_path)
    rig.publish_weight_fields = False
    rig.compile()
    pose = rig.evaluate()
    if not pose.valid:
        raise SystemExit("the rig does not evaluate: " + "; ".join(pose.diagnostics))
    asset = stage.GetPrimAtPath(rig_path).GetParent()
    xforms = UsdGeom.XformCache(Usd.TimeCode.Default())

    slots: dict[str, int] = {}
    colors, roughness, metallic = [], [], []

    def slot_of(material: UsdShade.Material) -> int:
        key = str(material.GetPath()) if material else ""
        if key not in slots:
            slots[key] = len(slots)
            color, rough, metal = _surface(material)
            colors.append(color)
            roughness.append(rough)
            metallic.append(metal)
        return slots[key]

    read = []
    for prop in sorted(str(p) for p in pose.moved_properties() if str(p).endswith(".points")):
        prim = stage.GetPrimAtPath(prop.rsplit(".", 1)[0])
        mesh = UsdGeom.Mesh(prim)
        counts = np.asarray(mesh.GetFaceVertexCountsAttr().Get(), dtype=np.int64)
        indices = np.asarray(mesh.GetFaceVertexIndicesAttr().Get(), dtype=np.int64)
        point_count = len(pose.moved_points_bytes(prop)) // 12
        if (counts < 3).any() or counts.sum() != len(indices) or (len(indices) and indices.max() >= point_count):
            raise SystemExit(f"{prop}: polygons that do not fit its {point_count} points")
        # Control and joint frames are in asset space, so meshes are placed in it too.
        matrix, _ = xforms.ComputeRelativeTransform(prim, asset)
        read.append((prop, point_count, counts, indices, _corner_uv(mesh, indices),
                     _face_materials(mesh, len(counts), slot_of), [float(matrix[r][c]) for r in range(4) for c in range(4)]))
    # The slots are known once every mesh is read: each mesh's submeshes index the character's one list.
    meshes = []
    for prop, point_count, counts, indices, uv, face_material, xform in read:
        meshes.append({**render_mesh(prop, point_count, counts, indices, uv, face_material, len(slots)), "xform": xform})
    names = [Path(key).name if key else "default" for key in slots]

    control_paths = [str(p) for p in pose.control_paths()]
    rest = np.frombuffer(pose.control_matrices_bytes(control_paths), dtype="<f8").reshape(-1, 4, 4)
    controls = control_table(stage, control_paths, rest)
    sidecar = out / f"{name}.rigmesh"
    write(sidecar, meshes, names, colors, roughness, metallic, controls, f"{name}.rigexec", {"usdRig": commit})
    return {"sidecar": str(sidecar), "meshes": len(meshes), "materials": names, "controls": len(controls),
            "animatorControls": sum(1 for c in controls if c["animator"]),
            "points": sum(m["pointCount"] for m in meshes), "vertices": sum(len(m["vertexPoint"]) for m in meshes),
            "bytes": sidecar.stat().st_size, "usdRig": commit}


def main() -> None:
    parser = argparse.ArgumentParser(prog="prepare_rig.py", description=__doc__.split("\n")[0])
    parser.add_argument("stage", type=Path, help="the stage the .rigexec was baked from")
    parser.add_argument("out", type=Path, help="the folder to write into (beside <name>.rigexec)")
    parser.add_argument("--rig", default="/Biped/Rig", help="the rig prim")
    parser.add_argument("--name", default="Biped", help="the character's name: <name>.rigmesh")
    parser.add_argument("--humanoid", type=Path, help="a Humanoid table to copy in as <name>.humanoid.json")
    parser.add_argument("--usdrig", help="the usdRig commit rigExecBake was built from (default: $USDRIG_COMMIT)")
    args = parser.parse_args()
    commit = usdrig_commit(args.usdrig)
    found = prepare(args.stage.resolve(), args.out.resolve(), args.rig, args.name, commit)
    if args.humanoid:
        shutil.copyfile(args.humanoid, args.out / f"{args.name}.humanoid.json")
        found["humanoid"] = str(args.out / f"{args.name}.humanoid.json")
    if not (args.out / f"{args.name}.rigexec").is_file():
        print(f"note: no {args.name}.rigexec in {args.out}; bake it with rigExecBake", file=sys.stderr)
    print(json.dumps(found, indent=1))


if __name__ == "__main__":
    main()
