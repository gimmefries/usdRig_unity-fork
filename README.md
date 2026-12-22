# usdRig_unity

The RigExec package for Unity. It plays a baked [usdRig](https://github.com/usdCharacter/usdRig)
character in Unity with the whole rig evaluating live: controls are Transforms you pose and key in
the editor, and the mesh is deformed every frame by usdRig's own USD-free runtime, loaded as a
native library. No OpenUSD is involved inside Unity.

The rig is not rebuilt in Unity. It is baked once, outside Unity, into a `.rigexec` file. A second
file beside it, the `.rigmesh`, carries what the bake does not: the render mesh (polygons, UVs,
material slots) and the control table. The package evaluates the `.rigexec` through `rigexec_c`, a
flat C API over usdRig's runtime, built from a usdRig checkout into `rigexec_c.dll`.

**Windows x64 only.** The native library is built for Windows x64 and nothing else, so the package
works in the Windows editor and in Windows x64 players. There is no macOS, Linux, mobile or console
build.

This package plays usdRig `main` at commit `d9d84d0` (`.rigexec` format 80), the commit pinned in
[`Native/SOURCE.txt`](Native/SOURCE.txt). It does not play usdRig v0.2.0 files (format 32); it
refuses them, and files from any other usdRig, in words. When usdRig's format moves, the library is
rebuilt and the characters are baked again: see
[docs/rig-preparation.md](docs/rig-preparation.md#when-usdrigs-format-moves).

```
 usdRig (outside Unity)                                  Unity (this repository)
 ----------------------                                  ---------------------------------------
 Biped_stack.usda --rigExecBake-----> Biped.rigexec -------+
                  --prepare_rig.py--> Biped.rigmesh -------+--> RigExecImporter --> prefab: player,
 MotionTables/unity_humanoid.json --> Biped.humanoid.json -+                        Controls, Avatar
 usdRig sources --build_native.bat--> rigexec_c.dll ----------> RigExecPlayer (the rig, every frame)
 Humanoid clip + MotionTables/humanoid_proxy.json ------------> motion bake --> AnimationClip
```

## What's in this repository

| Path | What it is |
| --- | --- |
| `Packages/com.usdcharacter.rigexec/` | The package ("RigExec"): runtime, editor importer and tools, EditMode tests. Unity 6000.3 or later, Windows x64, no package dependencies, URP or the built-in pipeline |
| `Native/` | `rigexec_c`: a flat C API over usdRig's `rigExecRuntime`, built from a usdRig checkout into `rigexec_c.dll`, which the package loads through P/Invoke. Also `rigexec_dump`, a console tool |
| `Native/SOURCE.txt` | The usdRig commit and `.rigexec` format the native library and the example's files are made from |
| `MotionTables/` | The Biped's Humanoid tables: `unity_humanoid.json` (Unity's Humanoid bones on the Biped's joints, for the Avatar) and `humanoid_proxy.json` (the proxy skeleton against the Biped's joints and controls, for the motion bake) |
| `Scripts/prepare_rig.py` | Writes a character's `.rigmesh` (and optionally its `.humanoid.json`) from a usdRig stage. Runs under usdRig's Python |
| `Scripts/usdrig_env.bat` | Finds usdRig's environment for the rig preparation |
| `prepare_biped.bat` | Rebuilds the example's rig data from usdRig's Biped |
| `build_native.bat` | Builds `rigexec_c.dll` and copies it into the package |
| `Examples/RigExecBiped/` | An example Unity project with the usdRig Biped: its baked files, a sample scene with a walk cycle |
| `docs/` | The documentation (see below) |

## Requirements

- Windows x64 and Unity 6000.3 or later. The example project is Unity 6000.3 with URP.
- To build the native library (it is a build product and is not committed):
  - Visual Studio 2022 with the C++ workload, and CMake 3.26 or later;
  - a usdRig checkout at `d9d84d0`, beside this repository (`..\usdRig`) or named by `RIGEXEC_ROOT`;
  - `flatc` 25.12.19, or git and a network connection for usdRig's CMake to fetch FlatBuffers.

  No OpenUSD and no Python are needed for this build.
- To make a character's files (not needed for the example, whose files are committed): a usdRig
  built with its own `bin\build_rigexec.bat` (OpenUSD 26.08 and its Python), or a usdRig bundle
  built from `main`. See [docs/rig-preparation.md](docs/rig-preparation.md).

## Quick start

```bat
git clone https://github.com/usdCharacter/usdRig ..\usdRig
git -C ..\usdRig checkout d9d84d0
build_native.bat
```

Then open `Examples\RigExecBiped` in Unity 6000.3 (Unity Hub > Add > the folder). Build the native
library before the first open: without it the import of the Biped fails.

Open the scene `Assets/Biped/Biped_sample.unity`: the Biped, a floor, a light, a camera and a
walk on its Animator. Press Play to see the walk. To pose it:

1. Leave Play mode and turn on Gizmos in the Scene view. The controls are drawn as the rig draws
   them.
2. Click a control's guide. Move or rotate it with Unity's tools. The rig evaluates and the mesh
   follows.
3. A control's other channels (`ikfk`, `footRoll`, `space`, ...) are fields in its Inspector.
4. Key the controls with the Animation window or Timeline, as you key anything else.

To use the package in another project, add it with Window > Package Manager > + > Add package from
disk (`Packages/com.usdcharacter.rigexec/package.json`), and copy `<name>.rigexec`,
`<name>.rigmesh` and, if there is one, `<name>.humanoid.json` into one folder under `Assets`.

## What works

- **Import.** A `.rigexec` with its `.rigmesh` beside it imports as a prefab: the character, one
  material per slot of the model, and every animator control as a Transform under `Controls`.
- **Posing and keying.** A control's local position, rotation and scale are its translate, rotate
  and scale channels; its other channels are fields shown in its Inspector. The character follows
  in Edit mode. The Animation window and Timeline key the controls as they key anything else.
- **Controls drawn as the rig draws them.** Guides are gizmos you click in the Scene view. A control
  on the inactive side of an IK/FK switch is not drawn and cannot be picked.
- **The model's own mesh.** Quads stay quads, with the file's UVs and material slots. Normals are
  recomputed per frame, on the CPU or in a compute shader.
- **Several characters.** Executes run off the main thread on the package's own thread pool; the
  layout is chosen per frame from how many characters execute. An update rate per character, lower
  when off screen.
- **Humanoid.** With a `.humanoid.json` beside the `.rigexec`, the import builds a Humanoid Avatar on
  a hidden proxy skeleton placed on the rig's rest joints.
- **Motion onto the controls.** A Unity Humanoid clip is baked onto the controls as an ordinary,
  editable AnimationClip: in place with root motion by default, planted feet pinned, IK legs and FK
  arms. A table can offer choices, and a saved clip records the ones it was baked with. Motion from
  another skeleton comes in through a motion reader (`RigMotionReader`, registered with
  `RigMotionBake.Register`), which the bake then treats like a Humanoid clip.
- **A built player needs nothing else.** The imported asset carries both files' bytes and the
  player opens them from memory.
- **Which usdRig, in words.** The library says which usdRig commit and `.rigexec` format it plays;
  the inspectors show it, and files made with another usdRig are refused with one plain sentence.

Units and handedness are converted in one place, `Runtime/RigSpace.cs`: rig space is Y-up,
centimetres, right-handed; Unity is metres and left-handed, so x is negated and winding reversed.

## Documentation

| Doc | Read it for |
| --- | --- |
| [docs/architecture.md](docs/architecture.md) | How the package works: modules, data flow, evaluation per frame, threading, coordinates, the `.rigmesh` format, refusals |
| [docs/building.md](docs/building.md) | Building `rigexec_c.dll`, adding the package to a project, running the tests |
| [docs/rig-preparation.md](docs/rig-preparation.md) | Baking a rig and writing its `.rigmesh`, finding usdRig, the file formats |
| [docs/editor-workflow.md](docs/editor-workflow.md) | Importing, the sample scene, posing and keying, IK/FK, several characters, Humanoid, baking motion |
| [docs/api.md](docs/api.md) | The C# API and the C API, with its threading contract |
| [docs/troubleshooting.md](docs/troubleshooting.md) | Known limits and common failures |

## Limits at a glance

- **Windows x64 only,** as said at the top. The C API and the CMake files are written to be
  portable, but the library has only been built with Visual Studio 2022.
- **One usdRig.** The library plays the `.rigexec` format of the usdRig commit it was built from.
  Files from another usdRig are refused; make them again with this one.
- **The native library is not committed.** Run `build_native.bat` first.
- **The `.rigmesh` comes from outside Unity.** `Scripts/prepare_rig.py` writes it from a usdRig
  stage. Any tool that writes the documented format will do.
- **The motion tables are for the Biped's controls.** Humanoid clips are baked onto the controls, not
  played live.
- **Base colour only.** Materials get the model's preview-surface colour, roughness and metallic,
  and the base colour image the `.rigmesh` names for a slot. Other textures can be added to the
  materials by hand; UVs are kept.
- **Smooth normals.** Normals are recomputed from the posed points every evaluation. Hard edges and
  authored normals are not kept.

## Licence

MIT, as the repository's `LICENSE`. See `NOTICE` for usdRig and for the motion tables.
