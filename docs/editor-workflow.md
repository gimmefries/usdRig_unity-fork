# Working in the editor

## The example project

`Examples/RigExecBiped` is a Unity 6000.3 project with URP. Its `Packages/manifest.json` references
the package from this repository (`file:../../../Packages/com.usdcharacter.rigexec`) and lists it
under `testables`, so the package's tests show in the Test Runner.

Build the native library before opening it (see [building.md](building.md)). Without the dll the
Biped's import fails.

| Path | What it is |
| --- | --- |
| `Assets/Biped/Biped.rigexec`, `Biped.rigmesh`, `Biped.humanoid.json` | The Biped's files, made by `prepare_biped.bat` |
| `Assets/Biped/Biped_sample.unity` | The sample scene: the Biped, a floor, a light, a camera and a walk on its Animator |
| `Assets/Biped/Biped_walk.anim`, `Biped_walk.controller` | The walk, keyed on the Biped's controls, and its Animator Controller |
| `Assets/Editor/RigExecBipedSetup.cs` | The project's setup step |
| `Assets/Settings/` | The URP asset and its renderer |

The first time the project is opened in an editor session with no scene open, it opens the sample
scene.

### Rebuilding the example scene

After `prepare_biped.bat` has written new rig data, choose **Tools > RigExec > Rebuild Example
Scene**. It sets the URP asset on every quality level, re-imports `Biped.rigexec` (so its materials
are URP's), makes the sample scene again with a floor, and puts it in the build's scene list.

In batch mode:

```bat
Unity.exe -batchmode -projectPath Examples\RigExecBiped -executeMethod RigExecBipedSetup.Run -quit
```

It exits with 0, or 1 on any error.

## Adding a character

1. Add the package to the project (see [building.md](building.md#using-the-package-in-a-project)).
2. Copy `<name>.rigexec`, `<name>.rigmesh` and, if you have it, `<name>.humanoid.json` into one
   folder under `Assets`. The `.rigexec` imports as a prefab.
3. Drag the prefab into a scene.

The prefab holds:

| Object | What it is |
| --- | --- |
| `<name>` | The root, with a `RigExecPlayer` that plays the character |
| `<name>/Controls/<control>_space/<control>` | One `RigControl` per animator control; its `_space` parent is where the rig puts it |
| `<name>/Controls/.../<control>/<channel>` | One `RigChannelValue` per channel that is not a transform (`ikfk`, `footRoll`, `space`, ...) |
| `<name>/HumanoidProxy` | With a Humanoid table only: the proxy skeleton, hidden in the Hierarchy |
| Sub-assets | The `RigExecAsset` (both files' bytes), one material per slot, and `<name>Avatar` with a Humanoid table |

The meshes are made by the player when it opens the rig, as children that are not saved with the
scene.

**Messages from the import.**

- `no sidecar <name>.rigmesh beside it`: an error; nothing is imported.
- A refusal (files made with another usdRig): a warning; the character imports without its
  controls. See [troubleshooting.md](troubleshooting.md#refusals).
- `no humanoid table <name>.humanoid.json beside it, so no Humanoid Avatar`: information.
- `no Humanoid Avatar: <reason>`: a warning; the table did not fit the rig. The rest imports.

**A new bake of the same rig** imports to the same names and paths, so clips, Timeline bindings and
scene overrides that point into the character keep working.

**A character from files outside the project.** A `RigExecPlayer` can play a `.rigexec` from a path
(`Rigexec Path`, and `Sidecar Path` when the `.rigmesh` is not beside it) instead of an imported
asset. It then has no controls to pose; it is meant for tools and tests. A built player can only
use a path that exists on the machine it runs on.

## The sample scene

Select an imported `.rigexec` in the Project window and choose **Tools > RigExec > Make Sample
Scene**. Beside the asset it writes, replacing any it finds:

- `<name>_sample.unity`: the character, a directional light, a camera and trilight ambient;
- `<name>_walk.anim`: a 1.2 s walk cycle keyed on the character's controls as an animator would key
  them (control Transforms and channel fields);
- `<name>_walk.controller`: an Animator Controller with the walk, on the character's Animator.

The walk names the Biped's controls (`L_LegIK`, `R_LegIK`, `M_Body`, `M_Torso`, `M_Chest`, the arms
in FK, the eyelids and the jaw). A rig that lacks one fails with `no control <name>`.

## Posing

1. Stay in Edit mode, and turn on **Gizmos** in the Scene view. Each animator control is drawn as
   the rig draws its guide, in the guide's colour.
2. Click a guide to select its control. Clicks select the control, not the prefab root.
3. Move, rotate or scale it with Unity's tools. The rig evaluates and the mesh follows.

A control's local position, rotation and scale are its translate, rotate and scale channels in
Unity's units and axes. Behind them:

- **Ranges.** A channel is held to the rig's hard range. Drag past it and the Transform is put back
  at the limit.
- **Channels a control does not offer** stay at their defaults. Moving a control along an axis it
  has no channel for is undone at the next evaluation.
- **Rotations.** A rotation becomes the control's rotate channels in its rotation order, with the
  solution nearest the channels it had, so a turn through 180 degrees keeps going rather than
  flipping.

**Other channels** (`ikfk`, `footRoll`, `space`, `stretch`, face sliders) are fields in the
control's Inspector, under **Channels**: a slider where the rig states a range, a number otherwise.
Each is the `value` of the `RigChannelValue` child named after it, so the Animation window records
it, and a prefab instance shows it as an override. The control's rig data (path, inputs, limits,
guide) is folded away under **Rig data**.

**Controls follow the rig.** After every evaluation each control's space is moved to where the rig
puts the control: IK, space switches and constraints all move controls. The control's own values
are never changed by this, so keys stay as you set them.

**Undo** works as for any Transform or field. An undo does not reopen the rig.

## Keying

The controls are ordinary Transforms and fields, so anything that animates Transforms keys them:

- **The Animation window.** Select the character's root, create a clip, press record, and pose.
  Keys go on `Controls/<control>_space/<control>` (position, rotation, scale) and on
  `.../<control>/<channel>` (`RigChannelValue.value`).
- **Timeline.** An Animation track bound to the character's Animator.

The player evaluates after the Animator and Timeline have written their values. In Edit mode it
also evaluates just before each camera renders, so scrubbing and previewing show the pose.

## IK/FK

A limb with an IK/FK switch has two sets of controls. The switch is a channel field (`ikfk` on the
Biped's `L_Arm`, `R_Arm`, `L_Leg`, `R_Leg`).

- **Only the active half is drawn.** A control whose switch is fully on the other side has no
  effect, so its guide is not drawn and it cannot be picked. Selected anyway (from the Hierarchy),
  it is drawn, and its Inspector says it has no effect now.
- **A blend** anywhere between the ends keeps both halves drawn, the inactive one at the rig's
  faded opacity.
- **Show Inactive Controls** on the player draws the inactive half too, dimmed to the rig's
  minimum opacity, and makes it pickable.
- Hidden controls keep their values and keys.

Setting the switch does not match the halves: the limb goes to where the other half's controls
put it.

## Materials

The import makes one material per slot of the model, named after the slot, with the pipeline's
default shader and the slot's colour, roughness and metallic when the `.rigmesh` carries them.
These are sub-assets of the import and are made again at every import.

To use your own, put materials in the player's **Materials** list, one per slot, in the slot order
of the `.rigmesh` (the order of the imported materials). A slot left empty gets a default lit
material. A change in the Inspector applies at once; from code, call `ApplyMaterials()` after
changing the list. UVs are the model's, so textured materials work.

## Which usdRig

- The player's Inspector shows **Plays** "usdRig d9d84d0, .rigexec format 80", the usdRig the loaded
  library was built against. When the character's files were made with another usdRig, an error
  box above it says so in one sentence, and the character draws nothing.
- The importer's Inspector (select the `.rigexec` in the Project window) shows **Package plays**,
  and the same sentence when the import refused the files.

With no library loaded the line reads "rigexec_c is not loaded". See
[troubleshooting.md](troubleshooting.md).

## Several characters

The player's settings, each with a tooltip in the Inspector:

| Setting | Default | What it does |
| --- | --- | --- |
| Threaded | on | Spread each execute over worker threads (when Automatic Threading is off, or when evaluating on the main thread) |
| Execute Off Main Thread | on | Play mode: execute off the main thread, alongside every other player's execute. The results are collected before rendering |
| Automatic Threading | on | Off the main thread: spread each execute over the pool while one or two players execute in a frame, and run each serially on one worker from three. Off: use Threaded as set |
| Collect Next Frame | off | Off the main thread: collect the results in the next frame, before its LateUpdate, so the execute overlaps rendering and the next frame's scripts. The mesh and the controls' spaces are then drawn one frame behind |
| Update Every | 1 | Play mode: evaluate every Nth frame |
| Off Screen Update Every | 1 | Play mode: while none of the character's meshes is on screen, evaluate every Nth frame instead; 0 for not at all |
| Blend Between Evaluations | off | Play mode, evaluating less often than every frame: draw the frames between the last two evaluations blended (one evaluation behind) instead of holding the last pose |
| Normals On Gpu | off | Make the normals in a compute shader from the body points uploaded once per evaluation. Where compute shaders are not supported the CPU path stays |
| Show Controls In Play Mode | off | Draw the guides in the Scene view during Play mode too |
| Show Inactive Controls | off | See [IK/FK](#ikfk) |

Edit mode always evaluates at once, on the main thread, every time something changed. How the
threads are laid out is in [architecture.md](architecture.md#threading).

## Humanoid

With `<name>.humanoid.json` beside the `.rigexec`, the import builds a Humanoid Avatar
(`<name>Avatar`) on a hidden proxy skeleton placed on the rig's rest joints. Its T-pose has the arms
level, the legs straight and the hands flat and open, as Unity expects.

The Avatar is what the motion bake plays a Humanoid clip on. The package does not drive the
character live from an Animator playing a Humanoid clip: bake the clip onto the controls (below),
and play the baked clip.

## Baking motion

The bake turns a clip made for another skeleton into an ordinary AnimationClip on the character's
controls, one key per source frame, which opens in the Animation window and can be edited like any
other.

**Sources.**

| Source | Table | Needs |
| --- | --- | --- |
| A Kimodo clip (`.npz`, the SOMA 77-joint skeleton) | `MotionTables/kimodo_soma77.json` | The `.npz` under `Assets` (it imports as a plain asset) |
| A Unity Humanoid clip | `MotionTables/humanoid_proxy.json` | The character's Humanoid Avatar (a Humanoid table beside its `.rigexec`) |

Copy the table into `Assets`, where it imports as a TextAsset. The tables name the Biped's joints
and controls.

**Opening the window.** Right-click the `.npz` or the Humanoid clip in the Project window and
choose **RigExec > Bake Motion onto Character...**, or choose **Tools > RigExec > Bake Motion
Clip...**. The window takes the selected motion, the selected character (or the only one in the
scene), and a table of the right kind found in the project by name (`kimodo`, `humanoid_proxy`).

| Field | Default | Meaning |
| --- | --- | --- |
| Motion | the selection | A Kimodo `.npz` or a Humanoid clip in the project |
| Character | the selection | A scene instance of an imported `.rigexec`, with its controls |
| Motion table | found by name | The table for the motion's kind |
| One popup per group | the group's default | The table's choices, such as Clavicles (below) |
| Travel | InPlace | InPlace: the travel and turn come out of the pose and are written as root motion. Travel: the travel stays in the body controls |
| Sweeps | 3 | Passes over the solving stages per frame (1 to 8). The first frame starts from rest and gets three more |
| Pin feet | on | Hold planted feet where they land: from the clip's contact flags, or for a Humanoid clip from the feet's height and speed |
| Level gaze | 0 | The share of the clip's average face pitch to take out (0 to 1); its nods and looks stay |
| Clip | `<motion>_<character>.anim` beside the motion | Where to write the clip: a path under `Assets/` ending `.anim`. An existing clip there is replaced |

**Bake** writes the clip, highlights it in the Project window, and logs the frames, controls and
executes it took.

**What the clip holds.**

- The solved controls' position and rotation, one key per source frame, straight lines between.
  On the Biped: the body, chest, neck and head, the legs in IK with their pole vectors and toes,
  the clavicles, and the arms and hands in FK.
- Held channels, keyed constant, so the clip says what it relies on: the legs' `ikfk` at 1, the
  arms' at 0, the clavicles' `autoClav` as the choice sets it.
- With Travel InPlace, the root's motion as the generic root motion curves (`MotionT`, `MotionQ`):
  an Animator with Apply Root Motion moves the character with them.
- From a Kimodo clip, no finger motion: the table maps no finger joints, so the fingers stay at
  rest. A Humanoid clip drives the finger FK controls. Neither drives the face.

### The table's choices

A table can offer choices in `groups`, each made of `options`. `kimodo_soma77.json` has one group,
**Clavicles**: how the character's clavicles follow Kimodo's.

| Option | Label | What it does |
| --- | --- | --- |
| `ownClavicles` | Own rest (the default) | The clavicles keep the character's own rest slope while Kimodo's are at their default (a horizontal bone level with the shoulder), and follow Kimodo's shrugs and reaches from there. Auto clavicle is held at 0 |
| `matchClavicles` | Match Kimodo | The clavicles take Kimodo's clavicle directions: level with the shoulder at rest, so the shoulders sit higher than the character's own. Auto clavicle is held at 0. What every bake did before Own rest became the default |
| `autoClavicles` | Automatic | Kimodo's clavicles are left out: the clavicle controls stay at the rig's defaults, and the rig's auto clavicle (held at 1) lifts them as the upper arm rises. The upper arm still matches Kimodo's |

An option can set keys on named bones (such as `"match": "turn"`: the rig's bone keeps its own rest
and turns from there), leave controls out of the solve (`unsolved`), and change or add held values
(`holds`). The window shows one popup per group, with the table's default selected. From code, pass
the option names to `RigMotionBake.Bake` (`options`), or apply them with
`RigMotionTable.WithOptions`. An option the table has not, or two options of one group, are refused
with a sentence saying so.

### The record

A saved clip records what it was baked with, in its importer's `userData` (the clip's `.meta`):

```json
{"table":"kimodo_soma77.json","rootMotion":"inplace","pinFeet":true,"levelGaze":0.0,"sweeps":3,"tableOptions":["ownClavicles"]}
```

`tableOptions` lists every choice made, a group's default included. `RigMotionBake.ReadRecord(clip)`
reads it back; it returns null for a clip that records nothing. `RigMotionTable.Recorded` says which
option of each group a record was baked with; a record with no `tableOptions` at all (written before
the table had choices) reads as each group's `before` option (`matchClavicles` for the clavicles).
