# Limits and troubleshooting

## Known limits

| Limit | Why |
| --- | --- |
| **Windows x64 only** | The library has only been built with Visual Studio 2022, and the package marks `rigexec_c.dll` for Windows x64. The C API and the CMake files are written to be portable |
| **One usdRig per library** | A library plays the `.rigexec` format of the usdRig commit it was built from (`d9d84d0`, format 80). Files from another usdRig are refused, and v0.2.0 (format 32) is not supported |
| **The native library is not committed** | It is a build product. Run `build_native.bat` |
| **The `.rigmesh` comes from outside Unity** | `Scripts/prepare_rig.py` writes it from a usdRig stage, under usdRig's Python. Any tool that writes the format will do |
| **Rig space is assumed** | The `.rigmesh` must say centimetres, Y-up, right-handed, as the Biped is. `prepare_rig.py` writes that label without converting a stage in other units |
| **No face motion** | Humanoid clips drive the finger FK controls, not the face |
| **Motion tables are the Biped's** | They name the Biped's joints and controls. Another rig needs its own tables |
| **Humanoid clips are baked, not played** | The Avatar is for the bake. An Animator playing a Humanoid clip on the character does not pose it |
| **No IK/FK matching** | Setting `ikfk` flips the limb to wherever the other half's controls put it |
| **Base colour only** | Materials get the model's preview-surface colour, roughness and metallic, and the base colour image the `.rigmesh` names for a slot. UVs are kept; add other textures to the materials by hand |
| **Smooth normals** | Normals are recomputed from the posed points every evaluation. Hard edges and authored normals are not kept |
| **The sample walk is the Biped's** | Make Sample Scene keys the Biped's control names; another rig fails with `no control <name>` |
| **Plug-in movers** | A deformer usdRig plays through a library of its own, outside its built-in kernels, has no kernel in `rigexec_c`. The runtime reports it in `rxc_diagnostic` (`NativeRig.Diagnostics()`) |

## Refusals

The player's Inspector shows an error box, the console shows the sentence once per session, and the
character draws nothing:

> hero was made with an older usdRig (its .rigmesh does not say which); this package plays usdRig
> d9d84d0, .rigexec format 80. Make its .rigexec and .rigmesh again with this usdRig.

The `.rigmesh` has no `madeWith.usdRig`. Every file written before the files said so is like this,
and all of them were made with usdRig v0.2.0.

> hero was made with usdRig 0123456; this package plays usdRig d9d84d0, .rigexec format 80. Make
> its .rigexec and .rigmesh again with this usdRig.

The `.rigmesh` names another usdRig commit.

> hero was made with an older usdRig (.rigexec format 32); this package plays usdRig d9d84d0,
> .rigexec format 80. Make its .rigexec and .rigmesh again with this usdRig.

The `.rigexec` is of another format. A newer format is named as newer, and the sentence says to
build the native library against that usdRig, or to make the files again with this one.

**What to do.** Bake the `.rigexec` and write the `.rigmesh` again with the usdRig the library was
built from ([rig-preparation.md](rig-preparation.md)), and copy both over the old ones. The import
runs again, and the character gets its controls.

On import the same sentence is a warning, and the character imports without its controls. The
importer's Inspector shows it too.

## Loading the library

**`DllNotFoundException: rigexec_c`.** The library was not built, or not copied into
`Packages/com.usdcharacter.rigexec/Plugins/x86_64/`. Run `build_native.bat`, then restart Unity and
re-import the `.rigexec` (right-click > Reimport). The inspectors read "rigexec_c is not loaded"
meanwhile. The example project fails to import the Biped when it is opened before the library is
built.

**`rigexec_c is API version <n>; this package needs 3`.** The dll is older than the package. Build
it again from this repository's `Native/`.

**The inspectors show "usdRig unknown".** The library was built from usdRig sources that were not a
git checkout. Build again with `USDRIG_COMMIT` set. Such a library checks only that a `.rigmesh`
names a usdRig, not which.

**`build_native.bat` cannot copy the dll.** Unity holds a native plugin it has loaded. Close Unity,
build, and open the project again.

**The dll is not found in a player built for another platform.** It is Windows x64 only.

## Import

| Message | Cause and fix |
| --- | --- |
| `<file>.rigexec: no sidecar <file>.rigmesh beside it` | Copy the `.rigmesh` into the same folder, with the same name |
| `<path> is not a .rigmesh file (it does not start with RIGMESH1)` | Another kind of file, or a damaged one |
| `<path>: <what does not fit>; the file is cut short or not a .rigmesh of this version. Copy it again whole, or make it again.` | The header, or the array the message names, does not fit in the file. An interrupted copy is the usual cause |
| `<path> is .rigmesh version <n>; this package reads 1` | Written by a newer or older writer. Write it again with this repository's `prepare_rig.py` |
| `<path> is not in the rig space RigSpace converts from` | The header's units are not centimetres, Y-up, right-handed |
| `no humanoid table <name>.humanoid.json beside it, so no Humanoid Avatar` | Information. Copy a Humanoid table in if you want the Avatar |
| `no Humanoid Avatar: <reason>` | The table names a joint the rig does not have, or Unity found the Avatar not human. The rest of the character imports |

The four about the `.rigmesh` itself are logged as a warning, and the character imports without its
controls. The player says the same if it is given such a file.

## In the scene

| Message or symptom | Cause and fix |
| --- | --- |
| `<character> could not be opened: <reason>` in the player's Inspector | Opening failed. The console has the exception, and the reason is one of those below or the runtime's own. Fix it, then disable and enable the player |
| `<rig> does not move <points path>` | The `.rigmesh` and the `.rigexec` come from different stages or rigs. Make both from the same stage and rig prim |
| `<points path>: the rig moves <n> points, the sidecar's mesh has <m>` | The same: they come from different versions of the model |
| `execute: <reason>` | The runtime failed to evaluate. The reason is usdRig's |
| No guides in the Scene view | Turn on Gizmos. In Play mode, turn on Show Controls In Play Mode. A control on the inactive side of an IK/FK switch is not drawn (Show Inactive Controls) |
| A control will not move along an axis | It has no channel for that axis. The Transform is put back at the next evaluation |
| A control stops at a point | The channel is held to the rig's hard range |
| The mesh is grey or uses the wrong material | Materials are per slot, in the `.rigmesh`'s slot order. Fill the player's Materials list |
| A clip plays but the mesh lags a frame | Collect Next Frame is on. That is its cost |
| The character stops moving off screen | Off Screen Update Every is 0 |

## Motion bake

| Message | Cause and fix |
| --- | --- |
| `Needs a Unity Humanoid clip, a character in the scene with its controls, a motion table and a clip path under Assets/ ending .anim.` | One of those is missing. The clip and the table must be under `Assets`. With a motion reader registered, the sentence names what it takes too |
| `the table reads <format> motion; <motion> needs a <format> table` | The table is for another kind of motion. Use `humanoid_proxy.json` for a Humanoid clip |
| `no motion reader takes <path>` | `RigMotionBake.Bake` was given an asset that is neither a Humanoid clip nor a file a registered reader takes |
| `<character> has no Humanoid Avatar (its importer makes one when a humanoid table is beside it)` | Put `<name>.humanoid.json` beside the `.rigexec` and re-import |
| `<clip> is not a Humanoid clip` | The clip's rig is Generic. Set its import to Humanoid |
| `the motion table has no option <name> (...)` | An option name the table does not have |
| `<a> and <b> are both <group> choices, and a bake takes one; pick one` | Two options of one group were given |
| `<character> has no Controls` | The character imported without its controls (a refusal), or is not an imported `.rigexec` |
| `the source skeleton has no joint <name>` | The table names a joint its own skeleton (`joints`) does not have |

## Building

| Symptom | Cause and fix |
| --- | --- |
| `usdRig sources not found at <path>` | Clone usdRig beside this repository, or set `RIGEXEC_ROOT` (or `-DUSDRIG_SOURCE_DIR`) |
| `<path> is not usdRig main (no libs/rigExecEvalCore)` | The checkout is v0.2.0 or older. Check out `d9d84d0` |
| The build stops while cloning FlatBuffers | No network, or no git. Set `RIGEXEC_FLATC` to a flatc 25.12.19, or `RIGEXEC_FLATBUFFERS_SOURCE` to a FlatBuffers v25.12.19 checkout |
| A FlatBuffers version error in generated headers | The flatc is not 25.12.19. The generated headers check the exact version |
| No Visual Studio found | Install Visual Studio 2022 with the C++ workload |

## Rig preparation

**`FATAL: no schema plugin at <path>`.** usdRig's `rigExecBake.exe` and `rigExecPose.exe` (`main`
as of `d9d84d0`) have the absolute path of their build tree's schema resources compiled in
(`RIGEXEC_SCHEMA_RESOURCE_DIR` in usdRig's `CMakeLists.txt`). They exit with this message when that
folder is not there: for example, a bundle copied from the machine that built it. A tool from a
usdRig checkout built on the same machine works: build usdRig with its own `bin\build_rigexec.bat`
and point `RIGEXEC_ROOT` at it, without `RIGEXEC_BUNDLE`. Naming the schema folder on
`PXR_PLUGINPATH_NAME` does not help: the tool registers its compiled-in folder and stops when that
finds nothing, whatever else is registered. `RIGEXEC_BAKE` names another `rigExecBake.exe` to run.

**`rigExecBake` exits at once with no message (exit code -1073741515).** A dll it needs is not on
`PATH`, usually the Python that usdRig's OpenUSD build links. `usdrig_env.bat` adds the folder of
`PY` when it holds `python3.dll`; otherwise put that Python's folder on `PATH`.

**`no usdRig checkout at <path>`.** Clone usdRig beside this repository, or set `RIGEXEC_ROOT`.

**`ModuleNotFoundError: pxr` or `rigexec`.** `prepare_rig.py` must run under usdRig's Python, with
usdRig's environment set: run it through `prepare_biped.bat`, or after `call
Scripts\usdrig_env.bat` (then use `%PY%`).

**`no rig <path> in <stage>`.** Pass the rig prim with `--rig`.

**`the rig does not evaluate: <diagnostics>`.** usdRig's evaluator failed on the stage. Check it in
usdRig first.

**`<points>: polygons that do not fit its <n> points`.** A mesh's face counts and indices do not
agree with the points the rig moves.

## Tests

**Most tests are ignored.** They need reference data this repository does not include, in the folder
`RIGEXEC_TEST_DATA` names (default `<project>/RigData`). Each ignored test says what it is missing.
See [building.md](building.md#tests-that-need-data-from-outside).

**`DllNotFoundException` in every test.** Build the native library first.
