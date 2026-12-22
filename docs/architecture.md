# Architecture

How the RigExec package turns a baked usdRig character into something you can pose, key and play in
Unity.

## The short version

usdRig evaluates rigs with OpenExec inside OpenUSD. Unity has neither, so the package does not
evaluate the USD rig. It evaluates a **baked program**:

1. usdRig's `rigExecBake` compiles the rig into a `.rigexec` file: the rig's static graph, with
   every attribute the rig reads as an **input** at its value at the bake time.
2. usdRig's `rigExecRuntime` plays that graph in plain C++17, with no OpenUSD. `rigexec_c` wraps it
   in a flat C API: set inputs, execute, read the posed points, joint frames and control frames.
   `rigexec_c.dll` is loaded by the package through P/Invoke.
3. The `.rigmesh` beside the `.rigexec` gives the render mesh (the model's polygons, UVs and
   material slots) and the control table (each control's channels, ranges, rotation order and
   guide). `Scripts/prepare_rig.py` writes it from the same stage the bake read.
4. The importer turns the pair into a prefab. The player sets the inputs from the control
   Transforms, executes, and moves the mesh.

The runtime is held to usdRig's own evaluator by usdRig's tests, and the library is built with
usdRig's floating-point flags, so the points the package draws are the points usdRig computes for
the same inputs.

## Modules

```
Packages/com.usdcharacter.rigexec/
├── package.json                     com.usdcharacter.rigexec, Unity 6000.3, no dependencies
├── Plugins/x86_64/rigexec_c.dll     the native runtime (a build product, Windows x64)
├── Runtime/                         assembly RigExec.Runtime, namespace RigExec
│   ├── Native.cs                    P/Invoke declarations of the C API; RigHandle
│   ├── NativeRig.cs                 one open rig: inputs, execute, points, joints, controls
│   ├── RigBuild.cs                  RigBuild (which usdRig the library plays), RigFiles (refusals)
│   ├── RigExecAsset.cs              an imported character: both files' bytes
│   ├── RigExecPlayer.cs             the component that plays a character
│   ├── RigExecFrame.cs              the frame's off-main-thread executes, in the player loop
│   ├── TaskPool.cs                  worker threads for the runtime's tasks and whole executes
│   ├── RigMeshFile.cs               the .rigmesh reader
│   ├── RigMeshDeformer.cs           one render mesh, moved by one of the rig's point arrays
│   ├── RigGpuNormals.cs             the deformer's compute-shader path
│   ├── Resources/RigNormals.compute
│   ├── RigControl.cs                a control as a Transform; RigControls builds them
│   ├── RigChannelValue.cs           a non-transform channel as a field
│   ├── RigChannels.cs               channels to rotations and back; RigQuaternion
│   ├── RigGuides.cs                 control guides as gizmos
│   ├── RigSpace.cs                  rig space to Unity space, the one place
│   ├── RigHumanoid.cs               the proxy skeleton and its Humanoid Avatar
│   └── RigMotion.cs                 motion tables, source clips, the solver
├── Editor/                          assembly RigExec.Editor, namespace RigExec.Editor
│   ├── RigExecImporter.cs           ScriptedImporter for .rigexec (version 5)
│   ├── RigExecInspectors.cs         the player's and the importer's inspectors
│   ├── RigControlEditor.cs          a control's channels in its Inspector
│   ├── RigExecSample.cs             Tools > RigExec > Make Sample Scene
│   ├── RigMotionBake.cs             the motion bake, its window, motion readers
│   ├── RigHumanoidSource.cs         a Humanoid clip as a motion source
│   └── RigClipCurves.cs             the curves a clip on the controls is made of
└── Tests/Editor/                    assembly RigExec.Tests, EditMode tests
```

Outside the package: `Native/` holds the C API's sources and CMake files, `MotionTables/` the
tables the bake reads, `Scripts/` the rig preparation.

## Loading

**Import.** `RigExecImporter` handles `.rigexec` files. It needs `<name>.rigmesh` beside the
`.rigexec` and depends on it, so a new `.rigmesh` re-imports the character. It:

1. keeps both files' bytes in a `RigExecAsset` sub-asset, so a player opens them from memory, in
   the editor and in a built player alike (no file paths);
2. makes one material per slot of the model, with the pipeline's default shader, in the slot's
   colour, roughness and metallic when the `.rigmesh` carries them, and with the base colour image
   it names for the slot, a file beside the `.rigexec`;
3. checks the files can be played with the loaded library (see [Refusals](#refusals)). If not, it
   stops here: the character imports without its controls, and the import logs one warning;
4. opens the rig once and builds the controls (`RigControls.Build`): under the character, a
   `Controls` object with `<name>_space/<name>` for every animator control that offers a channel
   the bake has an input for, and a `RigChannelValue` child per non-transform channel. Each control
   is placed at rest where the rig puts it, so the prefab looks right before a player has run;
5. with `<name>.humanoid.json` beside it, builds the hidden proxy skeleton and its Humanoid Avatar
   (see [Humanoid](#humanoid)).

Everything in the prefab is named after the rig: the file name for the root, the rig's control and
channel names under `Controls`. Objects are added in the rig's own order. A new bake of the same rig
imports to the same names and paths, so clips and scene overrides that point into it keep working.

**Opening.** `RigExecPlayer.Open()` runs from `OnEnable`. From the asset (or from `rigexecPath`
and `sidecarPath`, for a character that was not imported) it:

1. reads the `.rigmesh` and checks it (`RigFiles.Require`);
2. opens the `.rigexec` (`NativeRig`), threaded or not;
3. makes a channel for every channel of the control table that is not driven by a connection and
   has an input in the bake. Channels with no input are listed in `Unbaked` and skipped;
4. for each mesh of the `.rigmesh`, finds the rig's point array of that path, checks the point
   counts agree, and makes a `RigMeshDeformer` and a child object that draws it (not saved with the
   scene);
5. executes once, uploads every mesh and binds the controls under `Controls`. The controls'
   current values become the channels' values, so a scene saved posed keeps its pose.

Afterwards the player is either open, or closed with `Problem` saying why. Files the package cannot
play are refused without an exception (see [Refusals](#refusals)). Any other failure closes what was
opened, sets `Problem` and is thrown on. `Open()` can be called again once the cause is gone.

In the editor, an undo or redo of a change on a prefab instance makes Unity disable and enable the
instance's components. Closing there would open the rig again at the enable, a wait at every undo.
So during an undo the close waits for the editor's next update, and an enable before then
keeps the open rig.

## Evaluating

The player holds a value for every channel, in the rig's own units (centimetres, degrees, rig
axes). An evaluation has three parts:

1. **Gather** (main thread). Read each control Transform. One that changed is turned into its
   channels (see [Controls](#controls)), held to the rig's range; if a value was held, or a slot
   the control does not offer was moved, the Transform is written back. Read each channel field
   the same way. Channels set from code (`SetChannel`) are written onto the Transforms and fields.
   Then set, through `rxc_set_input`, only the channels whose values changed. If none did, nothing
   else happens.
2. **Execute** (any thread). `rxc_execute`; then, for each mesh whose points the execute changed
   (`rxc_points_changed`), the vertex gather and the normals; then the control frames.
3. **Finish** (main thread). Upload the meshes that changed. Place each control's space where the
   rig now puts the control (see [Controls](#controls)).

When it runs:

- **Edit mode.** In `LateUpdate`, and just before each camera renders, so the Animation window and
  Timeline preview, which write values without a player loop running, are drawn posed. All three
  parts run at once on the main thread.
- **Play mode, on the main thread** (`executeOffMainThread` off). In `LateUpdate`, after the
  Animator and Timeline have written their values. All three parts at once.
- **Play mode, off the main thread** (the default). In `LateUpdate` the player gathers and starts
  the execute on the pool (`RigExecFrame.Start`). Every player's execute runs at once. At the start
  of `PostLateUpdate`, before rendering, `RigExecFrame.Complete` waits for them, running queued
  work itself while it waits, and finishes each on the main thread. With `collectNextFrame`, the
  execute is left running through the frame's rendering and the next frame's scripts and physics,
  and `RigExecFrame.CompleteLate` finishes it at the start of the next frame's `PreLateUpdate`.
  The mesh and the controls' spaces are then drawn one frame behind the controls that posed them.

What an execute writes (the mesh vertices, the control frames) is double-buffered: until it is
finished, readers see the last finished one.

**Fewer evaluations.** In Play mode a player can evaluate every Nth frame (`updateEvery`), and
less often or not at all while none of its meshes is on screen (`offScreenUpdateEvery`). Players
are given different phases, so they do not all evaluate in the same frame. Between evaluations
the player holds its last pose, or, with `blendBetweenEvaluations`, draws the frames between its
last two evaluations blended, one evaluation behind.

An idle character costs the Transform reads only: with no changed channel there is no execute
and no upload.

## Controls

A control is two objects: `<name>_space`, the space the rig puts the control in, and `<name>`, a
`RigControl` under it. The control's own local position, rotation and scale are its translate,
rotate and scale channels, converted through `RigSpace`, so Unity's tools pose it and the
Animation window and Timeline key it.

**Channels to a Transform** (`RigControl.Local`), as usdRig composes a control
(`RigChannels`): scale first, then the rotate channels as Euler angles in the control's rotation
order (the first letter turns first), each multiplied by the control's sign for that axis (how a
mirrored limb is declared), then the translate channels times the control's unit scale factor.

**A Transform to channels.** A rotation has two Euler solutions and every whole turn of each.
`RigChannels.Angles` picks the one nearest the channels the control had, so a rotation dragged or
keyed through 180 degrees keeps going rather than flipping.

**Placing the spaces.** After every execute the player reads every control's frame
(`rxc_control_matrices`). IK, space switches and constraints all move controls. Each control's
space is set to the frame times the inverse of the control's local transform
(`RigControls.Space`), so the control lands on its frame. The animator's value is never touched:
keys stay what the animator set, and only the space follows the rig. A space is compared with the
Transform itself, so whatever else wrote it (an undo, a prefab revert) is put right at the next
placing.

**Guides.** `RigControl.OnDrawGizmos` draws the control's guide (`RigGuides`) from the guide the
`.rigmesh` describes: a unit shape placed by its plane, scale, orient and offset and then the
control's frame. Unity picks what `OnDrawGizmos` draws, so a guide is clicked to select its
control. A control is a selection base, so the click selects it and not the prefab root. Guides
are drawn in Edit mode, and in Play mode only with `showControlsInPlayMode`.

**IK/FK visibility.** A guide's opacity can follow a channel (`opacitySource`, inverted or not,
no fainter than `opacityMin`); the rig uses this for the two halves of an IK/FK switch. A control
is **inactive** when that channel is at its inactive end (0 or below after the invert): it has no
effect. An inactive control is not drawn, so it cannot be picked, unless `showInactiveControls`
is on, which draws it at the rig's minimum opacity. A blend anywhere above 0 keeps both halves
drawn. A hidden control keeps its values and keys, and a selected one is still drawn.

## Meshes

`RigMeshDeformer` holds one render mesh of the `.rigmesh`:

- **The model's polygons.** One submesh of topology Quads for each material's quads and one of
  Triangles for its triangles. Polygons of five or more corners were fanned by the rig preparation.
- **Render vertices.** Split only where a point carries more than one UV, so moved points are
  copied into render vertices with one gather (`vertexPoint`).
- **Two vertex streams.** Positions and normals in one dynamic stream, UVs in a second one written
  once.
- **Normals.** Per body point, area-weighted from the polygons around it, so a UV seam never shows
  as a crease.
- **Two halves.** `Prepare` (the gather and the normals, plain memory, safe on a worker thread)
  and `Commit` (the upload, main thread only). Nothing allocates per update.

With `normalsOnGpu`, `RigGpuNormals` takes over: `Prepare` only copies the body points, and
`Commit` uploads them once; a compute shader (`Resources/RigNormals.compute`) makes the normals in
the CPU path's face order and writes positions and normals straight into the mesh's vertex buffer.
The two paths agree to rounding. Where compute shaders are not supported, or the shader is missing,
the deformer stays on the CPU path, and `SetNormalsOnGpu` returns false.

## Threading

`rigexec_c.h` sets the contract (see [api.md](api.md#threading)): one thread at a time per rig,
different rigs on different threads freely, and an execute may hand its parallel work to the host
through `rxc_set_task_dispatch`.

**The pool.** `TaskPool.Shared` is one pool for every rig in the process: a background thread per
core but one, at least one, named `RigExec worker <n>`. It has two queues:

- **Tasks.** The pieces an execute hands out (`TaskGroup`, one per rig, counts them). The rig's
  wait returns only once all of its tasks, including tasks dispatched by tasks, have finished.
  The waiting thread runs queued tasks itself rather than sleeping, which the header allows
  because tasks never block on each other.
- **Jobs.** Whole executes (`IPoolJob`). `RigExecFrame` starts each player's execute as one. Idle
  workers take a job before a task, so every rig starts at once. A rig's wait runs tasks only,
  never another rig's whole job.

The package uses its own threads rather than Unity's job system: the runtime hands out tasks from
inside a native call, at any depth and from any of its tasks, and a job must be scheduled from the
main thread.

**The layout.** While at most two players (`RigExecFrame.SpreadUpTo`) execute in a frame, each
execute is spread over the pool. From three, each runs serially on one worker, so the characters
share the pool instead of competing for it. Two is a chosen default; the best number depends on the
machine and the rigs, and this repository has no measurements of it. The count is the
larger of the last frame's and this frame's so far. `automaticThreading` (on by default) makes
this choice; off, the player's `threaded` setting is used as set.

**The player loop.** `RigExecFrame` puts `Complete` at the start of `PostLateUpdate` and
`CompleteLate` at the start of `PreLateUpdate` the first time a player starts. A host that drives
frames itself (a batch loop, a test) calls them directly. A player that is disabled or destroyed
with an execute on the pool waits for it and drops it.

## Coordinates and units

| | Rig space | Unity space |
| --- | --- | --- |
| Up | Y | Y |
| Units | centimetres | metres |
| Handedness | right-handed | left-handed |
| Winding seen from outside | counter-clockwise | clockwise |
| Matrices | 16 doubles, row-major, row vectors (translation in elements 12 to 14) | `Matrix4x4`, column vectors |

Rig space is usdRig's asset space as baked, and both files use it. The map is a mirror across the
YZ plane and a scale: `(x, y, z)` in rig space is `(-x, y, z) / 100` in Unity space. A mirror turns
every face over, so winding is reversed with it.

`Runtime/RigSpace.cs` is the only place that converts:

- **Points** `(-x, y, z) × 0.01`; directions `(-x, y, z)`.
- **Faces.** A quad `a, b, c, d` becomes `a, d, c, b`; a triangle `a, b, c` becomes `a, c, b`.
- **Frames.** Transposed to column vectors, mirrored on both sides (the elements of row 0 and of
  column 0, except the corner, change sign), the translation scaled to metres.
- **Rotations.** The mirror keeps a turn about x and reverses turns about y and z: a rig
  quaternion `(w, x, y, z)` is Unity's `(x, -y, -z, w)`.
- **Translations** in and out, in doubles.

The `.rigmesh` header states its units, and the reader refuses a file that is not centimetres,
Y-up and right-handed.

## The `.rigmesh` format

`<name>.rigmesh` holds what the baked file does not: the render mesh and the control table.
Everything in it is in rig space. `Runtime/RigMeshFile.cs` is the reader; `Scripts/prepare_rig.py`
is the writer in this repository, and any tool that writes this format will do.

**Layout.** The 8 bytes `RIGMESH1`, a little-endian uint32 header length, 4 zero bytes, the header
(UTF-8 JSON, padded with spaces to a multiple of 8 bytes), then the arrays. The header places each
array by byte `offset` from the end of the header and its element `count`. Arrays are
little-endian and 8-byte aligned. The reader checks the header's length and every array's offset and
count against the file's size before it reads them.

**Header.**

| Key | What it holds |
| --- | --- |
| `version` | `1`. The reader refuses any other |
| `rigexec` | The `.rigexec` it belongs to, e.g. `Biped.rigexec` |
| `units` | `{"length": "centimetre", "up": "y", "handedness": "right", "winding": "counter-clockwise"}` |
| `madeWith` | `{"usdRig": "<full commit>"}`: the usdRig the rig files were made with. Required; see [Refusals](#refusals). An optional `fit` string, a key of the writer's own, is read into `RigMeshMadeWith.fit` and used for nothing; `prepare_rig.py` does not write it. Other keys are ignored |
| `meshes` | One entry per point array the rig moves (below) |
| `controls` | One entry per control the rig publishes a frame for (below) |

**A mesh.**

| Key | What it holds |
| --- | --- |
| `points` | The baked points array, e.g. `/Biped/Geom/body_geo.points` |
| `pointCount`, `vertexCount` | Body points and render vertices |
| `vertexPoint` | Array of int32: the body point each render vertex shows |
| `uv` | Array of float32: a UV per render vertex (two floats each) |
| `materials` | Material slot names. Every mesh names the same slots, one list for the character |
| `materialColors` | Optional, four floats per slot: r, g, b, opacity. The import uses r, g and b; opacity is not applied |
| `materialRoughness`, `materialMetallic` | Optional, one float per slot. Used only where `materialColors` covers the slot |
| `materialTextures` | Optional, one string per slot: the file name of the slot's base colour image, in the same folder as the `.rigexec`, or `""` for none. `prepare_rig.py` does not write it |
| `polygonsSplit` | How many polygons of five or more corners were fanned into triangles |
| `xform` | 16 doubles: the mesh to rig space, row-major for row vectors |
| `submeshes` | Per slot and topology: `material` (slot index), `topology` (`quads` or `triangles`), and an array of int32 render-vertex indices, four or three per polygon, in rig winding |

**A control.**

| Key | What it holds |
| --- | --- |
| `path`, `name` | The control's prim path and name. Names are unique within a rig |
| `parent` | The path of the nearest control above it, or empty |
| `animator` | Whether an animator poses it (its guide is drawn). Others are the rig's internal controls |
| `guide` | The guide as a JSON string: `shape`, `planeNormal`, `scale`, `offset`, `orient` (w, x, y, z), `color`, `drawn`, `opacity`, `opacitySource`, `opacityInvert`, `opacityMin` |
| `guidePoints`, `guideCounts` | A custom guide's polylines, flat |
| `rotationOrder` | `XYZ`, ...: the first letter turns first |
| `rotationSign` | Per rotate axis, -1 where a mirrored limb's channel turns backwards |
| `unitScaleFactor` | What the translate channels are multiplied by |
| `channels` | Each: `attr` (e.g. `avars:ikfk`), `input` (`<control path>.<attr>`, the baked input it sets), `kind` (`translate`, `rotate`, `scale` or `custom`), `default`, `driven` (a connection drives it, so the runtime ignores a set), `hasMin`/`min`, `hasMax`/`max` (the rig's hard range) |
| `rest` | 16 doubles: the rest frame, row-major for row vectors |

## Refusals

A `.rigexec` plays only with the usdRig format it was baked for, and a `.rigmesh` says which usdRig
commit made its rig files. The library reports its own commit and format (`rxc_usdrig_commit`,
`rxc_rigexec_format`), so neither can drift from what was built. `RigBuild` asks it once.

`RigFiles` turns a mismatch into one plain sentence:

- **`SidecarProblem`** checks the `.rigmesh` before anything is opened in the library: it must name
  a usdRig (`madeWith.usdRig`), and the same commit as the library (one a prefix of the other,
  seven characters or more). A library that does not know its own commit checks only that the
  `.rigmesh` names one.
- **`FormatProblem`** reads the library's own reason when a `.rigexec` will not open. A format
  version, or the older container, becomes a sentence that names the format; any other reason (a
  damaged file) stays an error.

`RigMeshFile.Read` refuses a damaged `.rigmesh` the same way: one that is cut short, whose header or
an array does not fit in the file, or that is of another version or in another space. The sentence
names what does not fit, with the bytes expected and found.

The sentences read like these, with the commit and format of the library in use:

> hero was made with an older usdRig (its .rigmesh does not say which); this package plays usdRig
> d9d84d0, .rigexec format 80. Make its .rigexec and .rigmesh again with this usdRig.

> hero was made with usdRig 0123456; this package plays usdRig d9d84d0, .rigexec format 80. Make
> its .rigexec and .rigmesh again with this usdRig.

> hero was made with an older usdRig (.rigexec format 32); this package plays usdRig d9d84d0,
> .rigexec format 80. Make its .rigexec and .rigmesh again with this usdRig.

A `.rigexec` of a newer format is named as newer, and the sentence says to build the native library
against that usdRig or to make the files again with this one.

What happens to such files:

- **On import,** the character comes in without its controls, and the import logs the sentence
  once, as a warning. The asset keeps it (`RigExecAsset.problem`).
- **In the inspectors,** both the player's and the importer's show it.
- **In a scene,** the player draws nothing and evaluates nothing. Its `Problem` holds the
  sentence, and the console shows it once per session, however many players and reloads.
- **In code,** `NativeRig` throws `RigFilesException` with it, and `RigFiles.Require` throws it for
  a `.rigmesh`.

## Humanoid

Unity's Humanoid needs a bone hierarchy and a T-posed description of it. The rig has neither as
such: its deform joints are many (five spine joints, four neck joints, finger cups) and it rests in
an A-pose. So `RigHumanoid.Build` makes a proxy skeleton beside the controls (`HumanoidProxy`,
hidden in the Hierarchy):

- one Transform per joint the table names (`<name>.humanoid.json`, `MotionTables/unity_humanoid.json`
  for the Biped), each parented to the nearest named joint above it;
- placed at the rig's rest joint (`rxc_joint_matrices`, kind 1) in Unity space, with no rotation.
  That is the A-pose;
- the Avatar's description is the same skeleton with the arms level, the legs straight down and
  the hands flat and open: the T-pose Unity measures muscles from.

The proxy has the character's proportions, so a Humanoid pose on it is a pose for the rig's joints.
The Avatar is a sub-asset of the import, `<name>Avatar`. It is used by the motion bake; the package
does not drive a character live from a Humanoid Animator.

## Motion

The motion bake (`Editor/RigMotionBake.cs`) turns a clip made for another skeleton into keys on the
character's controls.

- **`RigMotionTable`** pairs the source skeleton's joints with the rig's deform joints (bones) and
  says which control is solved from which joint, and how (`rotate`, `frame`, `aim`, `pole`), in
  which stage. It also names held values (an IK/FK switch, auto clavicle), the floor, the feet's
  contacts and the gaze. The code knows no joint or control by name.
- **`RigMotionClip`** is the source motion in rig space: world rotations and positions per frame
  and joint, contact flags, and the root taken out when the travel is to be root motion.
  `FromFrames` makes one from frames already in rig space. `RigHumanoidSource` plays a Humanoid clip
  on a copy of the proxy and reads it into one.
- **`RigMotionReader`** is a kind of motion the bake reads. Humanoid clips are built in; another
  package adds a reader for its own files with `RigMotionBake.Register`, and the bake window, its
  menu and `RigMotionBake.Bake` take them. See [api.md](api.md#motion-readers).
- **`RigMotionMap`** solves the controls frame by frame, stage by stage, against the rig itself:
  each stage executes the rig and moves its controls by what is left between their joints and the
  targets, measured in the spaces the rig put them in. That is repeated over a few sweeps, because
  some controls move joints they are not solved from.

Retargeting is by rest-relative world rotations. A bone's rest is matched to the source's either
along one bone, as a whole frame from landmarks, or, with `"match": "turn"`, not at all: the rig's
bone keeps its own rest where the source's is at its default and turns from there. Target positions
follow from the hips down the rig's own bone lengths, so the targets have the character's
proportions. Planted feet are pinned where they land.

A table can offer **options** in **groups**: each option sets keys on named bones, leaves controls
out of the solve (`unsolved`), changes or adds held values (`holds`) and sets the table's own leg
keys (`set`: `travel`, `knee`, `feet`, `footPin`). One option per group is
taken, the group's default where none is named (`RigMotionTable.WithOptions`). A saved clip records
what it was baked with (`RigMotionRecord`) in its importer's `userData`. See
[editor-workflow.md](editor-workflow.md#baking-motion).
