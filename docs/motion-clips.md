# Motion clip files (`.rigmotion`)

A `.rigmotion` file is a motion clip already solved for one character: for every frame, the values its
controls' channels take, the channels held for the whole clip, and the travel taken out of the body.
The package imports it as an `AnimationClip` on that character's controls (`RigMotionImporter`). Nothing
is solved in Unity: the values become curves, made the same way as the clips the motion bake makes
(`RigClipCurves`), so one Animator plays both kinds of clip.

## Importing

Put the file beside the character's `.rigexec`, named `<character>@<clip>.rigmotion`. This follows
Unity's `model@clip` convention: the clip belongs to `<character>.rigexec` in the same folder. A file
without `@` belongs to the only `.rigexec` in its folder. Several characters' clips can share a folder.

What the import gives you:

- **The clip.** It is the main object: drag it onto an Animator Controller, or onto the character in
  the scene. Its curves key the control Transforms (`Controls/<name>_space/<name>`) and the channel
  fields, the same bindings the motion bake's clips use.
- **The clip's record.** It sits beside the clip, and the importer's Inspector shows it: the clip's
  name, its source (a file, and the prompt that generated it where one did), frames and rate, the
  table and the choices it was baked with, and the hash of the retarget calibration it was baked
  with. `RigMotionBake.ReadRecord(clip)` returns it as a `RigMotionRecord`.
- **Its own asset.** Adding, changing or removing a clip imports, or removes, that clip only. The
  clip's import depends on the character's, so the clip is imported again when the character is.

The importer has two settings:

| Setting | Default | Effect |
| --- | --- | --- |
| Travel | on | The clip's root curves become root motion (`MotionT`, `MotionQ`). The character travels when its Animator applies root motion (Apply Root Motion; the sample scene's Animator has it on). Off: the clip plays in place |
| Loop | off | Loop the clip (a walk or run cycle) |

A clip whose file has no root curves carries its travel in the body controls: it travels with either
setting, and the import says so.

The motion bake's in-place clips (`RigRootMotion.InPlace`) write the same root motion curves, made
from the same numbers, so a baked clip and an imported clip travel alike.

## The format

The file is UTF-8 JSON. All values are in the rig's own space and units: centimetres, degrees and
seconds, y up, the character facing +z with its left at +x (right-handed). Unity's conversion is
`RigSpace`'s, done at import. Curves are sampled once a frame at `frameRate`.

| Key | Meaning |
| --- | --- |
| `format`, `version` | `"rigexec-motion"`, 1. The package also reads files whose `format` is `"autorig-motion"`, the same format under an earlier id |
| `units`, `axes` | `{"length": "centimetre", "angle": "degree", "time": "second"}`, `{"up": "+y", "forward": "+z", "left": "+x", "handedness": "right"}` |
| `name`, `frameRate`, `frames` | The clip's name, frames a second, frame count |
| `scale`, `travelScale` | The rig's hip height over the source skeleton's (heights), and what the travel across the floor was scaled by: the same, or the rig's leg length over the source's when the legs were baked with Leg angles or Foot positions. The root curves are already scaled. Files without `travelScale` read it as `scale` (information) |
| `source` | `{kind, file, prompt, seed, take, guidance, duration}`: what the clip was made from. `prompt` to `guidance` are filled when it was generated |
| `options` | `{table, rootMotion, pinFeet, levelGaze, sweeps, tableOptions}`: what it was baked with (`RigMotionRecord`). `rootMotion` is `"inplace"` (travel in `root`) or `"travel"` (travel in the body). `tableOptions` lists every choice of the table; a file without it was baked before choices were recorded |
| `controls` | `[{name, path, attrs, values}]`: per control, the channels keyed (`"avars:tx"` ... `"avars:rz"`, or another channel) and their values frame-major, `values[frame * attrs.length + i]`. Channels the file does not name stay at the control's defaults |
| `holds` | `[{control, attr, value}]`: channels held for the whole clip, e.g. an IK/FK switch (`ikfk`) or `autoClav`; `control` is the control's name |
| `root` | `{x, z, turn}` or `null`: per frame, the travel taken out of the body. `x` and `z` are rig units from the first frame (scaled as the body is), `turn` is degrees about y |
| `travel` | `{distance, speed}`: the root's path length (rig units) and mean speed (rig units a second) |
| `contacts` | `{names, flags}` or `null`: the source's foot contacts, frame-major, 0 or 1 (information) |
| `calibration` | `{hash, model, offsets}` or `null`: the retarget calibration it was baked with: a short hash, and each `{control, attr, delta}`; `null` when it was baked without one |

Controls are found by `path` (the rig path, as in the `.rigmesh` control table), else by `name`. A
control or held channel that the character does not have is left out, and the import warns.
