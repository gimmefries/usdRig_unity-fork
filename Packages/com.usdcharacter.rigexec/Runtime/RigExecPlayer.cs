// Plays a fitted character: the baked rig (.rigexec) evaluated live by rigexec_c, drawn with the
// target's own mesh from the sidecar (.rigmesh).
//
// The player holds a value for every free channel of the control table (in the rig's own units:
// centimetres, degrees, rig axes). An imported character also carries its animator controls as
// Transforms (RigControl) and fields (RigChannelValue): each evaluate first reads those, turning a
// Transform that changed into its channels, then sets only the channels whose values changed,
// skips the execute when none did, uploads points only for the meshes the execute changed, and
// moves each control's space to where the rig now puts it. It evaluates in LateUpdate, after the
// Animator and Timeline have written their values, and in the editor also just before a camera
// renders, so posing, the Animation window and Timeline scrubbing work without Play mode.
//
// In Play mode, with "execute off the main thread" on (the default), LateUpdate only gathers the
// changed channels and starts the execute on the shared pool (RigExecFrame); every player's execute
// runs at once, and the results are collected at the start of PostLateUpdate, before rendering, where
// the main thread uploads the meshes and places the controls; or, collecting late, at the start of the
// next frame, so the main thread does not wait for them. What an execute writes (the mesh vertices,
// the control frames) is double-buffered: until it is collected, readers see the last collected one. A player can also evaluate every Nth frame, and less
// often (or not at all) while none of its meshes is on screen, holding its last pose in between or
// drawing between its last two evaluations. Edit mode always evaluates at once, every time.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace RigExec
{
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class RigExecPlayer : MonoBehaviour
    {
        [Tooltip("The imported character (a .rigexec asset with its .rigmesh beside it)")]
        public RigExecAsset asset;

        [Tooltip("Instead of an asset: the baked rig's file path (.rigexec)")]
        public string rigexecPath;

        [Tooltip("With a path: the sidecar written beside it (.rigmesh); empty means the .rigexec's path with .rigmesh")]
        public string sidecarPath;

        [Tooltip("Spread each execute over worker threads (with 'Automatic Threading' off, or evaluating on the main " +
                 "thread)")]
        public bool threaded = true;

        [Tooltip("Play mode: execute off the main thread, alongside every other player's execute; the results are " +
                 "collected before rendering")]
        public bool executeOffMainThread = true;

        [Tooltip("Off the main thread: spread each execute over the pool while one or two players execute in a " +
                 "frame, and run each serially on one worker from three (which occupies fewer workers per rig). " +
                 "Untick to use 'Threaded' as set")]
        public bool automaticThreading = true;

        [Tooltip("Off the main thread: collect the results in the next frame (after its Update and physics, before " +
                 "its LateUpdate) instead of before this frame renders, so the execute overlaps the rendering and the " +
                 "next frame's scripts. The mesh, and the controls' spaces, are then drawn one frame behind the " +
                 "controls that posed them, the camera and anything that follows them")]
        public bool collectNextFrame;

        [Tooltip("Play mode: evaluate every Nth frame (1: every frame)")]
        [Min(1)] public int updateEvery = 1;

        [Tooltip("Play mode: while none of the character's meshes is on screen, evaluate every Nth frame instead " +
                 "(0: not at all while off screen)")]
        [Min(0)] public int offScreenUpdateEvery = 1;

        [Tooltip("Play mode, evaluating less often than every frame: draw the frames between the last two " +
                 "evaluations blended (one evaluation behind) instead of holding the last pose")]
        public bool blendBetweenEvaluations;

        [Tooltip("Make the normals on the GPU with a compute shader, from the body points uploaded once per " +
                 "evaluation; where compute shaders are not supported the CPU path stays")]
        public bool normalsOnGpu;

        [Tooltip("One per material slot of the target file; missing slots get a default lit material")]
        public Material[] materials;

        [Tooltip("Draw the control guides in the Scene view during Play mode too")]
        public bool showControlsInPlayMode;

        [Tooltip("Show inactive controls: draw controls whose IK/FK switch is fully on the other side (they have no " +
                 "effect) dimmed to the rig's minimum opacity, instead of leaving them undrawn and unpickable")]
        public bool showInactiveControls;

        sealed class BoundControl
        {
            public RigControl control;
            public Transform transform, space;
            public readonly int[] channel = new int[RigControl.Slots];   // into values; -1 where not offered
            public readonly int[] axes = new int[3];
            public int frame;
            public Vector3 position, scale;   // as last read or written
            public Quaternion rotation;
        }

        sealed class BoundValue
        {
            public RigChannelValue field;
            public int channel;
            public float last;
        }

        NativeRig rig;
        RigMeshFile sidecar;
        readonly List<RigMeshDeformer> deformers = new List<RigMeshDeformer>();
        readonly List<int> deformerPoints = new List<int>();
        readonly List<GameObject> drawn = new List<GameObject>();
        readonly Dictionary<string, int> channelOf = new Dictionary<string, int>();
        readonly List<BoundControl> controls = new List<BoundControl>();
        readonly List<BoundValue> fields = new List<BoundValue>();
        string[] channelNames = Array.Empty<string>();
        int[] channelInput = Array.Empty<int>();
        double[] defaults = Array.Empty<double>();
        double[] values = Array.Empty<double>();
        double[] applied = Array.Empty<double>();
        double[] frames, framesNext;   // the collected control frames, and those an execute writes
        readonly double[] slots = new double[RigControl.Slots];
        readonly double[] scratch = new double[9];
        bool pushPending, placePending;
        Material fallback;
        readonly List<Renderer> renderers = new List<Renderer>();
        readonly List<int[]> rendererSlots = new List<int[]>();   // each renderer's submeshes as indices into materials
        ExecuteJob job;
        static int nextPhase;
        int phase, sinceEvaluation, evaluatedEvery = 1;

        // One execute and what follows it that needs no Unity object (the normals and vertex gather, the
        // control frames), run on a pool worker by RigExecFrame or inline by Evaluate.
        sealed class ExecuteJob : IPoolJob
        {
            public readonly RigExecPlayer owner;
            public volatile bool running;
            public string error;
            public long finished;

            public ExecuteJob(RigExecPlayer owner) => this.owner = owner;

            public void Run()
            {
                try
                {
                    error = owner.RunExecute();
                }
                catch (Exception e)
                {
                    error = e.ToString();
                }
                finished = Stopwatch.GetTimestamp();
                running = false;
            }
        }

        public bool IsOpen => rig != null;

        /// <summary>Why the character is not open, in words: files this package cannot play (RigFiles, RigMeshFile), or the
        /// failure Open threw; null when it opened or no files were given. The inspector shows it.</summary>
        public string Problem { get; private set; }

        // Each refusal is logged once per session, whatever the number of players, enables and reloads of the scene.
        static readonly HashSet<string> told = new HashSet<string>();
        public NativeRig Rig => rig;
        public RigMeshFile Sidecar => sidecar;
        public IReadOnlyList<RigMeshDeformer> Meshes => deformers;
        public int ChannelCount => channelNames.Length;
        public int ControlCount => controls.Count;

        /// <summary>Every control's frame from the last execute (rigexec_c's order, 16 doubles each, rig space).</summary>
        public double[] ControlFrames => frames;

        /// <summary>Whether control guides are drawn now.</summary>
        public bool ShowControls => !Application.isPlaying || showControlsInPlayMode;

        /// <summary>Channels of the control table the baked rig has no input for (skipped).</summary>
        public List<string> Unbaked { get; } = new List<string>();

        public int Executes { get; private set; }
        public int Uploads { get; private set; }
        public double ExecuteMs { get; private set; }
        public double NormalsMs { get; private set; }
        public double UploadMs { get; private set; }
        public double ControlsMs { get; private set; }

        // What the open rig was opened from, to tell whether an enable may keep it.
        byte[] openedBytes;
        string openedPath, openedSidecar;

        void OnEnable()
        {
#if UNITY_EDITOR
            if (closeDeferred)
            {
                closeDeferred = false;
                UnityEditor.EditorApplication.delayCall -= CloseDeferred;
                if (IsOpen && CanKeep())
                    Keep();
                else
                    Close();
            }
#endif
            if (!IsOpen && (asset != null || (!string.IsNullOrEmpty(rigexecPath) && File.Exists(rigexecPath))))
                Open();
#if UNITY_EDITOR
            Camera.onPreCull += BeforeRender;
            RenderPipelineManager.beginContextRendering += BeforeRender;
#endif
        }

        void OnDisable()
        {
#if UNITY_EDITOR
            Camera.onPreCull -= BeforeRender;
            RenderPipelineManager.beginContextRendering -= BeforeRender;
            // An undo or redo of a change on a prefab instance (a control moved, a field set) makes Unity
            // merge the instance again, which disables and enables its components. Closing there meant
            // opening the rig again at the enable (reading the .rigexec, building the meshes): a wait at
            // every undo. So during an undo the close waits for the editor's next update, and an
            // enable before then keeps the rig (Keep).
            if (IsOpen && !Application.isPlaying && UnityEditor.Undo.isProcessing)
            {
                if (!closeDeferred)
                {
                    closeDeferred = true;
                    UnityEditor.EditorApplication.delayCall += CloseDeferred;
                }
                return;
            }
#endif
            Close();
        }

        void OnDestroy() => Close();

#if UNITY_EDITOR
        bool closeDeferred;

        void CloseDeferred()
        {
            if (closeDeferred)
                Close();
        }

        // The rig may stay open when it would open from the same bytes, and its meshes are still drawn.
        bool CanKeep()
        {
            bool same = asset != null
                ? ReferenceEquals(asset.rigexec, openedBytes)
                : openedBytes == null && rigexecPath == openedPath && sidecarPath == openedSidecar;
            if (!same)
                return false;
            foreach (var child in drawn)
                if (child == null)
                    return false;
            return true;
        }

        // The open rig kept across a disable and enable: the settings the undo may have changed are applied,
        // and the controls bound again (their Transforms as the undo left them are read at the evaluate).
        void Keep()
        {
            rig.SetThreaded(threaded);
            if (deformers.Count > 0 && deformers[0].OnGpu != normalsOnGpu)
                SetNormalsOnGpu(normalsOnGpu);
            ApplyMaterials();
            var root = transform.Find(RigControls.RootName);
            if (root != null)
                BindControls(root);
        }
#endif

        void LateUpdate()
        {
            if (!IsOpen)
                return;
            if (!Application.isPlaying)
            {
                Evaluate();
                return;
            }
            int every = UpdateEveryNow();
            bool due = every > 0 && (every == 1 || (Time.frameCount + phase) % every == 0);
            if (!due)
            {
                sinceEvaluation++;
                if (Blending)
                    foreach (var deformer in deformers)
                        deformer.Blend(Math.Min(1f, (sinceEvaluation + 1f) / evaluatedEvery));
                return;
            }
            evaluatedEvery = every;
            sinceEvaluation = 0;
            if (executeOffMainThread)
                BeginEvaluate(collectNextFrame);
            else
                Evaluate();
        }

        /// <summary>How often this player evaluates now in Play mode: every Nth frame, 0 for not at all.</summary>
        public int UpdateEveryNow()
        {
            int every = Math.Max(1, updateEvery);
            if (offScreenUpdateEvery == 1 && every == 1)
                return 1;
            foreach (var shown in renderers)
                if (shown != null && shown.isVisible)
                    return every;
            return offScreenUpdateEvery == 0 ? 0 : Math.Max(every, offScreenUpdateEvery);
        }

        bool Blending => blendBetweenEvaluations && Application.isPlaying && evaluatedEvery > 1;

#if UNITY_EDITOR
        // The Animation window and Timeline preview write values without a player loop running.
        void BeforeRender(Camera _)
        {
            if (IsOpen && !Application.isPlaying)
                Evaluate();
        }

        void BeforeRender(ScriptableRenderContext _, List<Camera> __)
        {
            if (IsOpen && !Application.isPlaying)
                Evaluate();
        }
#endif

        /// <summary>Open the character's files and draw it. Afterwards the player is either open, or closed with
        /// `Problem` saying why: files this package cannot play are said once in the console and nothing is thrown;
        /// any other failure is thrown on, after what was opened is closed.</summary>
        public void Open()
        {
            Close();
            job = new ExecuteJob(this);
            phase = nextPhase++;
            openedBytes = asset != null ? asset.rigexec : null;
            openedPath = rigexecPath;
            openedSidecar = sidecarPath;
            Problem = null;
            try
            {
                OpenFiles();
            }
            catch (RigFilesException refused)
            {
                // Files another usdRig made, or damaged ones: nothing is drawn or evaluated, the inspector says why, the
                // console once.
                Close();
                Problem = refused.Message;
                if (told.Add(Problem))
                    UnityEngine.Debug.LogWarning(Problem, this);
            }
            catch (Exception failed)
            {
                Close();
                Problem = $"{name} could not be opened: {failed.Message}";
                throw;
            }
        }

        void OpenFiles()
        {
            if (asset != null)
            {
                sidecar = asset.ReadSidecar();
                RigFiles.Require(sidecar, asset.name);
                rig = new NativeRig(asset.rigexec, asset.name, threaded);
            }
            else
            {
                string sidecarFile = string.IsNullOrEmpty(sidecarPath) ? Path.ChangeExtension(rigexecPath, ".rigmesh") : sidecarPath;
                sidecar = RigMeshFile.Read(sidecarFile);
                RigFiles.Require(sidecar, Path.GetFileNameWithoutExtension(rigexecPath));
                rig = new NativeRig(rigexecPath, threaded);
            }

            var names = new List<string>();
            var inputs = new List<int>();
            foreach (var control in sidecar.controls)
                foreach (var channel in control.channels)
                {
                    if (channel.driven)
                        continue;
                    int input = rig.FindInput(channel.input);
                    if (input < 0)
                    {
                        Unbaked.Add(channel.input);
                        continue;
                    }
                    channelOf[channel.input] = names.Count;
                    names.Add(channel.input);
                    inputs.Add(input);
                }
            channelNames = names.ToArray();
            channelInput = inputs.ToArray();
            defaults = new double[channelInput.Length];
            for (int i = 0; i < defaults.Length; i++)
                defaults[i] = rig.InputDefault(channelInput[i]);
            values = (double[])defaults.Clone();
            applied = (double[])defaults.Clone();
            frames = new double[16 * rig.ControlCount];
            framesNext = new double[frames.Length];

            foreach (var entry in sidecar.meshes)
            {
                int points = rig.PointsIndex(entry.points);
                if (points < 0)
                    throw new InvalidDataException($"{rig.Path} does not move {entry.points}");
                if (rig.PointsSize(points) != entry.pointCount)
                    throw new InvalidDataException(
                        $"{entry.points}: the rig moves {rig.PointsSize(points)} points, the sidecar's mesh has {entry.pointCount}");
                var deformer = new RigMeshDeformer(entry);
                deformers.Add(deformer);   // at once, so that Close disposes it whatever fails next
                if (normalsOnGpu)
                    deformer.UseGpu(true);
                deformerPoints.Add(points);
                Draw(entry, deformer);
            }
            if (!rig.Execute())
                throw new InvalidOperationException("execute: " + rig.LastError);
            rig.ControlMatrices(frames);
            Upload(force: true);
            var root = transform.Find(RigControls.RootName);
            if (root != null)
                BindControls(root);
        }

        /// <summary>Take the RigControl and RigChannelValue objects under `root` as this character's
        /// controls. Their current values become the channels' values (a posed scene keeps its pose).</summary>
        public void BindControls(Transform root)
        {
            controls.Clear();
            fields.Clear();
            var frameOf = new Dictionary<string, int>();
            for (int i = 0; i < rig.ControlCount; i++)
                frameOf[rig.ControlPath(i)] = i;
            foreach (var control in root.GetComponentsInChildren<RigControl>(true))
            {
                var bound = new BoundControl
                {
                    control = control, transform = control.transform, space = control.transform.parent,
                    frame = frameOf.TryGetValue(control.path, out int frame) ? frame : -1
                };
                for (int s = 0; s < RigControl.Slots; s++)
                    bound.channel[s] = control.Offers(s) ? FindChannel(control.inputs[s]) : -1;
                RigChannels.Order(control.rotationOrder, bound.axes);
                control.player = this;
                control.frameIndex = bound.frame;
                control.opacityChannel = string.IsNullOrEmpty(control.guide.opacitySource)
                    ? -1 : FindChannel(control.guide.opacitySource);
                // What the channels as they are would show; a Transform that differs was posed, keyed or
                // saved posed, and the first evaluate reads it.
                Shown(bound, out bound.position, out bound.rotation, out bound.scale);
                controls.Add(bound);
            }
            foreach (var field in root.GetComponentsInChildren<RigChannelValue>(true))
            {
                int channel = FindChannel(field.input);
                if (channel >= 0)
                    fields.Add(new BoundValue { field = field, channel = channel, last = (float)values[channel] });
            }
            placePending = true;
            Evaluate();
            // Placed again at the next evaluate: an instance being made from a prefab is enabled before
            // Unity has finished writing its children's Transforms.
            placePending = true;
        }

        void Draw(RigMeshEntry entry, RigMeshDeformer deformer)
        {
            var child = new GameObject(entry.points.Substring(entry.points.LastIndexOf('/') + 1))
            {
                hideFlags = HideFlags.DontSave
            };
            drawn.Add(child);
            child.transform.SetParent(transform, false);
            var frame = RigSpace.Frame(entry.xform);
            child.transform.localPosition = frame.GetPosition();
            child.transform.localRotation = frame.rotation;
            child.transform.localScale = frame.lossyScale;
            child.AddComponent<MeshFilter>().sharedMesh = deformer.Mesh;
            var slots = RigMeshDeformer.SubmeshMaterials(entry);
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = Shared(slots);
            renderers.Add(renderer);
            rendererSlots.Add(slots);
        }

        Material[] Shared(int[] slots)
        {
            var shared = new Material[slots.Length];
            for (int s = 0; s < slots.Length; s++)
                shared[s] = materials != null && slots[s] < materials.Length && materials[slots[s]] != null
                    ? materials[slots[s]] : Fallback();
            return shared;
        }

        /// <summary>Puts `materials` on the drawn meshes again: call it after changing the list from code.
        /// A change in the Inspector does it by itself.</summary>
        public void ApplyMaterials()
        {
            for (int i = 0; i < renderers.Count; i++)
                if (renderers[i] != null)
                    renderers[i].sharedMaterials = Shared(rendererSlots[i]);
        }

        void OnValidate()
        {
            if (IsOpen)
                ApplyMaterials();
        }

        Material Fallback()
        {
            if (fallback != null)
                return fallback;
            var pipeline = GraphicsSettings.currentRenderPipeline;
            fallback = pipeline != null && pipeline.defaultMaterial != null
                ? new Material(pipeline.defaultMaterial)
                : new Material(Shader.Find("Standard"));
            fallback.hideFlags = HideFlags.DontSave;
            fallback.name = "RigExec default";
            return fallback;
        }

        public string ChannelName(int channel) => channelNames[channel];

        /// <summary>The channel that sets baked input `input` ("<control path>.<attr>"), -1 if none.</summary>
        public int FindChannel(string input) => channelOf.TryGetValue(input, out int channel) ? channel : -1;

        public double GetChannel(int channel) => values[channel];
        public double ChannelDefault(int channel) => defaults[channel];

        /// <summary>Set a channel directly; the control Transforms and fields follow at the next evaluate.</summary>
        public void SetChannel(int channel, double value)
        {
            values[channel] = value;
            pushPending = true;
        }

        public void ResetChannels()
        {
            Array.Copy(defaults, values, values.Length);
            pushPending = true;
        }

        /// <summary>Read the controls, set changed channels, execute if any changed, upload the meshes that
        /// moved and place the controls' spaces. Returns whether it executed.</summary>
        public bool Evaluate()
        {
            CompleteEvaluate();
            bool changed = Gather();
            if (!changed && !placePending)
                return false;
            if (changed)
            {
                rig.SetThreaded(threaded);
                job.running = true;
                job.Run();
            }
            Finish(changed);
            return changed;
        }

        /// <summary>Whether an execute this player started is still on the pool (between its LateUpdate and the
        /// collection before rendering). Its rig and meshes are not to be touched until it is collected.</summary>
        public bool Executing => job != null && job.running;

        /// <summary>When the execute this player last started off the main thread finished (Stopwatch ticks).</summary>
        public long ExecuteFinished => job != null ? job.finished : 0;

        /// <summary>Gather the changed channels and start the execute on the pool; RigExecFrame.Complete (run by
        /// the player loop before rendering) collects it, or with `collectLate` RigExecFrame.CompleteLate at the
        /// start of the next frame. Returns whether an execute started.</summary>
        public bool BeginEvaluate(bool collectLate = false)
        {
            CompleteEvaluate();
            bool changed = Gather();
            if (!changed)
            {
                if (placePending)
                    Finish(false);
                return false;
            }
            rig.SetThreaded(automaticThreading ? RigExecFrame.SpreadNow : threaded);
            job.running = true;
            RigExecFrame.Start(this, job, collectLate);
            return true;
        }

        /// <summary>Wait for this player's own execute, if one is on the pool, and collect it.</summary>
        public void CompleteEvaluate()
        {
            if (job != null && RigExecFrame.Forget(this))
                Finish(true);
        }

        internal void Collect() => Finish(true);

        // The main thread's part before an execute: read the controls and set the channels that changed.
        bool Gather()
        {
            long started = Stopwatch.GetTimestamp();
            ReadControls();
            if (pushPending)
                PushControls();
            bool changed = false;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] == applied[i])
                    continue;
                if (!rig.SetInput(channelInput[i], values[i]))
                    throw new InvalidOperationException(rig.LastError);
                applied[i] = values[i];
                changed = true;
            }
            if (changed && Blending)
                foreach (var deformer in deformers)
                    deformer.KeepPrevious();
            ControlsMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            return changed;
        }

        // Any thread, one at a time: the execute, then the gather of each mesh it moved and the control
        // frames. Returns an error, or null.
        unsafe string RunExecute()
        {
            long started = Stopwatch.GetTimestamp();
            bool ok = rig.Execute();
            ExecuteMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            if (!ok)
                return "execute: " + rig.LastError;
            Executes++;
            NormalsMs = UploadMs = 0;
            for (int i = 0; i < deformers.Count; i++)
            {
                if (rig.PointsChanged(deformerPoints[i]))
                {
                    deformers[i].Prepare(rig.PointsData(deformerPoints[i]));
                    NormalsMs += deformers[i].NormalsMs;
                }
                else
                    deformers[i].Settle();
            }
            rig.ControlMatrices(framesNext);
            return null;
        }

        // The main thread's part after an execute: upload (or start blending towards) the meshes it moved
        // and place the controls' spaces.
        void Finish(bool executed)
        {
            long started = Stopwatch.GetTimestamp();
            if (executed)
            {
                if (job.error != null)
                {
                    string error = job.error;
                    job.error = null;
                    throw new InvalidOperationException(error);
                }
                (frames, framesNext) = (framesNext, frames);
                UploadMs = 0;
                bool blending = Blending;
                foreach (var deformer in deformers)
                {
                    int before = deformer.Updates;
                    if (blending && deformer.CanBlend)
                        deformer.BlendPrepared(1f / evaluatedEvery);
                    else
                        deformer.Commit();
                    if (deformer.Updates != before)
                    {
                        UploadMs += deformer.UploadMs;
                        Uploads++;
                    }
                }
            }
            PlaceSpaces();
            placePending = false;
            ControlsMs += (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency - UploadMs;
        }

        static bool Same(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;
        static bool Same(Quaternion a, Quaternion b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;

        double Slot(BoundControl bound, int slot) =>
            bound.channel[slot] >= 0 ? values[bound.channel[slot]] : bound.control.slotDefaults[slot];

        void Shown(BoundControl bound, out Vector3 position, out Quaternion rotation, out Vector3 scale)
        {
            for (int s = 0; s < RigControl.Slots; s++)
                slots[s] = Slot(bound, s);
            bound.control.Local(slots, bound.axes, out position, out rotation, out scale);
        }

        // A Transform value in a slot: the channel takes it, held to the rig's range. Returns whether the
        // Transform must be rewritten because the slot is not offered or the value was held.
        bool Take(BoundControl bound, int slot, double value, double tolerance)
        {
            int channel = bound.channel[slot];
            if (channel < 0)
                return Math.Abs(value - bound.control.slotDefaults[slot]) > tolerance;
            double held = bound.control.Clamp(slot, value);
            values[channel] = held;
            return held != value;
        }

        void ReadControls()
        {
            for (int c = 0; c < controls.Count; c++)
            {
                var bound = controls[c];
                if (bound.transform == null)
                    continue;
                var position = bound.transform.localPosition;
                var rotation = bound.transform.localRotation;
                var scale = bound.transform.localScale;
                bool moved = !Same(position, bound.position), turned = !Same(rotation, bound.rotation),
                     scaled = !Same(scale, bound.scale);
                if (!moved && !turned && !scaled)
                    continue;
                var control = bound.control;
                bool rewrite = false;
                if (moved)
                {
                    RigSpace.TranslationIn(position, scratch);
                    for (int k = 0; k < 3; k++)
                        rewrite |= Take(bound, k, scratch[k] / control.unitScaleFactor, 1e-4);
                }
                if (turned)
                {
                    for (int k = 0; k < 3; k++)
                        slots[k] = Slot(bound, 3 + k);
                    RigChannels.Angles(RigSpace.RotationIn(rotation), bound.axes, control.rotationSign.x,
                                       control.rotationSign.y, control.rotationSign.z, slots, scratch);
                    double rx = slots[0], ry = slots[1], rz = slots[2];
                    rewrite |= Take(bound, 3, rx, 1e-3);
                    rewrite |= Take(bound, 4, ry, 1e-3);
                    rewrite |= Take(bound, 5, rz, 1e-3);
                }
                if (scaled)
                    for (int k = 0; k < 3; k++)
                        rewrite |= Take(bound, 6 + k, scale[k], 1e-6);
                bound.position = position;
                bound.rotation = rotation;
                bound.scale = scale;
                if (rewrite)
                    Write(bound);
            }
            for (int f = 0; f < fields.Count; f++)
            {
                var bound = fields[f];
                if (bound.field == null || bound.field.value == bound.last)
                    continue;
                float held = bound.field.Clamp(bound.field.value);
                values[bound.channel] = held;
                bound.field.value = held;
                bound.last = held;
            }
        }

        void Write(BoundControl bound)
        {
            Shown(bound, out var position, out var rotation, out var scale);
            bound.transform.localPosition = position;
            bound.transform.localRotation = rotation;
            bound.transform.localScale = scale;
            bound.position = bound.transform.localPosition;
            bound.rotation = bound.transform.localRotation;
            bound.scale = bound.transform.localScale;
        }

        // Channels set directly: show them on the Transforms and fields that carry them.
        void PushControls()
        {
            pushPending = false;
            for (int c = 0; c < controls.Count; c++)
            {
                var bound = controls[c];
                if (bound.transform == null)
                    continue;
                Shown(bound, out var position, out var rotation, out var scale);
                if (!Same(position, bound.position) || !Same(rotation, bound.rotation) || !Same(scale, bound.scale))
                    Write(bound);
            }
            for (int f = 0; f < fields.Count; f++)
            {
                var bound = fields[f];
                float value = (float)values[bound.channel];
                if (bound.field != null && bound.field.value != value)
                    bound.field.value = value;
                bound.last = bound.field != null ? bound.field.value : value;
            }
        }

        // Each control's space is where the rig puts the control with its own channels taken off:
        // frame times the inverse of the control's local transform, so the control lands on its frame.
        void PlaceSpaces()
        {
            for (int c = 0; c < controls.Count; c++)
            {
                var bound = controls[c];
                if (bound.space == null || bound.frame < 0)
                    continue;
                if (!RigControls.Space(frames, 16 * bound.frame, bound.position, bound.rotation, bound.scale,
                                       out var position, out var rotation, out var scale))
                    continue;
                // Compared with the Transform itself, not a copy: whatever else wrote it (an undo, a prefab
                // revert, the instance being set up) is put right at the next placing.
                if (!Same(position, bound.space.localPosition))
                    bound.space.localPosition = position;
                if (!Same(rotation, bound.space.localRotation))
                    bound.space.localRotation = rotation;
                if (!Same(scale, bound.space.localScale))
                    bound.space.localScale = scale;
            }
        }

        unsafe void Upload(bool force)
        {
            NormalsMs = UploadMs = 0;
            for (int i = 0; i < deformers.Count; i++)
            {
                if (!force && !rig.PointsChanged(deformerPoints[i]))
                    continue;
                deformers[i].Update(rig.PointsData(deformerPoints[i]));
                NormalsMs += deformers[i].NormalsMs;
                UploadMs += deformers[i].UploadMs;
                Uploads++;
            }
        }

        /// <summary>Make normals on the GPU (true) or the CPU. Returns whether every mesh is on the GPU now (false
        /// where compute shaders are not supported). The meshes are drawn again at the next evaluate.</summary>
        public bool SetNormalsOnGpu(bool on)
        {
            CompleteEvaluate();
            normalsOnGpu = on;
            bool all = deformers.Count > 0;
            foreach (var deformer in deformers)
                all &= deformer.UseGpu(on);
            if (rig != null)
                Upload(force: true);
            return on && all;
        }

        /// <summary>Use worker threads for executes (true) or the calling thread.</summary>
        public void SetThreaded(bool on)
        {
            CompleteEvaluate();
            threaded = on;
            rig?.SetThreaded(on);
        }

        public void Close()
        {
#if UNITY_EDITOR
            closeDeferred = false;
#endif
            // An execute still on the pool is waited for and dropped: its rig and meshes go now.
            if (job != null)
                RigExecFrame.Forget(this);
            job = null;
            renderers.Clear();
            rendererSlots.Clear();
            sinceEvaluation = 0;
            evaluatedEvery = 1;
            foreach (var deformer in deformers)
                deformer.Dispose();
            foreach (var child in drawn)
                if (child != null)
                    DestroyImmediate(child);
            foreach (var bound in controls)
                if (bound.control != null)
                    bound.control.player = null;
            deformers.Clear();
            deformerPoints.Clear();
            drawn.Clear();
            channelOf.Clear();
            controls.Clear();
            fields.Clear();
            Unbaked.Clear();
            rig?.Dispose();
            rig = null;
            sidecar = null;
            frames = framesNext = null;
            if (fallback != null)
                DestroyImmediate(fallback);
            fallback = null;
        }
    }
}
