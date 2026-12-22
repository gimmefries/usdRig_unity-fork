# Preparing a rig

Everything in this page runs **outside Unity**, once per rig or whenever the rig changes. It needs
usdRig's environment: its OpenUSD build with OpenExec, its Python with the `rigexec` module, and
`rigExecBake`.

The usdRig that prepares a character must be the usdRig the package's native library was built
from (`d9d84d0`). The package refuses files made with another one.

A character needs two files, and optionally a third, in one folder:

| File | Made by | Read by |
| --- | --- | --- |
| `<name>.rigexec` | usdRig's `rigExecBake` | `rigexec_c` (the runtime) |
| `<name>.rigmesh` | `Scripts/prepare_rig.py`, or any tool that writes the format | `RigMeshFile`: the render mesh and the control table |
| `<name>.humanoid.json` | Optional. A Humanoid table, copied in by `prepare_rig.py --humanoid` | `RigHumanoid`: the proxy skeleton and its Avatar |

## The Biped

```bat
prepare_biped.bat
```

This rebuilds the example project's rig data from usdRig's `examples\biped\Biped_stack.usda`:

- `Biped.rigexec`, baked with `rigExecBake` (rig `/Biped/Rig`);
- `Biped.rigmesh`, written by `Scripts\prepare_rig.py`;
- `Biped.humanoid.json`, a copy of `MotionTables\unity_humanoid.json`.

They go into `Examples\RigExecBiped\Assets\Biped`. Unity re-imports them when the project is next
opened. Then rebuild the sample scene (Tools > RigExec > Rebuild Example Scene; see
[editor-workflow.md](editor-workflow.md#the-example-project)).

## Finding usdRig

`prepare_biped.bat` calls `Scripts\usdrig_env.bat`, which finds usdRig and sets up its environment.
It understands two kinds of usdRig:

- **A checkout built with its own `bin\build_rigexec.bat`.** The default is `..\usdRig` beside this
  repository; `RIGEXEC_ROOT` names another. usdRig's own `bin\_env.bat` gives its Python, and the
  tools come from its build tree. usdRig's build needs an OpenUSD install (OpenUSD 26.08, named by
  `USD`) and the Python it was built with (`PY`); see usdRig's README.
- **A usdRig bundle built from `main` with usdRig's packaging scripts** (`packaging/`), named by
  `RIGEXEC_BUNDLE`: its Python and tools under `app\`. usdRig publishes no Windows release of
  `main`; its only release bundle is v0.2.0, which this package does not play. A bundle carries no
  Biped, so `prepare_biped.bat` still reads the Biped's stage from a usdRig checkout of the same
  commit.

Either way it sets `USDRIG_COMMIT`: the checkout's git `HEAD`, or the `git_sha` in the bundle's
`bundle-manifest.json`. `prepare_rig.py` writes it into the `.rigmesh`.

| Variable | Meaning |
| --- | --- |
| `RIGEXEC_ROOT` | The usdRig checkout. Default `..\usdRig` |
| `RIGEXEC_BUNDLE` | A usdRig bundle built from `main`, used instead of the checkout's build |
| `RIGEXEC_BUILD_DIR`, `USD`, `PY` | usdRig's own: the build tree (default the checkout's `build\`), the OpenUSD install and its Python, read by usdRig's `bin\_env.bat` |
| `RIGEXEC_BAKE` | Another `rigExecBake.exe` to run |
| `USDRIG_COMMIT` | Set by `usdrig_env.bat`; read by `prepare_rig.py` |

Read [troubleshooting.md](troubleshooting.md#rig-preparation) before using a bundle built on
another machine: usdRig's tools look for their schema plug-in where they were built.

## Any rig, step by step

From a shell where usdRig's environment is set up (`call Scripts\usdrig_env.bat`, or usdRig's
own `bin\_env.bat`):

```bat
"%BAKE%" <stage.usda> --rig <rig prim> -o <folder>\<name>.rigexec
"%PY%" Scripts\prepare_rig.py <stage.usda> <folder> --rig <rig prim> --name <name> [--humanoid <table.json>]
```

`usdrig_env.bat` sets `BAKE` (and `PY`, and `USDRIG_COMMIT`, which `prepare_rig.py` reads). Run the
bake with `PXR_PLUGINPATH_NAME` set to `%BAKE_PLUGINS%`, as `prepare_biped.bat` does.

Keep the files together: the importer reads `<name>.rigmesh` and `<name>.humanoid.json` from beside
`<name>.rigexec`.

### `rigExecBake`

- Every attribute the rig reads becomes an **input** of the `.rigexec`, at its value at the bake
  time. The package poses by setting inputs, so `ikfk`, `space`, face sliders and every other
  channel are live.
- `--rig` picks the rig prim when the stage has more than one.
- The format is versioned. Bake with the usdRig the native library was built from.

### `prepare_rig.py`

```
python prepare_rig.py <stage.usda> <out folder> [--rig /Biped/Rig] [--name Biped] [--humanoid <table.json>]
                      [--usdrig <commit>]
```

| Argument | Default | Meaning |
| --- | --- | --- |
| `stage` | | The stage the `.rigexec` was baked from |
| `out` | | The folder to write into, beside `<name>.rigexec` |
| `--rig` | `/Biped/Rig` | The rig prim |
| `--name` | `Biped` | The character's name: `<name>.rigmesh` |
| `--humanoid` | none | A Humanoid table to copy in as `<name>.humanoid.json` |
| `--usdrig` | `USDRIG_COMMIT` | The usdRig commit `rigExecBake` was built from, written into the `.rigmesh`. Without either, `prepare_rig.py` stops: a `.rigmesh` that does not say its usdRig is refused by the package |

It runs under usdRig's Python (OpenUSD and the `rigexec` module), never inside Unity. It opens the
stage, compiles and evaluates the rig with `rigexec`, and writes:

- **every mesh the rig moves**: its polygons as authored (quads stay quads; polygons of five or
  more corners are fanned into triangles), its UVs (`primvars:st`, face-varying or per point), its
  material slots (the mesh's binding, then its material subsets over it) with each material's
  `UsdPreviewSurface` colour, opacity, roughness and metallic, and where it sits in the asset. A
  material whose surface is not a `UsdPreviewSurface` gets a neutral grey;
- **every control** the rig publishes a frame for: its channels, defaults, hard limits, rotation
  order and signs, unit scale, guide and rest frame;
- **`madeWith.usdRig`**: the usdRig commit, from `--usdrig` or `USDRIG_COMMIT`.

It prints a short JSON summary (meshes, materials, controls, points, vertices, bytes), and a note
when `<name>.rigexec` is not in the folder yet.

**Which controls are an animator's.** A control is an animator's when its guide is drawn: usdRig
draws nothing for a guide whose scale is not finite and positive on every axis, and rigs use that
to hide their internal controls. Only animator controls become Transforms in Unity.

**Which channels.** The nine transform channels (`avars:tx` to `avars:sz`) where the control has
them, then every other scalar `avars:` attribute (double, float, half, int, bool) with an authored
value or a connection. Attributes that configure a transform rather than animate it
(`rotationOrder`, `rotationSign`, `unitScaleFactor`, `defaultSpace`, `rspin`) are left out. A
channel's range is its hard limit (`customData` `limits.hard.minimum`/`maximum`). A channel driven by
a connection is marked `driven`: the runtime ignores a value set on it.

**Space.** Everything is written in the rig's asset space, as the baked file is. `prepare_rig.py`
labels the file centimetres, Y-up, right-handed, as the Biped is; it does not convert a stage in
other units or another up axis.

## File formats

### The `.rigexec` file

usdRig's baked format (FlatBuffers, with LZMA compression), written by `rigExecBake` and read by
usdRig's runtime. The package never parses it: it hands the bytes to `rigexec_c`. It is versioned
(`RigExecFormatVersion` in usdRig's `libs/rigExecBinary/format.h`: 80 at `d9d84d0`). A runtime
refuses a file of another version, and the package turns that into a sentence (see
[architecture.md](architecture.md#refusals)).

#### When usdRig's format moves

A baked `.rigexec` carries the format's number, and a library plays one format. The number has moved
before and will again: [usdRig pull request 316](https://github.com/usdCharacter/usdRig/pull/316)
proposes 81. To follow it, build the native library from the new usdRig, bake every character again
with that same usdRig, and update `Native/SOURCE.txt`
([building.md](building.md#moving-to-another-usdrig-commit)).

Until both are done, a character made with the newer usdRig imports without its controls, with one
warning. The `.rigmesh` is checked first, so the warning normally names the commit:

> hero was made with usdRig 0123456; this package plays usdRig d9d84d0, .rigexec format 80. Make
> its .rigexec and .rigmesh again with this usdRig.

Where the `.rigmesh` passes and only the `.rigexec` is newer, it names the format:

> hero was made with a newer usdRig (.rigexec format 81); this package plays usdRig d9d84d0,
> .rigexec format 80. Build the package's native library against that usdRig, or make its .rigexec
> and .rigmesh again with this one.

### The `.rigmesh` file

The render mesh and the control table, in rig space. The full layout and header are in
[architecture.md](architecture.md#the-rigmesh-format). In short: `RIGMESH1`, a uint32 header length,
4 zero bytes, a JSON header padded to 8 bytes, then little-endian arrays placed by offset from the
end of the header. The header must carry `"madeWith": {"usdRig": "<full commit>"}`; the package
refuses a `.rigmesh` without it, or with another commit than its library's.

### The Humanoid table

```json
{
  "about": "...",
  "source": "Unity Humanoid",
  "bones": [ { "human": "Hips", "joint": "hips_def" }, ... ]
}
```

Each bone pairs a `HumanBodyBones` name with a rig joint (the last element of its path). Unity's
required bones must all be there. `MotionTables/unity_humanoid.json` is the Biped's: the deform
joints Unity's Humanoid has a place for. A rig built from the Biped template can use it as it is.

### The motion tables

`MotionTables/humanoid_proxy.json` (the Humanoid proxy skeleton) maps a source skeleton onto the
Biped's deform joints and controls. It names the Biped's joints and controls, so it fits rigs built
from the Biped template. A motion reader brings tables of its own format. See
[editor-workflow.md](editor-workflow.md#baking-motion).
