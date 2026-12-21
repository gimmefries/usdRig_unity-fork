// The imported character's controls against the rig evaluator. The battery (RigTestData)
// gives each pose as channel values with the evaluator's points and control frames; here the pose is
// set the way an animator sets it, on the control Transforms and channel fields, and must give
// the same points, read back the same channels, and leave every control on the rig's frame for it.
//
// Transforms hold floats, so a channel set through one comes back to within a float step of the
// value: a translation within one float ulp of its metres (6e-8 of the value), a rotation within
// about 1e-5 degrees. The points are then compared within the movement such a step can cause.

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using RigExec.Editor;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace RigExec.Tests
{
    [Serializable]
    public class ControlBatteryPose
    {
        public string name;
        public string[] inputs;
        public double[] values;
        public string points;
        public string controls;    // float64 4x4 per control, row vectors, rig space, controlPaths order
    }

    [Serializable]
    public class ControlBattery
    {
        public string asset;
        public string pointsPath;
        public string[] controlPaths;
        public ControlBatteryPose[] poses;
    }

    public class RigControlTests
    {
        static ControlBattery battery;
        static readonly Dictionary<string, float[]> points = new Dictionary<string, float[]>();
        static readonly Dictionary<string, double[]> frames = new Dictionary<string, double[]>();
        readonly List<GameObject> made = new List<GameObject>();

        static string DataFolder
        {
            get
            {
                var named = Environment.GetEnvironmentVariable("RIGEXEC_TEST_DATA");
                return string.IsNullOrEmpty(named) ? Path.Combine(Directory.GetCurrentDirectory(), "RigData") : named;
            }
        }

        [OneTimeSetUp]
        public void Load()
        {
            var file = RigTestData.Need("battery.json");
            battery = JsonUtility.FromJson<ControlBattery>(File.ReadAllText(file));
            foreach (var pose in battery.poses)
            {
                var bytes = File.ReadAllBytes(Path.Combine(DataFolder, pose.points));
                var p = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, p, 0, bytes.Length);
                points[pose.name] = p;
                bytes = File.ReadAllBytes(Path.Combine(DataFolder, pose.controls));
                var f = new double[bytes.Length / 8];
                Buffer.BlockCopy(bytes, 0, f, 0, bytes.Length);
                frames[pose.name] = f;
            }
        }

        [TearDown]
        public void Clean()
        {
            foreach (var go in made)
                if (go != null)
                    UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
        }

        RigExecPlayer Character()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(battery.asset);
            Assert.That(prefab, Is.Not.Null, $"{battery.asset} did not import as a character");
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            made.Add(go);
            var player = go.GetComponent<RigExecPlayer>();
            Assert.That(player.IsOpen, "the player opens from the imported asset when enabled");
            player.SetThreaded(false);
            return player;
        }

        static Dictionary<string, RigControl> Controls(RigExecPlayer player)
        {
            var found = new Dictionary<string, RigControl>();
            foreach (var control in player.GetComponentsInChildren<RigControl>(true))
                found[control.path] = control;
            return found;
        }

        // Pose the character through its Transforms and fields, from rest. Returns what was set where.
        static List<(RigControl control, int slot, double value)> PoseByControls(RigExecPlayer player, ControlBatteryPose pose,
                                                                                Dictionary<string, RigControl> controls)
        {
            player.ResetChannels();
            player.Evaluate();
            var set = new List<(RigControl, int, double)>();
            var channels = new Dictionary<RigControl, double[]>();
            for (int i = 0; i < pose.inputs.Length; i++)
            {
                string input = pose.inputs[i];
                int dot = input.LastIndexOf(".avars:", StringComparison.Ordinal);
                Assert.That(controls.TryGetValue(input.Substring(0, dot), out var control), $"no control for {input}");
                int slot = Array.IndexOf(RigControl.SlotAttrs, input.Substring(dot + 1));
                if (slot < 0)
                {
                    var field = control.transform.Find(input.Substring(dot + 7)).GetComponent<RigChannelValue>();
                    field.value = (float)pose.values[i];
                    continue;
                }
                if (!channels.TryGetValue(control, out var nine))
                {
                    nine = new double[RigControl.Slots];
                    for (int s = 0; s < RigControl.Slots; s++)
                        nine[s] = control.Offers(s) ? player.GetChannel(player.FindChannel(control.inputs[s])) : control.slotDefaults[s];
                    channels[control] = nine;
                }
                nine[slot] = pose.values[i];
                set.Add((control, slot, pose.values[i]));
            }
            var axes = new int[3];
            foreach (var pair in channels)
            {
                RigChannels.Order(pair.Key.rotationOrder, axes);
                pair.Key.Local(pair.Value, axes, out var position, out var rotation, out var scale);
                pair.Key.transform.localPosition = position;
                pair.Key.transform.localRotation = rotation;
                pair.Key.transform.localScale = scale;
                Assert.That(pair.Key.transform.localPosition, Is.EqualTo(position).Using(new ExactVector()));
            }
            player.Evaluate();
            return set;
        }

        class ExactVector : IEqualityComparer<Vector3>
        {
            public bool Equals(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;
            public int GetHashCode(Vector3 v) => v.GetHashCode();
        }

        static unsafe float[] RigPoints(RigExecPlayer player)
        {
            int index = player.Rig.PointsIndex(battery.pointsPath);
            var got = new float[player.Rig.PointsSize(index) * 3];
            float* data = player.Rig.PointsData(index);
            for (int i = 0; i < got.Length; i++)
                got[i] = data[i];
            return got;
        }

        [Test]
        public void TheImportedCharacterOffersTheAnimatorControlsAndNoUnbakedChannel()
        {
            var player = Character();
            Assert.That(player.ControlCount, Is.GreaterThan(200));
            foreach (var control in player.GetComponentsInChildren<RigControl>(true))
            {
                Assert.That(control.transform.parent.name, Is.EqualTo(control.name + "_space"));
                for (int s = 0; s < RigControl.Slots; s++)
                    if (control.Offers(s))
                        Assert.That(player.FindChannel(control.inputs[s]), Is.GreaterThanOrEqualTo(0));
            }
            foreach (var field in player.GetComponentsInChildren<RigChannelValue>(true))
                Assert.That(player.FindChannel(field.input), Is.GreaterThanOrEqualTo(0), field.input);
            foreach (string unbaked in player.Unbaked)
                foreach (var control in player.GetComponentsInChildren<RigControl>(true))
                    Assert.That(Array.IndexOf(control.inputs, unbaked), Is.LessThan(0), unbaked);
            TestContext.Out.WriteLine($"{player.ControlCount} controls, " +
                                      $"{player.GetComponentsInChildren<RigChannelValue>(true).Length} channel fields, " +
                                      $"{player.Unbaked.Count} unbaked channels not offered");
        }

        [Test]
        public void PosingTheControlsGivesTheWorkersPointsAndReadsBackTheChannels()
        {
            var player = Character();
            var controls = Controls(player);
            var failures = new List<string>();
            foreach (var pose in battery.poses)
            {
                var set = PoseByControls(player, pose, controls);
                double worstChannel = 0;
                foreach (var (control, slot, value) in set)
                {
                    double read = player.GetChannel(player.FindChannel(control.inputs[slot]));
                    double step = slot < 3 ? 1.2e-7 * Math.Max(1, Math.Abs(value)) : 2e-4;
                    worstChannel = Math.Max(worstChannel, Math.Abs(read - value));
                    if (Math.Abs(read - value) > step)
                        failures.Add($"{pose.name}: {control.name} slot {slot} set {value}, read back {read}");
                }
                for (int i = 0; i < pose.inputs.Length; i++)
                    if (Array.IndexOf(RigControl.SlotAttrs, pose.inputs[i].Substring(pose.inputs[i].LastIndexOf('.') + 1)) < 0)
                    {
                        double read = player.GetChannel(player.FindChannel(pose.inputs[i]));
                        if (read != (float)pose.values[i])
                            failures.Add($"{pose.name}: field {pose.inputs[i]} set {pose.values[i]}, read {read}");
                    }
                var expected = points[pose.name];
                var got = RigPoints(player);
                double worst = 0;
                for (int i = 0; i < got.Length; i++)
                    worst = Math.Max(worst, Math.Abs(got[i] - expected[i]));
                if (worst > 1e-3)
                    failures.Add($"{pose.name}: a point is {worst} cm from the evaluator's");
                TestContext.Out.WriteLine($"{pose.name}: channels within {worstChannel:G3} of the set values, " +
                                          $"points within {worst:G3} cm of the evaluator's");
            }
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        [Test]
        public void EveryControlSitsOnTheRigsFrameForIt()
        {
            var player = Character();
            var row = new Dictionary<string, int>();
            for (int i = 0; i < battery.controlPaths.Length; i++)
                row[battery.controlPaths[i]] = i;
            var controls = Controls(player);
            var failures = new List<string>();
            foreach (var pose in battery.poses)
            {
                PoseByControls(player, pose, controls);
                var worker = frames[pose.name];
                double worstPosition = 0, worstAxis = 0;
                int off = 0;
                foreach (var control in controls.Values)
                {
                    var expected = RigSpace.Frame(worker, 16 * row[control.path]);
                    var got = player.transform.worldToLocalMatrix * control.transform.localToWorldMatrix;
                    double position = (got.GetColumn(3) - expected.GetColumn(3)).magnitude, axis = 0;
                    for (int c = 0; c < 3; c++)
                        axis = Math.Max(axis, (got.GetColumn(c) - expected.GetColumn(c)).magnitude
                                              / Math.Max(1e-6f, ((Vector3)expected.GetColumn(c)).magnitude));
                    if ((position > 2e-6 || axis > 2e-5) && failures.Count < 12)
                        failures.Add($"{pose.name}: {control.name} (frame {control.FrameIndex}, space at " +
                                     $"{control.transform.parent.localPosition.ToString("F4")}) is {position} m and {axis} " +
                                     $"(axis) off its frame; expected\n{expected}got\n{got}");
                    if (position > 2e-6 || axis > 2e-5)
                        off++;
                    worstPosition = Math.Max(worstPosition, position);
                    worstAxis = Math.Max(worstAxis, axis);
                }
                TestContext.Out.WriteLine($"{pose.name}: {off} of {controls.Count} controls off; all within {worstPosition:G3} m " +
                                          $"and {worstAxis:G3} (relative axis) of the evaluator's frames");
            }
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        [Test]
        public void RotationsComeBackAsTheChannelsInEveryOrder()
        {
            var random = new System.Random(7);
            var axes = new int[3];
            var previous = new double[3];
            var scratch = new double[9];
            double worst = 0;
            foreach (string order in new[] { "XYZ", "XZY", "YXZ", "YZX", "ZXY", "ZYX" })
            {
                RigChannels.Order(order, axes);
                for (int trial = 0; trial < 400; trial++)
                {
                    double sx = random.Next(2) == 0 ? -1 : 1, sy = random.Next(2) == 0 ? -1 : 1, sz = random.Next(2) == 0 ? -1 : 1;
                    double rx = random.NextDouble() * 300 - 150, ry = random.NextDouble() * 160 - 80, rz = random.NextDouble() * 300 - 150;
                    // The middle angle must stay inside (-90, 90) for the answer to be unique.
                    double[] angles = { rx, ry, rz };
                    angles[axes[1]] = random.NextDouble() * 160 - 80;
                    var q = RigChannels.Rotation(axes, sx, sy, sz, angles[0], angles[1], angles[2]);
                    previous[0] = angles[0] + random.NextDouble() * 10 - 5;
                    previous[1] = angles[1] + random.NextDouble() * 10 - 5;
                    previous[2] = angles[2] + random.NextDouble() * 10 - 5;
                    RigChannels.Angles(q, axes, sx, sy, sz, previous, scratch);
                    for (int k = 0; k < 3; k++)
                        worst = Math.Max(worst, Math.Abs(previous[k] - angles[k]));
                }
            }
            Assert.That(worst, Is.LessThan(1e-9), "the angles that made a rotation come back from it");
            // Turning on through 180 degrees keeps counting rather than flipping.
            RigChannels.Order("XYZ", axes);
            previous[0] = previous[1] = previous[2] = 0;
            for (double angle = 0; angle <= 720; angle += 7.5)
            {
                RigChannels.Angles(RigChannels.Rotation(axes, 1, 1, 1, angle, 0, 0), axes, 1, 1, 1, previous, scratch);
                Assert.That(previous[0], Is.EqualTo(angle).Within(1e-9));
            }
        }

        [Test]
        public void AChannelIsHeldToTheRigsRange()
        {
            // Every animator control offers all nine transform channels; the ranges the rig states are on
            // its other channels (ikfk in [0, 1], footRoll in [-120, 120], ...).
            var player = Character();
            var ikfk = Array.Find(player.GetComponentsInChildren<RigChannelValue>(true),
                                  f => f.input.EndsWith("/L_Arm.avars:ikfk"));
            Assert.That(ikfk, Is.Not.Null);
            Assert.That((ikfk.hasMin, ikfk.min, ikfk.hasMax, ikfk.max), Is.EqualTo((true, 0f, true, 1f)));
            ikfk.value = 1.7f;
            player.Evaluate();
            Assert.That((ikfk.value, player.GetChannel(player.FindChannel(ikfk.input))), Is.EqualTo((1f, 1.0)));
            ikfk.value = -3f;
            player.Evaluate();
            Assert.That((ikfk.value, player.GetChannel(player.FindChannel(ikfk.input))), Is.EqualTo((0f, 0.0)));
        }

        [Test]
        public void TheInactiveSideOfAnIkFkSwitchIsNotDrawnAndABlendDrawsBoth()
        {
            // Unity picks only what OnDrawGizmos draws, and it draws nothing for a Hidden control, so
            // Hidden is what makes a control unpickable as well as invisible.
            var player = Character();
            var all = player.GetComponentsInChildren<RigControl>(true);
            RigControl Named(string name) => Array.Find(all, c => c.name == name);
            var ikfk = Array.Find(player.GetComponentsInChildren<RigChannelValue>(true), f => f.input.EndsWith("/L_Arm.avars:ikfk"));
            RigControl[] fk = { Named("L_UpArm"), Named("L_LoArm"), Named("L_Hand") };
            RigControl[] ik = { Named("L_ArmIK"), Named("L_ArmPV") };
            Assert.That(Array.TrueForAll(fk, c => c != null && c.guide.opacitySource.EndsWith("/L_Arm.avars:ikfk")), "FK arm follows ikfk");
            Assert.That(Array.TrueForAll(ik, c => c != null && c.guide.opacitySource.EndsWith("/L_Arm.avars:ikfk")), "IK arm follows ikfk");
            string Seen() => string.Join(", ", Array.ConvertAll(fk, c => $"{c.name} {(c.Hidden ? "hidden" : c.Opacity.ToString("F2"))}"))
                             + "; " + string.Join(", ", Array.ConvertAll(ik, c => $"{c.name} {(c.Hidden ? "hidden" : c.Opacity.ToString("F2"))}"));

            ikfk.value = 0;   // FK
            player.Evaluate();
            Assert.That(Array.TrueForAll(fk, c => !c.Hidden && c.Opacity == 1), Seen());
            Assert.That(Array.TrueForAll(ik, c => c.Inactive && c.Hidden), Seen());
            TestContext.Out.WriteLine("ikfk 0: " + Seen());
            ikfk.value = 1;   // IK
            player.Evaluate();
            Assert.That(Array.TrueForAll(fk, c => c.Inactive && c.Hidden), Seen());
            Assert.That(Array.TrueForAll(ik, c => !c.Hidden && c.Opacity == 1), Seen());
            TestContext.Out.WriteLine("ikfk 1: " + Seen());
            ikfk.value = 0.5f;
            player.Evaluate();
            Assert.That(Array.TrueForAll(fk, c => !c.Hidden && c.Opacity == 0.5f) && Array.TrueForAll(ik, c => !c.Hidden && c.Opacity == 0.5f), Seen());
            TestContext.Out.WriteLine("ikfk 0.5: " + Seen());
            ikfk.value = 0.05f;   // a little IK still has an effect: drawn, no fainter than the rig's minimum
            player.Evaluate();
            Assert.That(Array.TrueForAll(ik, c => !c.Hidden && Mathf.Approximately(c.Opacity, c.guide.opacityMin)), Seen());
            ikfk.value = 0;
            player.Evaluate();
            player.showInactiveControls = true;
            Assert.That(Array.TrueForAll(ik, c => c.Inactive && !c.Hidden && Mathf.Approximately(c.Opacity, c.guide.opacityMin)), Seen());
            player.showInactiveControls = false;
            var keyed = ik[0].transform.localPosition;
            Assert.That(ik[0].Hidden && ik[0].transform.localPosition == keyed, "a hidden control keeps its values");
        }

        [Test]
        public void ReimportKeepsAClipsBindingsAndASceneOverride()
        {
            var player = Character();
            var character = player.gameObject;
            var clip = RigExecSample.WalkClip(character);
            var bindings = AnimationUtility.GetCurveBindings(clip);
            Assert.That(bindings.Length, Is.GreaterThan(20));
            var foot = character.GetComponentsInChildren<RigControl>(true);
            var moved = Array.Find(foot, c => c.name == "L_LegIK").transform;
            moved.localPosition += new Vector3(0, 0.1f, 0);
            PrefabUtility.RecordPrefabInstancePropertyModifications(moved);
            var kept = moved.localPosition;

            AssetDatabase.ImportAsset(battery.asset, ImportAssetOptions.ForceUpdate);

            Assert.That(character != null, "the instance survives the reimport");
            foreach (var binding in bindings)
                Assert.That(AnimationUtility.GetAnimatedObject(character, binding), Is.Not.Null, binding.path);
            var again = Array.Find(character.GetComponentsInChildren<RigControl>(true), c => c.name == "L_LegIK").transform;
            Assert.That(again.localPosition, Is.EqualTo(kept).Using(new ExactVector()), "the scene's override is kept");
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(again), Is.True);
        }

        // Undoing a control move on a prefab instance makes Unity merge the instance again, disabling and
        // enabling its components. The rig stays open through that (opening it again took about two
        // seconds per undo), and the character goes back to the earlier pose; a redo comes back to the move.
        [Test]
        public void UndoingAControlMoveKeepsTheRigOpenAndGoesBackToTheEarlierPose()
        {
            var player = Character();
            var leg = Array.Find(player.GetComponentsInChildren<RigControl>(true), c => c.name == "L_LegIK");
            int ty = player.FindChannel(leg.inputs[Array.IndexOf(RigControl.SlotAttrs, "avars:ty")]);
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(leg), Is.True);
            player.Evaluate();
            double rest = player.GetChannel(ty);
            var rig = player.Rig;
            var meshes = player.GetComponentsInChildren<MeshRenderer>(true);

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(leg.transform, "Move control");
            leg.transform.localPosition += new Vector3(0, 0.05f, 0);
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            player.Evaluate();
            double moved = player.GetChannel(ty);
            Assert.That(moved, Is.Not.EqualTo(rest).Within(1.0));

            var watch = System.Diagnostics.Stopwatch.StartNew();
            Undo.PerformUndo();
            player.Evaluate();
            double undoMs = watch.Elapsed.TotalMilliseconds;
            Assert.That(player.IsOpen && ReferenceEquals(player.Rig, rig), "the undo did not open the rig again");
            Assert.That(player.GetChannel(ty), Is.EqualTo(rest).Within(1e-4), "back to the earlier pose");
            Assert.That(Array.TrueForAll(meshes, m => m != null), "the meshes are still drawn");

            watch.Restart();
            Undo.PerformRedo();
            player.Evaluate();
            double redoMs = watch.Elapsed.TotalMilliseconds;
            Assert.That(player.IsOpen && ReferenceEquals(player.Rig, rig), "the redo did not open the rig again");
            Assert.That(player.GetChannel(ty), Is.EqualTo(moved).Within(1e-4), "the move again");
            TestContext.Out.WriteLine($"undo and evaluate {undoMs:F1} ms, redo and evaluate {redoMs:F1} ms");
        }

        [Test]
        public void NothingAllocatesPerFrameWithControls()
        {
            var player = Character();
            var controls = Controls(player);
            var axes = new int[3];
            var frameSteps = new List<(Transform t, Vector3 p, Quaternion r)[]>();
            foreach (var pose in battery.poses)
            {
                PoseByControls(player, pose, controls);
                var step = new List<(Transform, Vector3, Quaternion)>();
                foreach (var control in controls.Values)
                    step.Add((control.transform, control.transform.localPosition, control.transform.localRotation));
                frameSteps.Add(step.ToArray());
            }
            void Frame(int k)
            {
                foreach (var (t, p, r) in frameSteps[k % frameSteps.Count])
                {
                    t.localPosition = p;
                    t.localRotation = r;
                }
                player.Evaluate();
            }
            for (int k = 0; k < 2 * frameSteps.Count; k++)
                Frame(k);
            for (int k = 0; k < frameSteps.Count; k++)
            {
                int frame = k + 1;
                Assert.That(() => Frame(frame), Is.Not.AllocatingGCMemory(), battery.poses[frame % frameSteps.Count].name);
            }
            Assert.That(() => { player.Evaluate(); }, Is.Not.AllocatingGCMemory());
            Assert.That(player.Evaluate(), Is.False, "nothing changed, so nothing executes");
        }
    }
}
