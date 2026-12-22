// Batch-mode tools for a player, run with -executeMethod by the test scripts of the tool chain the
// package came from (part of the tests, not of what the package ships):
//
//   RigExec.Tests.RigExecBatch.Shots    pictures of posed characters from given cameras, and
//                                       the per-frame cost of execute, normals and upload
//                                       (with "controls", posed through control Transforms)
//   RigExec.Tests.RigExecBatch.Sample   the sample scene beside the imported character (as the
//                                       Tools > RigExec > Make Sample Scene menu makes it)
//   RigExec.Tests.RigExecBatch.Clip     the sample's walk played on the imported character
//                                       through an Animator's playable graph: pictures, and
//                                       each frame's channels and points for the evaluator
//   RigExec.Tests.RigExecBatch.Motion   clips baked onto the controls (RigMotionBake) and played
//                                       back: per frame the targets, where the played rig put
//                                       its joints and the source skeleton, with pictures from
//                                       cameras that follow the hips
//   RigExec.Tests.RigExecBatch.Library  an imported clip played on its character through an
//                                       Animator that applies root motion, pictured at given
//                                       frames from cameras that follow it
//
// All read a JSON job named by -rigexecJob <file>. Cameras are given in rig space
// and converted through RigSpace like everything else. Unity must run with graphics
// (batchmode without -nographics) for pictures.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using RigExec.Editor;

namespace RigExec.Tests
{
    public static class RigExecBatch
    {
        [Serializable]
        public class ShotCamera
        {
            public string name;
            public float[] position;    // rig space
            public float[] target;      // rig space
            public float fov;           // vertical, degrees
        }

        [Serializable]
        public class ShotPose
        {
            public string name;
            public string[] inputs;
            public double[] values;
        }

        [Serializable]
        public class CostSweep
        {
            public string name;
            public string[] inputs;
            public double[] low;
            public double[] high;
        }

        [Serializable]
        public class Job
        {
            public string rigexec;
            public string sidecar;
            public string output;       // folder for <prefix><pose>_<camera>.png and cost.json
            public string prefix;
            public int width = 900;
            public int height = 1200;
            public ShotCamera[] cameras;
            public ShotPose[] poses;
            public CostSweep[] sweeps;
            public int frames = 240;
            public bool controls;       // build the controls; cost: drive the sweeps through them
            public bool showControls;   // pictures: draw the control guides as the Scene view would
            public string inactive = "hide";   // pictures: "hide" or "show" (dimmed) inactive IK/FK controls
            public string asset;        // clip: the imported .rigexec, e.g. Assets/RigTest/x.rigexec
            public int clipFrames = 12; // clip: frames sampled over one cycle
        }

        [Serializable]
        class ClipFrame
        {
            public float time;
            public string[] inputs;     // every channel away from its default
            public double[] values;
            public string points;       // float32 xyz per body point, rig space
        }

        [Serializable]
        class ClipReport
        {
            public string pointsPath;
            public ClipFrame[] frames;
        }

        [Serializable]
        public class Cost
        {
            public string sweep;
            public bool threaded;
            public int frames;
            public int executes;
            public double executeMs, normalsMs, uploadMs, controlsMs, evaluateMs;
            public double executeMsP95, evaluateMsP95;
        }

        [Serializable]
        class Costs
        {
            public string version;
            public string unity;
            public int poolThreads;
            public int vertices;
            public int points;
            public Cost[] costs;
        }

        internal static string Argument(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name)
                    return args[i + 1];
            throw new ArgumentException($"missing {name} <value> on the command line");
        }

        public static void Shots()
        {
            try
            {
                var job = JsonUtility.FromJson<Job>(File.ReadAllText(Argument("-rigexecJob")));
                Directory.CreateDirectory(job.output);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var go = new GameObject("character");
                var player = go.AddComponent<RigExecPlayer>();
                player.rigexecPath = job.rigexec;
                player.sidecarPath = job.sidecar;
                player.threaded = true;
                var clay = new Material(Shader.Find("Standard")) { color = new Color(0.42f, 0.42f, 0.43f) };
                clay.SetFloat("_Glossiness", 0.25f);
                player.materials = new[] { clay };
                player.Open();
                if (job.controls)
                    player.BindControls(RigControls.Build(go.transform, player.Sidecar, player.Rig));
                if (job.poses != null && job.poses.Length > 0)
                    Pictures(job, player);
                if (job.sweeps != null && job.sweeps.Length > 0)
                    Measure(job, player);
                player.Close();
                UnityEngine.Object.DestroyImmediate(go);
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                UnityEngine.Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        static void Apply(RigExecPlayer player, string[] inputs, double[] values)
        {
            player.ResetChannels();
            for (int i = 0; i < inputs.Length; i++)
            {
                int channel = player.FindChannel(inputs[i]);
                if (channel < 0)
                    throw new ArgumentException($"no channel {inputs[i]}");
                player.SetChannel(channel, values[i]);
            }
            player.Evaluate();
        }

        static void Pictures(Job job, RigExecPlayer player)
        {
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.35f, 0.36f, 0.38f);
            RenderSettings.ambientEquatorColor = new Color(0.25f, 0.25f, 0.26f);
            RenderSettings.ambientGroundColor = new Color(0.14f, 0.13f, 0.13f);
            var lightObject = new GameObject("key");
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 0.9f;
            light.shadows = LightShadows.None;
            var cameraObject = new GameObject("camera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.16f, 0.17f, 0.19f);
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 100f;
            var target = new RenderTexture(job.width, job.height, 24) { antiAliasing = 8 };
            var picture = new Texture2D(job.width, job.height, TextureFormat.RGB24, false);
            camera.targetTexture = target;
            player.showInactiveControls = job.inactive == "show";
            foreach (var pose in job.poses)
            {
                Apply(player, pose.inputs, pose.values);
                var lines = job.showControls ? ControlLines(player) : null;
                foreach (var shot in job.cameras)
                {
                    var eye = RigSpace.Point(shot.position[0], shot.position[1], shot.position[2]);
                    var at = RigSpace.Point(shot.target[0], shot.target[1], shot.target[2]);
                    camera.transform.position = eye;
                    camera.transform.LookAt(at, Vector3.up);
                    camera.fieldOfView = shot.fov;
                    lightObject.transform.rotation = Quaternion.LookRotation(
                        (at - eye).normalized + new Vector3(0.3f, -0.45f, 0f), Vector3.up);
                    camera.Render();
                    RenderTexture.active = target;
                    picture.ReadPixels(new Rect(0, 0, job.width, job.height), 0, 0);
                    picture.Apply();
                    RenderTexture.active = null;
                    var file = Path.Combine(job.output, $"{job.prefix}{pose.name}_{shot.name}.png");
                    File.WriteAllBytes(file, picture.EncodeToPNG());
                    UnityEngine.Debug.Log($"rigexec shot: {file}");
                }
                if (lines != null)
                {
                    UnityEngine.Object.DestroyImmediate(lines.GetComponent<MeshFilter>().sharedMesh);
                    UnityEngine.Object.DestroyImmediate(lines.GetComponent<MeshRenderer>().sharedMaterial);
                    UnityEngine.Object.DestroyImmediate(lines);
                }
            }
            camera.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(picture);
            UnityEngine.Object.DestroyImmediate(cameraObject);
            UnityEngine.Object.DestroyImmediate(lightObject);
        }

        static void Measure(Job job, RigExecPlayer player)
        {
            var costs = new List<Cost>();
            foreach (bool threaded in new[] { false, true })
            {
                player.SetThreaded(threaded);
                foreach (var sweep in job.sweeps)
                {
                    var channels = new int[sweep.inputs.Length];
                    for (int i = 0; i < channels.Length; i++)
                        channels[i] = player.FindChannel(sweep.inputs[i]);
                    var through = job.controls ? ControlSlots(player, sweep.inputs) : null;
                    player.ResetChannels();
                    player.Evaluate();
                    var execute = new double[job.frames];
                    var evaluate = new double[job.frames];
                    double normals = 0, upload = 0, controls = 0;
                    int executes = player.Executes;
                    for (int frame = -20; frame < job.frames; frame++)
                    {
                        double phase = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (frame + 20) / 60.0);
                        for (int i = 0; i < channels.Length; i++)
                        {
                            double value = sweep.low[i] + (sweep.high[i] - sweep.low[i]) * phase;
                            if (through != null)
                                Drive(player, through[i].control, through[i].slot, value);
                            else
                                player.SetChannel(channels[i], value);
                        }
                        long started = Stopwatch.GetTimestamp();
                        player.Evaluate();
                        double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                        if (frame < 0)
                        {
                            executes = player.Executes;
                            continue;
                        }
                        execute[frame] = player.ExecuteMs;
                        evaluate[frame] = ms;
                        normals += player.NormalsMs;
                        upload += player.UploadMs;
                        controls += player.ControlsMs;
                    }
                    costs.Add(new Cost
                    {
                        sweep = sweep.name, threaded = threaded, frames = job.frames,
                        executes = player.Executes - executes,
                        executeMs = Mean(execute), normalsMs = normals / job.frames, uploadMs = upload / job.frames,
                        controlsMs = controls / job.frames,
                        evaluateMs = Mean(evaluate), executeMsP95 = Percentile(execute, 0.95),
                        evaluateMsP95 = Percentile(evaluate, 0.95)
                    });
                }
            }
            var report = new Costs
            {
                version = NativeRig.Version, unity = Application.unityVersion, poolThreads = TaskPool.Shared.ThreadCount,
                vertices = player.Meshes[0].VertexCount, points = player.Meshes[0].PointCount, costs = costs.ToArray()
            };
            var file = Path.Combine(job.output, $"{job.prefix}cost.json");
            File.WriteAllText(file, JsonUtility.ToJson(report, true));
            UnityEngine.Debug.Log($"rigexec cost: {file}");
        }

        /// <summary>The guides the Scene view would draw now (hidden ones left out, faded ones faded), as a
        /// line mesh drawn over the character, for pictures taken without a Scene view.</summary>
        static GameObject ControlLines(RigExecPlayer player)
        {
            var points = new List<Vector3>();
            var colors = new List<Color>();
            var segments = new List<Vector3>();
            int shown = 0, hidden = 0;
            foreach (var control in player.GetComponentsInChildren<RigControl>(true))
            {
                if (control.Hidden)
                {
                    hidden++;
                    continue;
                }
                shown++;
                segments.Clear();
                RigGuides.Segments(control.guide, control.guidePoints, control.guideCounts, player.ControlFrames,
                                   16 * control.FrameIndex, segments);
                var color = new Color(control.guide.color[0], control.guide.color[1], control.guide.color[2], control.Opacity);
                foreach (var point in segments)
                {
                    points.Add(point);
                    colors.Add(color);
                }
            }
            UnityEngine.Debug.Log($"rigexec controls drawn: {shown}, hidden: {hidden}");
            var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(points);
            mesh.SetColors(colors);
            var indices = new int[points.Count];
            for (int i = 0; i < indices.Length; i++)
                indices[i] = i;
            mesh.SetIndices(indices, MeshTopology.Lines, 0);
            var material = new Material(Shader.Find("Hidden/Internal-Colored"));
            material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            material.SetInt("_ZWrite", 0);
            material.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            var go = new GameObject("control lines");
            go.transform.SetParent(player.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            return go;
        }

        static (RigControl control, int slot)[] ControlSlots(RigExecPlayer player, string[] inputs)
        {
            var found = new (RigControl, int)[inputs.Length];
            var controls = player.GetComponentsInChildren<RigControl>(true);
            for (int i = 0; i < inputs.Length; i++)
            {
                int dot = inputs[i].LastIndexOf('.');
                var control = Array.Find(controls, c => c.path == inputs[i].Substring(0, dot));
                int slot = Array.IndexOf(RigControl.SlotAttrs, inputs[i].Substring(dot + 1));
                if (control == null || slot < 0 || !control.Offers(slot))
                    throw new ArgumentException($"no control Transform carries {inputs[i]}");
                found[i] = (control, slot);
            }
            return found;
        }

        static readonly double[] nine = new double[RigControl.Slots];
        static readonly int[] order = new int[3];

        /// <summary>Set one channel the way an animator does: on the control's Transform.</summary>
        static void Drive(RigExecPlayer player, RigControl control, int slot, double value)
        {
            for (int s = 0; s < RigControl.Slots; s++)
                nine[s] = control.Offers(s) ? player.GetChannel(player.FindChannel(control.inputs[s])) : control.slotDefaults[s];
            nine[slot] = value;
            RigChannels.Order(control.rotationOrder, order);
            control.Local(nine, order, out var position, out var rotation, out var scale);
            control.transform.localPosition = position;
            control.transform.localRotation = rotation;
            control.transform.localScale = scale;
        }

        public static void Sample()
        {
            try
            {
                var job = JsonUtility.FromJson<Job>(File.ReadAllText(Argument("-rigexecJob")));
                string scene = RigExecSample.MakeSampleScene(job.asset);
                var opened = EditorSceneManager.OpenScene(scene);
                var player = UnityEngine.Object.FindAnyObjectByType<RigExecPlayer>();
                if (player == null || !player.IsOpen || player.ControlCount == 0)
                    throw new InvalidOperationException($"{scene}: the character did not open with its controls");
                var animator = player.GetComponent<Animator>();
                if (animator == null || animator.runtimeAnimatorController == null)
                    throw new InvalidOperationException($"{scene}: no walk on the character's Animator");
                UnityEngine.Debug.Log($"rigexec sample: {scene} ({opened.rootCount} objects, {player.ControlCount} controls)");
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                UnityEngine.Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        public static void Clip()
        {
            try
            {
                var job = JsonUtility.FromJson<Job>(File.ReadAllText(Argument("-rigexecJob")));
                Directory.CreateDirectory(job.output);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(job.asset);
                if (prefab == null)
                    throw new ArgumentException($"{job.asset} is not an imported character");
                var character = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                var player = character.GetComponent<RigExecPlayer>();
                var clay = new Material(Shader.Find("Standard")) { color = new Color(0.42f, 0.42f, 0.43f) };
                clay.SetFloat("_Glossiness", 0.25f);
                player.materials = new[] { clay };
                player.Open();
                var clip = RigExecSample.WalkClip(character);
                var animator = character.AddComponent<Animator>();
                var graph = PlayableGraph.Create("walk");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                AnimationPlayableOutput.Create(graph, "walk", animator).SetSourcePlayable(playable);
                var report = new ClipReport { pointsPath = player.Sidecar.meshes[0].points, frames = new ClipFrame[job.clipFrames] };
                int body = player.Rig.PointsIndex(report.pointsPath);
                var setup = Stage(job);
                for (int f = 0; f < job.clipFrames; f++)
                {
                    float time = RigExecSample.Cycle * f / job.clipFrames;
                    playable.SetTime(time);
                    graph.Evaluate();
                    player.Evaluate();
                    var inputs = new List<string>();
                    var values = new List<double>();
                    for (int c = 0; c < player.ChannelCount; c++)
                        if (player.GetChannel(c) != player.ChannelDefault(c))
                        {
                            inputs.Add(player.ChannelName(c));
                            values.Add(player.GetChannel(c));
                        }
                    string points = $"{job.prefix}{f:D2}.bin";
                    WritePoints(player, body, Path.Combine(job.output, points));
                    report.frames[f] = new ClipFrame { time = time, inputs = inputs.ToArray(), values = values.ToArray(), points = points };
                    foreach (var shot in job.cameras)
                        Snap(setup, shot, Path.Combine(job.output, $"{job.prefix}{f:D2}_{shot.name}.png"));
                }
                graph.Destroy();
                Unstage(setup);
                File.WriteAllText(Path.Combine(job.output, $"{job.prefix}frames.json"), JsonUtility.ToJson(report, true));
                player.Close();
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                UnityEngine.Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        static unsafe void WritePoints(RigExecPlayer player, int index, string file)
        {
            var bytes = new byte[player.Rig.PointsSize(index) * 12];
            fixed (byte* to = bytes)
                Buffer.MemoryCopy(player.Rig.PointsData(index), to, bytes.Length, bytes.Length);
            File.WriteAllBytes(file, bytes);
        }

        internal sealed class Setup
        {
            public GameObject light, camera;
            public RenderTexture target;
            public Texture2D picture;
            public int width, height;
        }

        internal static Setup Stage(Job job)
        {
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.35f, 0.36f, 0.38f);
            RenderSettings.ambientEquatorColor = new Color(0.25f, 0.25f, 0.26f);
            RenderSettings.ambientGroundColor = new Color(0.14f, 0.13f, 0.13f);
            var setup = new Setup { light = new GameObject("key"), camera = new GameObject("camera"), width = job.width, height = job.height };
            var light = setup.light.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 0.9f;
            light.shadows = LightShadows.None;
            var camera = setup.camera.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.16f, 0.17f, 0.19f);
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 100f;
            setup.target = new RenderTexture(job.width, job.height, 24) { antiAliasing = 8 };
            setup.picture = new Texture2D(job.width, job.height, TextureFormat.RGB24, false);
            camera.targetTexture = setup.target;
            return setup;
        }

        internal static void Snap(Setup setup, ShotCamera shot, string file, bool jpg = false)
        {
            var camera = setup.camera.GetComponent<Camera>();
            var eye = RigSpace.Point(shot.position[0], shot.position[1], shot.position[2]);
            var at = RigSpace.Point(shot.target[0], shot.target[1], shot.target[2]);
            camera.transform.position = eye;
            camera.transform.LookAt(at, Vector3.up);
            camera.fieldOfView = shot.fov;
            setup.light.transform.rotation = Quaternion.LookRotation((at - eye).normalized + new Vector3(0.3f, -0.45f, 0f), Vector3.up);
            camera.Render();
            RenderTexture.active = setup.target;
            setup.picture.ReadPixels(new Rect(0, 0, setup.width, setup.height), 0, 0);
            setup.picture.Apply();
            RenderTexture.active = null;
            File.WriteAllBytes(file, jpg ? setup.picture.EncodeToJPG(92) : setup.picture.EncodeToPNG());
            if (!jpg)
                UnityEngine.Debug.Log($"rigexec shot: {file}");
        }

        internal static void Unstage(Setup setup)
        {
            setup.camera.GetComponent<Camera>().targetTexture = null;
            UnityEngine.Object.DestroyImmediate(setup.target);
            UnityEngine.Object.DestroyImmediate(setup.picture);
            UnityEngine.Object.DestroyImmediate(setup.camera);
            UnityEngine.Object.DestroyImmediate(setup.light);
        }

        static double Mean(double[] values)
        {
            double sum = 0;
            foreach (var value in values)
                sum += value;
            return values.Length > 0 ? sum / values.Length : 0;
        }

        static double Percentile(double[] values, double fraction)
        {
            var sorted = (double[])values.Clone();
            Array.Sort(sorted);
            return sorted.Length > 0 ? sorted[Math.Min(sorted.Length - 1, (int)(fraction * sorted.Length))] : 0;
        }

        // ---- Motion: motion a reader takes (Humanoid clips, or a registered kind's files) baked onto the controls (RigMotionBake), played back ----

        [Serializable]
        public class MotionJob
        {
            public string asset;            // the imported .rigexec
            public string table;            // the motion table, a file path
            public string rootMotion = "inplace";
            public int sweeps = 3;
            public bool pinFeet = true;     // hold planted feet on the contact flags
            public double levelGaze;        // the share of the clip's average face pitch to take out
            public string[] clips;          // asset paths of motion a reader takes (RigMotionBake.ReaderFor), with a table of its format
            public string clipFolder;       // where the .anim files go, an asset folder
            public string output;           // reports and pictures
            public string prefix = "motion_";
            public int width = 300, height = 400;
            public ShotCamera[] cameras;   // rig space, relative to the hips' place on the floor
            public int shots = 6;           // frames pictured per clip; 0 or less: every frame (for video)
            public bool jpg;                // pictures as JPEG (video frames) rather than PNG
            public string[] measure;        // more rig joints whose played frames the report carries
        }

        [Serializable]
        class MotionShot
        {
            public int frame;
            public string camera;
            public string file;
            public float[] position, target;
            public float fov;
        }

        [Serializable]
        class MotionReport
        {
            public string clip, anim, rootMotion;
            public int frames, sweeps, executes, controls;
            public double frameRate, scale, seconds;
            public string[] bones;
            public string[] sourceJoints;
            public int[] sourceParents;
            public float[] targets;         // per frame, 3 per bone (rig space)
            public float[] played;          // per frame, 3 per bone: where the played clip put the joint
            public float[] rotationError;   // per frame, per bone: degrees between the played joint and its target
            public float[] source;          // per frame, 3 per source joint, rig units, as the bones were solved from
            public int contactCount;
            public int[] contacts;          // per frame, per flag
            public string[] contactTargets;
            public double channelDifference; // largest |played channel - solved channel|
            public string worstChannel;
            public MotionShot[] shots;
            public double sourceFloor, rigFloor;
            public double levelGaze, gazePitch, gazeTurn;  // the face's average elevation before levelling, and the raise
            public int[] boneParents;
            public float[] boneRest;        // w, x, y, z per bone: the rig joint's rest rotation
            public float[] playedRotations; // per frame, w, x, y, z per bone
            public float[] targetRotations; // per frame, w, x, y, z per bone
            public float[] sourceRotations; // per frame, w, x, y, z per source joint, as solved from
            public float[] root;            // per frame: the travel taken out (x, z rig units, unscaled) and the turn
            public string[] measured;
            public float[] measuredRest;    // per measured joint: x, y, z, then w, x, y, z
            public float[] measuredPlayed;  // per frame, per measured joint: x, y, z, w, x, y, z
        }

        public static void Motion()
        {
            try
            {
                var job = JsonUtility.FromJson<MotionJob>(File.ReadAllText(Argument("-rigexecJob")));
                Directory.CreateDirectory(job.output);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(job.asset);
                if (prefab == null)
                    throw new ArgumentException($"{job.asset} is not an imported character");
                string tableJson = File.ReadAllText(job.table);
                var rootMotion = job.rootMotion == "travel" ? RigRootMotion.Travel : RigRootMotion.InPlace;
                foreach (var path in job.clips)
                {
                    var character = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                    var player = character.GetComponent<RigExecPlayer>();
                    var clay = new Material(Shader.Find("Standard")) { color = new Color(0.42f, 0.42f, 0.43f) };
                    clay.SetFloat("_Glossiness", 0.25f);
                    player.materials = new[] { clay };
                    player.Open();
                    string name = Path.GetFileNameWithoutExtension(path);
                    // An .anim's controls clip goes beside it under another name.
                    bool anClip = path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase);
                    string anim = $"{job.clipFolder}/{name}{(anClip ? "_controls" : "")}.anim";
                    var motion = anClip ? AssetDatabase.LoadAssetAtPath<AnimationClip>(path) : AssetDatabase.LoadMainAssetAtPath(path);
                    if (motion == null)
                        throw new ArgumentException($"{path} is not an asset");
                    var clip = RigMotionBake.BakeToAsset(character, motion, tableJson, rootMotion, job.sweeps, anim, out var result,
                                                         job.pinFeet, job.levelGaze);
                    var report = Play(job, character, player, clip, result, name);
                    report.anim = anim;
                    report.rootMotion = job.rootMotion;
                    report.sweeps = job.sweeps;
                    File.WriteAllText(Path.Combine(job.output, $"{job.prefix}{name}.json"), JsonUtility.ToJson(report));
                    UnityEngine.Debug.Log($"motion report: {name}: played channels within {report.channelDifference:G3} " +
                                          $"of the solved ({report.worstChannel})");
                    player.Close();
                    UnityEngine.Object.DestroyImmediate(character);
                }
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                UnityEngine.Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        // ---- Library: an imported motion clip file played as a game plays it ----

        [Serializable]
        public class LibraryJob
        {
            public string clip;             // the imported clip
            public string character;        // the imported character it plays on (a .rigexec)
            public string output;
            public string prefix = "library_";
            public int width = 600, height = 800;
            public int[] frames;            // frames pictured
            public ShotCamera[] cameras;    // rig space, relative to where the character has travelled to
        }

        public static void Library()
        {
            try
            {
                var job = JsonUtility.FromJson<LibraryJob>(File.ReadAllText(Argument("-rigexecJob")));
                Directory.CreateDirectory(job.output);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(job.clip);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(job.character ?? "");
                if (clip == null || prefab == null)
                    throw new ArgumentException($"{job.clip} is not an imported clip, or {job.character} not an imported character");
                var character = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                var player = character.GetComponent<RigExecPlayer>();
                player.SetThreaded(false);
                var animator = character.AddComponent<Animator>();
                animator.applyRootMotion = true;
                var graph = PlayableGraph.Create("library");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                AnimationPlayableOutput.Create(graph, "library", animator).SetSourcePlayable(AnimationClipPlayable.Create(graph, clip));
                graph.Play();
                var setup = Stage(new Job { width = job.width, height = job.height });
                var wanted = new HashSet<int>(job.frames);
                int frames = Mathf.RoundToInt(clip.length * clip.frameRate) + 1;
                for (int f = 0; f < frames; f++)
                {
                    graph.Evaluate(f == 0 ? 0 : 1f / clip.frameRate);
                    if (!wanted.Contains(f))
                        continue;
                    player.Evaluate();
                    var at = character.transform.position;
                    float hx = -100 * at.x, hz = 100 * at.z;
                    foreach (var camera in job.cameras)
                    {
                        var shot = new ShotCamera
                        {
                            name = camera.name, fov = camera.fov,
                            position = new[] { camera.position[0] + hx, camera.position[1], camera.position[2] + hz },
                            target = new[] { camera.target[0] + hx, camera.target[1], camera.target[2] + hz }
                        };
                        Snap(setup, shot, Path.Combine(job.output, $"{job.prefix}{clip.name}_{f:D3}_{camera.name}.png"));
                    }
                    UnityEngine.Debug.Log($"library clip {clip.name} frame {f}: the character at ({at.x:F3}, {at.z:F3}) m, " +
                                          $"turned {character.transform.eulerAngles.y:F2} degrees");
                }
                graph.Destroy();
                Unstage(setup);
                UnityEngine.Object.DestroyImmediate(character);
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                UnityEngine.Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        static void Put(float[] values, int at, RigQuaternion q)
        {
            values[at] = (float)q.w;
            values[at + 1] = (float)q.x;
            values[at + 2] = (float)q.y;
            values[at + 3] = (float)q.z;
        }

        /// <summary>Play the saved clip through an Animator frame by frame, as a game would sample it, and
        /// read back what the rig was given and where it put the joints.</summary>
        static MotionReport Play(MotionJob job, GameObject character, RigExecPlayer player, AnimationClip clip, RigMotionBake.Result result,
                                 string name)
        {
            var map = result.map;
            var source = result.source;
            int frames = result.channels.Count, bones = map.BoneCount;
            var report = new MotionReport
            {
                clip = name, frames = frames, frameRate = source.frameRate, scale = map.Scale, seconds = result.seconds,
                executes = result.executes, controls = map.Controls.Count, bones = new string[bones],
                sourceJoints = source.table.joints, sourceParents = source.table.parents,
                targets = new float[3 * bones * frames], played = new float[3 * bones * frames],
                rotationError = new float[bones * frames], source = new float[3 * source.joints * frames],
                contactCount = source.contactCount, contacts = new int[source.contactCount * frames],
                contactTargets = new string[source.contactCount]
            };
            for (int b = 0; b < bones; b++)
                report.bones[b] = map.BoneName(b);
            for (int i = 0; i < source.contactCount && source.table.contacts != null && i < source.table.contacts.Length; i++)
                report.contactTargets[i] = source.table.contacts[i].target;
            var jointIndex = new int[bones];
            for (int b = 0; b < bones; b++)
                for (int j = 0; j < player.Rig.JointCount; j++)
                    if (player.Rig.JointPath(j).EndsWith("/" + report.bones[b], StringComparison.Ordinal))
                        jointIndex[b] = j;
            var joints = new double[16 * player.Rig.JointCount];
            var rest = new double[16 * player.Rig.JointCount];
            player.Rig.JointMatrices(1, rest);
            int JointNamed(string joint)
            {
                for (int j = 0; j < player.Rig.JointCount; j++)
                    if (player.Rig.JointPath(j).EndsWith("/" + joint, StringComparison.Ordinal))
                        return j;
                throw new ArgumentException($"the rig has no joint {joint}");
            }
            var measured = Array.ConvertAll(job.measure ?? Array.Empty<string>(), JointNamed);
            report.measured = job.measure ?? Array.Empty<string>();
            report.measuredRest = new float[7 * measured.Length];
            for (int m = 0; m < measured.Length; m++)
            {
                for (int c = 0; c < 3; c++)
                    report.measuredRest[7 * m + c] = (float)rest[16 * measured[m] + 12 + c];
                Put(report.measuredRest, 7 * m + 3, RigMotionMap.FrameRotation(rest, 16 * measured[m]));
            }
            report.measuredPlayed = new float[7 * measured.Length * frames];
            report.sourceFloor = map.SourceFloor;
            report.levelGaze = map.LevelGaze;
            report.gazePitch = map.GazePitch;
            report.gazeTurn = map.GazeTurn;
            report.rigFloor = map.RigFloor;
            report.boneParents = new int[bones];
            report.boneRest = new float[4 * bones];
            for (int b = 0; b < bones; b++)
            {
                report.boneParents[b] = map.BoneParent(b);
                Put(report.boneRest, 4 * b, RigMotionMap.FrameRotation(rest, 16 * jointIndex[b]));
            }
            report.playedRotations = new float[4 * bones * frames];
            report.targetRotations = new float[4 * bones * frames];
            report.sourceRotations = new float[4 * source.joints * frames];
            report.root = new float[3 * frames];

            var animator = character.GetComponent<Animator>();
            if (animator == null)
                animator = character.AddComponent<Animator>();
            var graph = PlayableGraph.Create("motion");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var playable = AnimationClipPlayable.Create(graph, clip);
            AnimationPlayableOutput.Create(graph, "motion", animator).SetSourcePlayable(playable);
            var shotFrames = new HashSet<int>();
            for (int s = 0; s < (job.shots > 0 ? job.shots : frames); s++)
                shotFrames.Add(job.shots <= 0 ? s : job.shots > 1 ? (int)Math.Round((double)s * (frames - 1) / (job.shots - 1)) : 0);
            var shots = new List<MotionShot>();
            Setup setup = job.cameras != null && job.cameras.Length > 0
                ? Stage(new Job { width = job.width, height = job.height }) : null;
            int hips = Array.IndexOf(report.bones, source.table.bones[Array.FindIndex(source.table.bones, x => x.source == source.table.hips)].target);
            double worst = 0;
            string worstName = "";
            var p = new double[3];
            for (int f = 0; f < frames; f++)
            {
                playable.SetTime(f / source.frameRate);
                graph.Evaluate();
                player.Evaluate();
                for (int k = 0; k < map.Controls.Count; k++)
                {
                    var control = map.Controls[k].control;
                    for (int s = 0; s < RigControl.Slots; s++)
                    {
                        if (!control.Offers(s))
                            continue;
                        int channel = player.FindChannel(control.inputs[s]);
                        double difference = Math.Abs(player.GetChannel(channel) - result.channels[f][RigControl.Slots * k + s]);
                        if (difference > worst)
                        {
                            worst = difference;
                            worstName = $"{control.name}.{RigControl.SlotAttrs[s]} at frame {f}";
                        }
                    }
                }
                player.Rig.JointMatrices(0, joints);
                for (int b = 0; b < bones; b++)
                {
                    RigMotionMap.FramePosition(joints, 16 * jointIndex[b], p);
                    var rotation = RigMotionMap.FrameRotation(joints, 16 * jointIndex[b]);
                    var target = result.rotationTargets[f];
                    var wanted = new RigQuaternion(target[4 * b], target[4 * b + 1], target[4 * b + 2], target[4 * b + 3]);
                    report.rotationError[f * bones + b] = (float)RigQuaternion.Angle(rotation, wanted);
                    for (int c = 0; c < 3; c++)
                    {
                        report.played[3 * (f * bones + b) + c] = (float)p[c];
                        report.targets[3 * (f * bones + b) + c] = (float)result.targets[f][3 * b + c];
                    }
                }
                for (int b = 0; b < bones; b++)
                {
                    var q = RigMotionMap.FrameRotation(joints, 16 * jointIndex[b]);
                    Put(report.playedRotations, 4 * (f * bones + b), q);
                    var target = result.rotationTargets[f];
                    for (int c = 0; c < 4; c++)
                        report.targetRotations[4 * (f * bones + b) + c] = (float)target[4 * b + c];
                }
                for (int j = 0; j < source.joints; j++)
                    Put(report.sourceRotations, 4 * (f * source.joints + j), source.rotations[f * source.joints + j]);
                for (int c = 0; c < 3; c++)
                    report.root[3 * f + c] = (float)source.root[3 * f + c];
                for (int m = 0; m < measured.Length; m++)
                {
                    RigMotionMap.FramePosition(joints, 16 * measured[m], p);
                    int at = 7 * (f * measured.Length + m);
                    for (int c = 0; c < 3; c++)
                        report.measuredPlayed[at + c] = (float)p[c];
                    Put(report.measuredPlayed, at + 3, RigMotionMap.FrameRotation(joints, 16 * measured[m]));
                }
                for (int j = 0; j < source.joints; j++)
                {
                    source.Position(f, j, p);
                    for (int c = 0; c < 3; c++)
                        report.source[3 * (f * source.joints + j) + c] = (float)p[c];
                }
                for (int i = 0; i < source.contactCount; i++)
                    report.contacts[f * source.contactCount + i] = source.Contact(f, i) ? 1 : 0;
                if (setup == null || !shotFrames.Contains(f))
                    continue;
                // The cameras follow the travel when it stays in the body, and stand still when it is taken out.
                bool travels = job.rootMotion == "travel";
                float hx = travels ? (float)(map.TravelScale * source.root[3 * f]) : 0, hz = travels ? (float)(map.TravelScale * source.root[3 * f + 1]) : 0;
                foreach (var camera in job.cameras)
                {
                    var shot = new ShotCamera
                    {
                        name = camera.name, fov = camera.fov,
                        position = new[] { camera.position[0] + hx, camera.position[1], camera.position[2] + hz },
                        target = new[] { camera.target[0] + hx, camera.target[1], camera.target[2] + hz }
                    };
                    string file = $"{job.prefix}{name}_{f:D3}_{camera.name}.{(job.jpg ? "jpg" : "png")}";
                    Snap(setup, shot, Path.Combine(job.output, file), job.jpg);
                    shots.Add(new MotionShot { frame = f, camera = camera.name, file = file, position = shot.position, target = shot.target, fov = shot.fov });
                }
            }
            graph.Destroy();
            if (setup != null)
                Unstage(setup);
            report.channelDifference = worst;
            report.worstChannel = worstName;
            report.shots = shots.ToArray();
            return report;
        }
    }
}
