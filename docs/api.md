# API reference

The runtime is the assembly `RigExec.Runtime` (namespace `RigExec`); the editor tools are
`RigExec.Editor` (namespace `RigExec.Editor`). The tables below list the main public members; the
code's XML comments say more.

**Paths and units.** A channel is named by the baked input it sets: the control's prim path, a dot
and the attribute, for example `/Biped/Rig/Main/Shot/Aux/Controls/M_Body.avars:ty`. Values are in the
rig's own units (centimetres, degrees, rig axes) unless a member says Unity space. Frames are 16
doubles, row-major for row vectors, rig space (translation in elements 12 to 14).

## `RigExecPlayer`

`Runtime/RigExecPlayer.cs`, a `MonoBehaviour` (`[ExecuteAlways]`): plays one character.

### Fields

| Field | Type | |
| --- | --- | --- |
| `asset` | `RigExecAsset` | The imported character. The importer sets it |
| `rigexecPath` | `string` | Instead of an asset: the `.rigexec`'s file path |
| `sidecarPath` | `string` | With a path: the `.rigmesh`; empty means the `.rigexec`'s path with `.rigmesh` |
| `threaded` | `bool` | Spread each execute over worker threads (default on) |
| `executeOffMainThread` | `bool` | Play mode: execute on the pool, collected before rendering (default on) |
| `automaticThreading` | `bool` | Off the main thread: spread for one or two players, serial from three (default on) |
| `collectNextFrame` | `bool` | Off the main thread: collect at the start of the next frame's `PreLateUpdate` |
| `updateEvery` | `int` | Play mode: evaluate every Nth frame (default 1) |
| `offScreenUpdateEvery` | `int` | Play mode, no mesh on screen: every Nth frame; 0 for never (default 1) |
| `blendBetweenEvaluations` | `bool` | Draw between the last two evaluations instead of holding the last |
| `normalsOnGpu` | `bool` | Normals in a compute shader. Change it from code with `SetNormalsOnGpu` |
| `materials` | `Material[]` | One per material slot; empty slots get a default lit material |
| `showControlsInPlayMode` | `bool` | Draw the guides in Play mode too |
| `showInactiveControls` | `bool` | Draw the inactive half of an IK/FK switch, dimmed, and make it pickable |

### Properties

| Property | Type | |
| --- | --- | --- |
| `IsOpen` | `bool` | A rig is open |
| `Problem` | `string` | Why the character is not open, in words: files this package cannot play, or the failure `Open` threw; null when it opened or no files were given |
| `Rig` | `NativeRig` | The open rig. Not to be touched while `Executing` |
| `Sidecar` | `RigMeshFile` | The `.rigmesh` as read |
| `Meshes` | `IReadOnlyList<RigMeshDeformer>` | One per mesh of the `.rigmesh` |
| `ChannelCount`, `ControlCount` | `int` | Channels the player sets; controls bound |
| `ControlFrames` | `double[]` | Every control's frame from the last collected execute, in the rig's control order |
| `ShowControls` | `bool` | Whether guides are drawn now |
| `Unbaked` | `List<string>` | Channels of the control table the bake has no input for (skipped) |
| `Executing` | `bool` | An execute this player started is still on the pool |
| `ExecuteFinished` | `long` | When that execute finished (Stopwatch ticks) |
| `Executes`, `Uploads` | `int` | Counts since opened |
| `ExecuteMs`, `NormalsMs`, `UploadMs`, `ControlsMs` | `double` | The last evaluation's costs |

### Methods

| Method | |
| --- | --- |
| `void Open()` | Opens the rig and builds the meshes, as `OnEnable` does. Afterwards the player is open, or closed with `Problem` set. Files the package cannot play are refused without throwing; any other failure is thrown on after everything opened is closed |
| `void Close()` | Waits for and drops an execute on the pool, then frees the rig and the meshes |
| `void BindControls(Transform root)` | Takes the `RigControl` and `RigChannelValue` objects under `root` as the controls. Their current values become the channels' values |
| `int FindChannel(string input)` | The channel that sets `input`, -1 if none |
| `string ChannelName(int channel)` | The channel's input name |
| `double GetChannel(int channel)`, `double ChannelDefault(int channel)` | Its value now, and at the bake |
| `void SetChannel(int channel, double value)` | Sets a channel directly. The control Transforms and fields follow at the next evaluation |
| `void ResetChannels()` | Every channel back to its bake value |
| `bool Evaluate()` | Reads the controls, sets the changed channels, executes if any changed, uploads the meshes that moved and places the controls. On the calling (main) thread. Returns whether it executed |
| `bool BeginEvaluate(bool collectLate = false)` | Gathers and starts the execute on the pool; `RigExecFrame` collects it. Returns whether an execute started |
| `void CompleteEvaluate()` | Waits for this player's execute, if one is on the pool, and collects it |
| `int UpdateEveryNow()` | How often it evaluates now in Play mode: every Nth frame, 0 for not at all |
| `bool SetNormalsOnGpu(bool on)` | Returns whether every mesh is on the GPU now |
| `void SetThreaded(bool on)` | Worker threads for executes, or the calling thread |
| `void ApplyMaterials()` | Puts `materials` on the drawn meshes again, after a change from code |

### Example: posing from a script

```csharp
using RigExec;
using UnityEngine;

public class Nod : MonoBehaviour
{
    public RigExecPlayer player;
    int channel = -1;

    void Update()
    {
        if (!player.IsOpen)
            return;
        if (channel < 0)
            foreach (var control in player.GetComponentsInChildren<RigControl>())
                if (control.name == "M_Head" && control.Offers(3))      // slot 3: avars:rx
                    channel = player.FindChannel(control.inputs[3]);
        if (channel >= 0)
            player.SetChannel(channel, 10 * Mathf.Sin(Time.time * 3));
    }
}
```

The head control's Transform follows, so the pose can be seen and keyed. A channel set this way is
overwritten by anything that animates the control's Transform or field in the same frame.

## `RigExecAsset`

`Runtime/RigExecAsset.cs`, a `ScriptableObject`: an imported character.

| Member | |
| --- | --- |
| `byte[] rigexec`, `byte[] sidecar` | Both files' bytes, as imported |
| `string problem` | Why the import could not play these files; null when it could |
| `RigMeshFile ReadSidecar()` | The `.rigmesh` read from `sidecar` |

## `RigBuild`, `RigFiles`, `RigFilesException`

`Runtime/RigBuild.cs`. `RigBuild` says which usdRig the loaded library plays, asked of the library
once.

| `RigBuild` | |
| --- | --- |
| `string UsdRigCommit` | The full hash; `unknown` when the library was built from sources that were not a git checkout, or predates the query |
| `string ShortCommit` | Its first seven characters |
| `int RigexecFormat` | The `.rigexec` format the library plays; 0 when it predates the query |
| `string Library` | The library's version line (`rxc_version`); "" when it cannot be loaded |
| `string Describe()` | "usdRig d9d84d0, .rigexec format 80"; "rigexec_c is not loaded" without a library |

| `RigFiles` | |
| --- | --- |
| `string SidecarProblem(RigMeshFile sidecar, string name)` | Why a `.rigmesh`'s rig files cannot be played with this library (no `madeWith.usdRig`, or another commit), in one sentence; null when they can |
| `string FormatProblem(string reason, string name)` | The sentence for a `.rigexec` the library would not open because of its format, from the library's reason; null for any other reason |
| `void Require(RigMeshFile sidecar, string name)` | Throws `RigFilesException` when `SidecarProblem` finds one |
| `bool SameCommit(string a, string b)` | One is a prefix of the other, seven characters or more |
| `const string MakeAgain` | What every such sentence ends with |

`RigFilesException` (an `InvalidOperationException`) carries the sentence. `NativeRig` throws it for
a `.rigexec` of another format.

## `NativeRig`

`Runtime/NativeRig.cs`, `IDisposable`: one rig played by `rigexec_c`. Values are in rig space and
nothing is converted. Every call on one `NativeRig` must come from one thread at a time.

| Member | |
| --- | --- |
| `NativeRig(string path, bool threaded = false)` | Opens a `.rigexec` file |
| `NativeRig(byte[] bytes, string name, bool threaded = false)` | Opens a `.rigexec` image held in memory; `name` names it in errors |
| `static string Version` | `rxc_version()` |
| `string Path`, `int InputCount`, `int PointsCount`, `int ControlCount`, `int JointCount` | |
| `bool Threaded`, `void SetThreaded(bool)` | Hand executes to `TaskPool.Shared`, or run them on the calling thread |
| `string InputName(int)`, `int InputType(int)`, `double InputDefault(int)` | Inputs, sorted by path. Types are the C API's `RXC_*` values |
| `int FindInput(string name)` | The input's index, -1 when absent |
| `bool SetInput(int index, double value)` | A scalar input (double, float, bool, int) |
| `void ResetInputs()` | Every input back to its bake value |
| `int[] IntArray(int index)` | An int array input at its bake value (a mesh's face indices, say) |
| `bool Execute()`, `string LastError` | Evaluate the rig; the reason on failure |
| `string PointsPath(int)`, `int PointsSize(int)`, `int PointsIndex(string path)` | Point arrays, one per moved mesh property |
| `bool PointsChanged(int)` | The last execute changed this array |
| `float* PointsData(int)` | The runtime's own xyz floats, valid until the next execute or dispose (unsafe) |
| `string JointPath(int)`, `int JointMatrices(int kind, double[] output)` | Joint frames: kind 0 posed, 1 rest, 2 rest-to-pose skinning |
| `string ControlPath(int)`, `int ControlMatrices(double[] output)` | Every control's frame from the last execute |
| `string[] Diagnostics()` | Messages from the last execute |

The constructors throw `RigFilesException` for a file of another format, and
`InvalidOperationException` for a library older than C API version 3 or a file that does not open.

## Controls

`RigControl` (`Runtime/RigControl.cs`, a `MonoBehaviour`): one animator control as a Transform.

| Member | |
| --- | --- |
| `static string[] SlotAttrs`, `const int Slots` | The nine transform channels in slot order: `avars:tx` .. `avars:sz` |
| `string path` | The control's prim path |
| `string[] inputs` | The input each slot sets; empty where the control offers none |
| `double[] slotDefaults`, `hasMin`, `hasMax`, `min`, `max` | Per slot |
| `string rotationOrder`, `Vector3 rotationSign`, `double unitScaleFactor` | How the channels compose |
| `RigGuide guide` | The guide |
| `float Opacity` | The guide's opacity now |
| `bool Inactive` | Its IK/FK switch is fully on the other side: it has no effect |
| `bool Hidden` | Not drawn, so not pickable, while not selected |
| `int FrameIndex` | Its index in the player's control frames; -1 until bound |
| `bool Offers(int slot)`, `double Clamp(int slot, double value)` | |
| `void Local(double[] channels, int[] axes, out Vector3, out Quaternion, out Vector3)` | The local position, rotation and scale (Unity space) that channels tx .. sz make |
| `static bool IsInactive(RigGuide guide, double source)` | The inactive rule |

`RigControls` (static): `const string RootName` (`"Controls"`);
`Transform Build(Transform character, RigMeshFile sidecar, NativeRig rig)` makes the control
hierarchy the importer adds; `bool Space(double[] frames, int at, Vector3, Quaternion, Vector3, out
...)` gives the space that puts a control with that local transform on its frame.

`RigChannelValue` (`MonoBehaviour`): a non-transform channel. `float value`, `string input`,
`hasMin`, `hasMax`, `min`, `max`, `float Clamp(float)`.

`RigChannels` (static): `Order(string order, int[] axes)`; `RigQuaternion Rotation(int[] axes, sx,
sy, sz, rx, ry, rz)`, the rotation the rotate channels make; `Angles(RigQuaternion, int[] axes, sx,
sy, sz, double[] previous, double[] scratch)`, the rotate channels that make a rotation, nearest
`previous`. `RigQuaternion` is a Hamilton quaternion `(w, x, y, z)` in doubles.

`RigGuides` (static): `Vector3[] Shape(string shape, string planeNormal)`;
`Draw(RigGuide, float[] customPoints, int[] customCounts, double[] frames, int at)` draws a guide
with `Gizmos`; `Segments(..., List<Vector3> into)` gives its line segments in Unity space.

## Meshes

`RigMeshFile` (`Runtime/RigMeshFile.cs`): the `.rigmesh` reader.
`static RigMeshFile Read(string path)` and `Read(byte[] data, string path)`. Fields `version`,
`rigexec`, `units`, `meshes` (`RigMeshEntry[]`), `controls` (`RigControlEntry[]`), `madeWith`
(`RigMeshMadeWith`: `usdRig`). The classes mirror the header in
[architecture.md](architecture.md#the-rigmesh-format); arrays are read into
`RigMeshEntry.vertexPointIndices`, `uvs` and `RigMeshSubmesh.indices`. Every offset and count is checked
against the file's size first: a file cut short, damaged, of another version or in another space throws
`RigFilesException`, saying which block does not fit.

`RigMeshDeformer` (`IDisposable`): one render mesh.

| Member | |
| --- | --- |
| `RigMeshDeformer(RigMeshEntry entry)` | |
| `Mesh Mesh`, `string PointsPath`, `int PointCount`, `int VertexCount`, `string[] Materials` | |
| `NativeArray<Vertex> Vertices` | The last CPU-made vertices (position and normal, Unity space) |
| `static int[] SubmeshMaterials(RigMeshEntry)` | The material slot each submesh draws with |
| `bool UseGpu(bool on)`, `bool OnGpu` | The compute-shader path; false where it is not supported |
| `void Update(float* points)` | `Prepare` then `Commit` |
| `void Prepare(float* points)` | Normals and the gather, into its own memory. Any thread |
| `void Commit()` | The upload. Main thread |
| `void Settle()`, `void KeepPrevious()`, `void BlendPrepared(float t)`, `void Blend(float t)`, `bool CanBlend` | Blending between the last two evaluations |
| `int Updates`, `double NormalsMs`, `double UploadMs` | |

`RigGpuNormals`: the compute-shader path. `static bool Supported`; `static RigGpuNormals
Create(...)` returns null where it cannot run.

## The frame and the pool

`RigExecFrame` (static): the frame's off-main-thread executes.

| Member | |
| --- | --- |
| `void Complete()` | Waits for every started execute and collects each on the main thread. In the player loop at the start of `PostLateUpdate`. A failed execute throws here, after the others are collected |
| `void CompleteLate()` | The same for executes collected late. At the start of `PreLateUpdate` |
| `const int SpreadUpTo` | 2: the most players in a frame for which each execute is spread over the pool |
| `bool SpreadNow` | Whether an execute started now should be spread |
| `int Pending` | Players whose execute is on the pool now |
| `ReadyMs`, `WaitMs`, `CollectMs`, `LateWaitMs`, `LateCollectMs`, `Collected`, `CollectedTotal` | The last frame's timings and counts |

`TaskPool` (`IDisposable`): `static TaskPool Shared` (a thread per core but one), `TaskPool(int
threadCount)`, `int ThreadCount`, `void Start(IPoolJob job)` (run a whole job on a worker; `Run`
must not throw), `bool RunAny()` (run one queued job or task on this thread). `TaskGroup` counts
one rig's tasks; `NativeRig.SetThreaded` makes one.

## `RigSpace`

`Runtime/RigSpace.cs` (static): the one place rig space meets Unity space.

| Member | |
| --- | --- |
| `const float MetresPerUnit` (0.01), `const double UnitsPerMetre` (100) | |
| `Vector3 Point(float x, float y, float z)` | `(-x, y, z) × 0.01` |
| `Vector3 Direction(float x, float y, float z)` | `(-x, y, z)` |
| `void Quad(a, b, c, d, int[] output, int at)`, `void Triangle(a, b, c, int[] output, int at)` | Corners in Unity's winding |
| `Matrix4x4 Frame(double[] values, int offset = 0)` | A rig frame as a Unity matrix |
| `Vector3 TranslationOut(double x, double y, double z)`, `void TranslationIn(Vector3 metres, double[] rig)` | |
| `Quaternion RotationOut(RigQuaternion)`, `RigQuaternion RotationIn(Quaternion)` | |

## Humanoid

`RigHumanoid` (static): `const string ProxyName` (`"HumanoidProxy"`);
`Avatar Build(Transform root, NativeRig rig, RigHumanoidTable table, out Transform proxy)` builds
the proxy under the character's root from the rig's rest joints and makes its Avatar. It throws if a
joint is missing or Unity finds the Avatar not human.

`RigHumanoidTable`: `about`, `source`, `bones` (`RigHumanoidBone[]`: `human`, a `HumanBodyBones`
name; `joint`, a rig joint's name); `static RigHumanoidTable FromJson(string)`.

## Motion

`Runtime/RigMotion.cs`.

| `RigMotionTable` | |
| --- | --- |
| `static RigMotionTable FromJson(string json)` | |
| fields | `about`, `source`, `format` (`unity-humanoid` for Humanoid clips; a motion reader names its own), `rigUnitsPerSourceUnit`, `frameRate`, `joints`, `parents`, `hips`, `ground`, `targetGround`, `contacts`, `bones`, `controls`, `holds`, `gaze`, `gazeNeck`, `travel`, `knee`, `feet`, `footPin`, `options`, `groups`, `applied` |
| `RigMotionTable WithOptions(IEnumerable<string> names)` | A copy with the options applied: bone keys set, controls left out of the solve, holds changed or added, the table's leg keys set. `applied` lists every choice made. No names: the table's defaults |
| `string[] CheckOptions(IEnumerable<string> names)` | The names as options of the table, in its order. An unknown option, or two of one group, throws `ArgumentException` saying so |
| `string[] Chosen(IEnumerable<string> names)` | Every choice the names make, a group's default where they name none |
| `Dictionary<string, string> Recorded(string[] tableOptions)` | Which option of each group a record was baked with. Null `tableOptions` (an old record) gives each group's `before` |
| `static string Match(RigMotionBone bone)` | `source` (the default) or `turn` |

`RigMotionOption` (`name`, `group`, `default`, `label`, `about`, `bones`, `unsolved`, `holds`, `set`),
`RigMotionSet` (`travel`, `knee`, `feet`, `footPin`), `RigMotionGroup` (`name`, `label`, `before`,
`about`), `RigMotionBone`, `RigMotionBoneKeys`,
`RigMotionControl`, `RigMotionHold` and `RigMotionContact` mirror the table's JSON.

`RigMotionRecord`: what a bake was made with, as a saved clip's importer `userData` holds it:
`table`, `rootMotion` (`inplace` or `travel`), `pinFeet`, `levelGaze`, `sweeps`, `tableOptions`, then
`name`, `source`, `prompt`, `frames`, `frameRate`, `calibration`, `scale` and `travelScale`.
`static RigMotionRecord FromJson(string)` returns null for none.

`RigRootMotion`: `Travel` (the travel stays in the body controls) or `InPlace` (it comes out, as
root motion).

`RigMotionClip`: a source motion in rig space (Y-up, centimetres, right-handed).
`static FromFrames(RigMotionTable table, double frameRate, RigQuaternion[] rotations, double[] positions,
bool[] contacts, double[] root, RigRootMotion rootMotion)`: each joint's world rotation per frame
(`[frame * joints + joint]`, identity at the source's rest), its world position (3 values per
rotation), one contact flag per frame and entry of the table's `contacts` (or null), and per frame
the root's x, z and turn about the vertical in degrees. `static bool[] FindContacts(table,
positions, frameRate)` finds planted frames from the contact joints' height and speed.

`RigMotionMap`: the solver. `RigMotionMap(NativeRig rig, Transform controlsRoot, RigMotionTable
table)`; `PinFeet`, `LevelGaze`; `Prepare(RigMotionClip)`; `Solve(int frame, int sweeps)`, after which
`Controls[i].channels` hold the solved channels; `Targets(int frame)`, `Reset()`; `Executes`,
`Scale`, `TravelScale`.

## Editor

Namespace `RigExec.Editor`.

| Type | |
| --- | --- |
| `RigExecImporter` | `ScriptedImporter` for `.rigexec`, version 5 |
| `RigExecPlayerEditor`, `RigExecImporterEditor` | The inspectors that show `RigBuild.Describe()` and the refusal |
| `RigExecSample` | `static string MakeSampleScene(string rigexec)` returns the scene's path; `static AnimationClip WalkClip(GameObject character)`; `const float Cycle` (1.2 s) |
| `RigMotionBake` | The bake, below |
| `RigMotionBakeWindow` | Its window: `static void Open(Object selected)` |
| `RigMotionReader` | A kind of motion the bake reads, below |
| `RigClipCurves` | The curves a clip on the controls is made of: `Control`, `Field`, `Hold`, `Root` |
| `RigHumanoidSource` | `static Avatar AvatarOf(GameObject character)`; `static RigMotionClip Read(GameObject character, AnimationClip clip, RigMotionTable table, RigRootMotion rootMotion)` |

| `RigMotionBake` | |
| --- | --- |
| `Result Bake(GameObject character, Object motion, string tableJson, RigRootMotion rootMotion, int sweeps = 3, bool pinFeet = true, double levelGaze = 0, IEnumerable<string> options = null)` | Reads a project asset with the reader that takes it and solves it on a scene instance; writes nothing. A table of another format than the reader's is refused |
| `Result Bake(GameObject character, RigMotionClip source, RigRootMotion rootMotion, string name, int sweeps = 3, bool pinFeet = true, double levelGaze = 0)` | Solves a source already read, with its table as it is |
| `Result BakeHumanoid(GameObject character, AnimationClip humanoid, string tableJson, ...)` | The same for a Humanoid clip, played on the character's proxy |
| `AnimationClip BakeToAsset(GameObject character, Object motion, ...)`, `AnimationClip BakeHumanoidToAsset(...)` | Bake and save at `clipPath`, with the record in its importer's `userData`. `tableName` is recorded as `table` |
| `AnimationClip Save(GameObject character, string from, Result result, string clipPath)` | Saves a result read some other way (a file outside the project, say); `from` is recorded as `source` |
| `void RootCurves(Result result, out double[] x, out double[] z, out double[] turn)` | The travel taken out of the pose, as written to the root motion curves |
| `void Register(RigMotionReader reader)`, `IReadOnlyList<RigMotionReader> Readers`, `RigMotionReader ReaderFor(Object motion)` | Adds a reader (one of the same type is replaced); the readers, the Humanoid one first; the one that takes an asset, or null |
| `RigMotionRecord ReadRecord(AnimationClip clip)` | The record a saved clip carries; null for none. Registered record readers are asked first |
| `void RegisterRecordReader(Func<string, RigMotionRecord> read)` | For an importer that keeps a clip's record in a sub-asset: from the clip's asset path to its record, or null when the clip is not its own |

`Result` holds the `clip`, the `source`, the `map`, the solved `channels` and the `targets` per
frame, the `seconds` and `executes` it took, and the `record`.

### Motion readers

`RigMotionReader` (abstract) is a kind of motion the bake reads. Unity Humanoid clips are one, built
in. Another skeleton's files come in through a reader of their own:

| Member | |
| --- | --- |
| `string Format` | The table format it reads (a table's `format`) |
| `string Takes` | What it takes, in a few words for the bake window ("a Unity Humanoid clip") |
| `bool Accepts(Object motion)` | Whether a project asset is one it reads |
| `string TableSearch` | Optional: an `AssetDatabase` search that finds its tables, the window's first guess |
| `RigMotionClip Read(GameObject character, Object motion, RigMotionTable table, RigRootMotion rootMotion)` | The motion on the table's skeleton, usually through `RigMotionClip.FromFrames`. The table's options are applied already |

```csharp
sealed class MyReader : RigMotionReader
{
    public override string Format => "my-format";
    public override string Takes => "a .my clip";
    public override string TableSearch => "t:TextAsset my_table";
    public override bool Accepts(UnityEngine.Object motion) =>
        AssetDatabase.GetAssetPath(motion).EndsWith(".my");
    public override RigMotionClip Read(GameObject character, UnityEngine.Object motion,
                                       RigMotionTable table, RigRootMotion rootMotion) =>
        RigMotionClip.FromFrames(table, table.frameRate, /* rotations, positions, contacts, root */ rootMotion);
}

[InitializeOnLoad]
static class MyReaderRegistration
{
    static MyReaderRegistration() => RigMotionBake.Register(new MyReader());
}
```

Once registered, the bake window, its menu, `RigMotionBake.Bake` and `BakeToAsset` take the reader's
files.

## The C API

`Native/include/rigexec_c.h`, API version 3 (`RXC_API_VERSION`, `rxc_api_version()`). One `rxc_rig`
plays one baked rig. Strings are UTF-8 and owned by the rig; a returned pointer stays valid until
the rig is closed unless noted. Functions that can fail return 0 and leave the reason in
`rxc_last_error`. Conventions are usdRig's, unchanged: asset space as baked (the Biped is Y-up,
centimetres, right-handed), matrices as 16 doubles in row-major order for row vectors. Converting
to an engine's units and handedness is the caller's job.

### Threading

From the header:

- A rig takes no locks. Every call on one rig comes from one thread at a time (any thread, but
  never two at once): one rig per character, or the host serialises the calls on it.
- Rigs share nothing with each other: different rigs may be used on different threads at the same
  time, opened from the same file or not.
- While `rxc_execute` runs, no other call may be made on that rig from any thread, and the buffers
  `rxc_points_data` returned before it must not be read (the execute may reuse them).
- With `rxc_set_task_dispatch`, `rxc_execute` hands work to the host's dispatch callback, which may
  be called from the thread running `rxc_execute` and from threads running earlier tasks, several at
  once: it must be thread safe. Each task must be run exactly once, on any thread, and must not call
  back into the rig. `rxc_execute` returns only after the host's wait callback returns, and wait
  must not return before every task dispatched for that execute has finished, including tasks
  dispatched by tasks. Tasks never block on each other, so a wait that runs queued tasks itself
  (rather than sleeping) is safe and avoids idling. Results are bit-identical to the serial run.
- Opening and closing touch only the rig being opened or closed.

### Functions

| Group | Function | |
| --- | --- | --- |
| Version | `int32_t rxc_api_version(void)` | 3 |
| | `const char *rxc_version(void)` | `rigexec_c 0.3.0 (usdRig d9d84d0)` |
| | `const char *rxc_usdrig_commit(void)` | The full usdRig commit, or `unknown`. Added within API 3: a host that may load an older library looks it up |
| | `int32_t rxc_rigexec_format(void)` | The `.rigexec` format the library plays. Added within API 3 |
| Open | `rxc_rig *rxc_open(const uint8_t *bytes, size_t size, char *err, size_t err_capacity)` | From memory; the bytes are copied as needed. NULL on failure, the reason in `err` |
| | `rxc_rig *rxc_open_file(const char *utf8_path, char *err, size_t err_capacity)` | From a file |
| | `void rxc_close(rxc_rig *rig)` | |
| | `const char *rxc_last_error(const rxc_rig *rig)` | |
| Inputs | `int32_t rxc_input_count(rig)`, `const char *rxc_input_name(rig, index)`, `int32_t rxc_input_type(rig, index)` | Every attribute the rig reads, sorted by path, starting at its bake value. Types `RXC_DOUBLE` .. `RXC_VEC3I` |
| | `int32_t rxc_find_input(rig, const char *name)` | -1 when absent |
| | `double rxc_input_default(rig, index)` | Scalar inputs |
| | `int32_t rxc_set_input(rig, index, double value)` | Double, float, bool or int inputs |
| | `void rxc_reset_inputs(rig)` | |
| Array inputs | `int32_t rxc_input_array_size(rig, index)` | Element count; -1 for a scalar |
| | `const void *rxc_input_array_data(rig, index)` | The elements at the bake value, by type; valid until the rig is closed |
| | `int32_t rxc_input_int_array(rig, index, int32_t *out, int32_t capacity)` | Copies an int array; returns the count written |
| Tasks | `int32_t rxc_set_task_dispatch(rig, rxc_dispatch_fn dispatch, rxc_wait_fn wait, void *user)` | Both NULL (the default) runs serially; one without the other is refused. Takes effect at the next execute |
| Execute | `int32_t rxc_execute(rig)` | Evaluate over the inputs as set. On failure the outputs keep their last values |
| Points | `int32_t rxc_points_count(rig)`, `const char *rxc_points_path(rig, index)`, `int32_t rxc_points_size(rig, index)` | One array per moved mesh property, in path order, e.g. `/Biped/Geom/body_geo.points` |
| | `const float *rxc_points_data(rig, index)` | xyz float32, valid until the next execute or close |
| | `int32_t rxc_points_changed(rig, index)` | 1 when the last successful execute changed the array. After open every array counts as changed; after a failed execute none does |
| Joints | `int32_t rxc_joint_count(rig)`, `const char *rxc_joint_path(rig, index)` | In path order |
| | `int32_t rxc_joint_matrices(rig, int32_t kind, double *out, int32_t capacity)` | 16 doubles per joint: kind 0 posed, 1 rest, 2 rest-to-pose skinning. Returns the number written. The runtime holds joint matrices in float32; they are widened as they are copied out |
| Controls | `int32_t rxc_control_count(rig)`, `const char *rxc_control_path(rig, index)` | Every provider the rig publishes a control frame for, animator handles and internal controls, in the runtime's slot order |
| | `int32_t rxc_control_matrices(rig, double *out, int32_t capacity)` | 16 doubles per control: the frame the last execute published, scale included |
| Diagnostics | `int32_t rxc_diagnostic_count(rig)`, `const char *rxc_diagnostic(rig, index)` | Messages from the last execute (skipped movers, missing kernels) |

API 2 added task dispatch, the changed-points query and array inputs; API 3 added control frames.
`Native/tools/rigexec_dump.c` uses the API from C, with a thread pool of its own; it shows a
dispatch and wait that meet the contract.
