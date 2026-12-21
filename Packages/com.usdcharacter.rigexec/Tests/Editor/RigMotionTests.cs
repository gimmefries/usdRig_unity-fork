// Motion onto the controls (RigNpz, RigMotionMap, RigMotionBake) on small synthetic clips written
// here, so nothing depends on a generated clip: the .npz reader against arrays of known values, the
// rest alignment (a source standing in its T-pose puts the Biped's arms level, though the Biped rests
// in an A-pose), and the clip's round trip (baked, played through an Animator, the rig is given what
// the mapper solved, at every key). The character and the motion table are the ones
// the test data holds (battery.json, kimodo_soma77.json; RigTestData).

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using RigExec.Editor;

namespace RigExec.Tests
{
    public class RigMotionTests
    {
        static string DataFolder
        {
            get
            {
                var named = Environment.GetEnvironmentVariable("RIGEXEC_TEST_DATA");
                return string.IsNullOrEmpty(named) ? Path.Combine(Directory.GetCurrentDirectory(), "RigData") : named;
            }
        }

        readonly List<GameObject> made = new List<GameObject>();
        readonly List<string> files = new List<string>();

        [TearDown]
        public void Clean()
        {
            foreach (var go in made)
                if (go != null)
                    UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
            foreach (var file in files)
                File.Delete(file);
            files.Clear();
        }

        // ---- writing .npy and .npz, as NumPy does ----

        static byte[] Npy(string descr, int[] shape, Action<BinaryWriter> values)
        {
            string header = $"{{'descr': '{descr}', 'fortran_order': False, 'shape': ({string.Join(", ", shape)}{(shape.Length == 1 ? "," : "")}), }}";
            int pad = 64 - (10 + header.Length + 1) % 64;
            header += new string(' ', pad % 64) + "\n";
            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new byte[] { 0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0 });
                writer.Write((ushort)header.Length);
                writer.Write(Encoding.ASCII.GetBytes(header));
                values(writer);
            }
            return stream.ToArray();
        }

        static byte[] Npz(Dictionary<string, byte[]> arrays, bool deflate)
        {
            var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                foreach (var pair in arrays)
                {
                    var entry = zip.CreateEntry(pair.Key + ".npy", deflate ? System.IO.Compression.CompressionLevel.Optimal
                                                                           : System.IO.Compression.CompressionLevel.NoCompression);
                    using (var to = entry.Open())
                        to.Write(pair.Value, 0, pair.Value.Length);
                }
            return stream.ToArray();
        }

        [Test]
        public void TheReaderGivesBackTheArraysAsWritten([Values(false, true)] bool deflate)
        {
            var arrays = new Dictionary<string, byte[]>
            {
                ["rotations"] = Npy("<f4", new[] { 2, 3, 3, 3 }, w => { for (int i = 0; i < 54; i++) w.Write(0.25f * i - 3); }),
                ["roots"] = Npy("<f8", new[] { 4 }, w => { foreach (double v in new[] { 1e-9, -2.5, 3.0, 1e12 }) w.Write(v); }),
                ["contacts"] = Npy("|b1", new[] { 3, 2 }, w => { foreach (bool v in new[] { true, false, false, true, true, true }) w.Write(v); }),
                ["counts"] = Npy("<i4", new[] { 2 }, w => { w.Write(-7); w.Write(123456); }),
            };
            var read = RigNpz.Read(Npz(arrays, deflate), "synthetic");
            Assert.That(read.Keys, Is.EquivalentTo(arrays.Keys));
            Assert.That(read["rotations"].shape, Is.EqualTo(new[] { 2, 3, 3, 3 }));
            Assert.That(read["rotations"].Stride, Is.EqualTo(27));
            for (int i = 0; i < 54; i++)
                Assert.That(read["rotations"].values[i], Is.EqualTo((double)(0.25f * i - 3)));
            Assert.That(read["roots"].values, Is.EqualTo(new[] { 1e-9, -2.5, 3.0, 1e12 }));
            Assert.That(read["contacts"].shape, Is.EqualTo(new[] { 3, 2 }));
            Assert.That(read["contacts"].values, Is.EqualTo(new double[] { 1, 0, 0, 1, 1, 1 }));
            Assert.That(read["counts"].values, Is.EqualTo(new double[] { -7, 123456 }));
            var fortran = Npy("<f4", new[] { 1 }, w => w.Write(1f));
            var text = Encoding.ASCII.GetString(fortran).Replace("False", "True ");
            Assert.Throws<InvalidDataException>(() => RigNpz.ReadNpy(Encoding.ASCII.GetBytes(text), "fortran"));
        }

        // ---- a synthetic source on the table's skeleton ----

        static RigMotionTable Table()
        {
            var file = RigTestData.Table("kimodo_soma77.json");
            return RigMotionTable.FromJson(File.ReadAllText(file));
        }

        // A T-pose for the table's skeleton, in metres: arms out along x, legs down, feet forward.
        static double[] Offset(string joint)
        {
            double side = joint.StartsWith("Left") ? 1 : joint.StartsWith("Right") ? -1 : 0;
            string bare = joint.StartsWith("Left") ? joint.Substring(4) : joint.StartsWith("Right") ? joint.Substring(5) : joint;
            switch (bare)
            {
                case "Hips": return new[] { 0, 0.95, 0 };
                case "Spine1": case "Spine2": return new[] { 0, 0.1, 0 };
                case "Chest": return new[] { 0, 0.12, 0 };
                case "Neck1": return new[] { 0, 0.15, 0 };
                case "Neck2": return new[] { 0, 0.05, 0 };
                case "Head": return new[] { 0, 0.06, 0 };
                case "HeadEnd": return new[] { 0, 0.18, 0 };
                case "Jaw": return new[] { 0, 0.005, 0.03 };     // the jaw's pivot and the eyes where Kimodo's are
                case "Eye": return new[] { side * 0.032, 0.054, 0.076 };
                case "Shoulder": return new[] { side * 0.03, 0.1, 0 };
                case "Arm": return new[] { side * 0.15, 0, -0.05 };
                case "ForeArm": return new[] { side * 0.28, 0, 0 };
                case "Hand": return new[] { side * 0.26, 0, 0 };
                case "Leg": return new[] { side * 0.1, -0.05, 0 };
                case "Shin": return new[] { 0, -0.43, 0 };
                case "Foot": return new[] { 0, -0.42, 0 };
                case "ToeBase": return new[] { 0, -0.05, 0.12 };
                case "ToeEnd": return new[] { 0, 0, 0.06 };
                case "HandIndex1": return new[] { side * 0.09, 0, 0.02 };
                case "HandMiddle1": return new[] { side * 0.09, 0, 0 };
                case "HandRing1": return new[] { side * 0.085, 0, -0.012 };
                case "HandPinky1": return new[] { side * 0.08, 0, -0.024 };
                default: return new[] { side * 0.03, 0, bare.Contains("Thumb") ? 0.02 : 0 };   // fingers, along the hand
            }
        }

        // The same skeleton made awkward in the ways real ones are: the head's bones crane forward though the face
        // is level, the foot bone slopes more steeply to a lower ball, and the spine curves back and then forward.
        static double[] AwkwardOffset(string joint)
        {
            double side = joint.StartsWith("Left") ? 1 : joint.StartsWith("Right") ? -1 : 0;
            string bare = joint.StartsWith("Left") ? joint.Substring(4) : joint.StartsWith("Right") ? joint.Substring(5) : joint;
            switch (bare)
            {
                case "Spine1": return new[] { 0, 0.1, -0.03 };
                case "Spine2": return new[] { 0, 0.1, -0.01 };
                case "Chest": return new[] { 0, 0.12, 0.03 };
                case "Neck1": return new[] { 0, 0.14, 0.06 };
                case "Neck2": return new[] { 0, 0.05, 0.03 };
                case "Head": return new[] { 0, 0.05, 0.04 };
                case "HeadEnd": return new[] { 0, 0.15, 0.09 };
                case "ToeBase": return new[] { 0, -0.09, 0.1 };
                case "ToeEnd": return new[] { 0, -0.01, 0.06 };
                case "Jaw": case "Eye":
                    // Craned: the head's rest turns the face 20 degrees down; the clip turns the head back up.
                    var v = Offset(joint);
                    Crane.Rotate(v);
                    return v;
                default: return Offset(joint);
            }
        }

        static readonly RigQuaternion Crane = RigQuaternion.Axis(0, 20);

        /// <summary>A clip on the table's skeleton: `turn(frame, joint)` gives each joint's local rotation and
        /// `hips(frame)` the hips' place (metres), laid out down the hierarchy.</summary>
        string Clip(RigMotionTable table, int frames, Func<int, int, RigQuaternion> turn, Func<int, double[]> hips,
                    Func<string, double[]> offsets = null)
        {
            offsets = offsets ?? Offset;
            int joints = table.joints.Length;
            var world = new RigQuaternion[frames * joints];
            var position = new double[3 * frames * joints];
            var v = new double[3];
            for (int f = 0; f < frames; f++)
                for (int j = 0; j < joints; j++)
                {
                    int p = table.parents[j], i = f * joints + j;
                    var local = turn(f, j);
                    world[i] = p < 0 ? local : (world[f * joints + p] * local).Normalized;
                    var offset = p < 0 ? hips(f) : offsets(table.joints[j]);
                    Array.Copy(offset, v, 3);
                    if (p >= 0)
                        world[f * joints + p].Rotate(v);
                    for (int c = 0; c < 3; c++)
                        position[3 * i + c] = (p < 0 ? 0 : position[3 * (f * joints + p) + c]) + v[c];
                }
            var m = new double[9];
            var arrays = new Dictionary<string, byte[]>
            {
                ["global_rot_mats"] = Npy("<f4", new[] { frames, joints, 3, 3 }, w =>
                {
                    foreach (var q in world)
                    {
                        q.ToMatrix(m);
                        foreach (double x in m)
                            w.Write((float)x);
                    }
                }),
                ["posed_joints"] = Npy("<f4", new[] { frames, joints, 3 }, w => { foreach (double x in position) w.Write((float)x); }),
                ["smooth_root_pos"] = Npy("<f4", new[] { frames, 3 }, w =>
                {
                    for (int f = 0; f < frames; f++)
                    {
                        w.Write((float)position[3 * f * joints]);
                        w.Write(0f);
                        w.Write((float)position[3 * f * joints + 2]);
                    }
                }),
                ["global_root_heading"] = Npy("<f4", new[] { frames, 2 }, w => { for (int f = 0; f < frames; f++) { w.Write(1f); w.Write(0f); } }),
                ["foot_contacts"] = Npy("|b1", new[] { frames, 6 }, w => { for (int i = 0; i < 6 * frames; i++) w.Write(true); }),
            };
            string file = Path.Combine(Path.GetTempPath(), $"rigexec_motion_{Guid.NewGuid():N}.npz");
            File.WriteAllBytes(file, Npz(arrays, false));
            files.Add(file);
            return file;
        }

        GameObject Character()
        {
            var battery = JsonUtility.FromJson<ControlBattery>(File.ReadAllText(RigTestData.Need("battery.json")));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(battery.asset);
            Assert.That(prefab, Is.Not.Null, $"{battery.asset} did not import as a character");
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            made.Add(go);
            var player = go.GetComponent<RigExecPlayer>();
            Assert.That(player.IsOpen, "the player opens from the imported asset when enabled");
            player.SetThreaded(false);
            return go;
        }

        static int BoneOf(RigMotionMap map, string joint)
        {
            for (int b = 0; b < map.BoneCount; b++)
                if (map.BoneName(b) == joint)
                    return b;
            throw new ArgumentException(joint);
        }

        static double BelowLevel(RigMotionMap map, string from, string to)
        {
            int a = BoneOf(map, from), b = BoneOf(map, to);
            double dx = map.Position[3 * b] - map.Position[3 * a], dy = map.Position[3 * b + 1] - map.Position[3 * a + 1];
            double dz = map.Position[3 * b + 2] - map.Position[3 * a + 2];
            return Math.Atan2(-dy, Math.Sqrt(dx * dx + dz * dz)) * 180 / Math.PI;
        }

        [Test]
        public void ASourceInItsTPosePutsTheArmsLevel()
        {
            var table = Table();
            var identity = new RigQuaternion(1, 0, 0, 0);
            string npz = Clip(table, 2, (f, j) => identity, f => new[] { 0, 0.95, 0 });
            var character = Character();
            var result = RigMotionBake.Bake(character, npz, JsonUtility.ToJson(table), RigRootMotion.Travel);
            var map = result.map;
            foreach (var side in new[] { "l", "r" })
            {
                double upper = BelowLevel(map, $"shoulder_{side}_def", $"elbow_{side}_def");
                double fore = BelowLevel(map, $"elbow_{side}_def", $"wrist_{side}_def");
                TestContext.Out.WriteLine($"{side}: upper arm {upper:F2} degrees below level, forearm {fore:F2}");
                Assert.That(Math.Abs(upper), Is.LessThan(2.0), $"{side} upper arm");
                Assert.That(Math.Abs(fore), Is.LessThan(2.0), $"{side} forearm");
                double thigh = BelowLevel(map, $"thigh_{side}_def", $"knee_{side}_def");
                Assert.That(thigh, Is.GreaterThan(80.0), $"{side} thigh hangs down");
            }
            // At rest the Biped's arms hang well below level; the T-pose is the alignment's doing.
            using (var rig = new NativeRig(character.GetComponent<RigExecPlayer>().asset.rigexec, "rest"))
            {
                var rest = new double[16 * rig.JointCount];
                rig.JointMatrices(1, rest);
                int Joint(string name)
                {
                    for (int j = 0; j < rig.JointCount; j++)
                        if (rig.JointPath(j).EndsWith("/" + name))
                            return j;
                    return -1;
                }
                int s = Joint("shoulder_l_def"), e = Joint("elbow_l_def");
                double drop = Math.Atan2(rest[16 * s + 13] - rest[16 * e + 13],
                                         Math.Abs(rest[16 * e + 12] - rest[16 * s + 12])) * 180 / Math.PI;
                Assert.That(drop, Is.GreaterThan(30.0), "the Biped rests in an A-pose");
            }
        }

        static double Pitch(double[] v) => Math.Atan2(-v[1], Math.Sqrt(v[0] * v[0] + v[2] * v[2])) * 180 / Math.PI;

        [Test]
        public void AnAwkwardSourceGivesALevelGazeAFlatFootAndItsChestPlace()
        {
            var table = Table();
            int head = table.Joint("Head");
            var identity = new RigQuaternion(1, 0, 0, 0);
            string npz = Clip(table, 2, (f, j) => j == head ? Crane.Conjugate : identity, f => new[] { 0, 0.95, 0 }, AwkwardOffset);
            var character = Character();
            var result = RigMotionBake.Bake(character, npz, JsonUtility.ToJson(table), RigRootMotion.Travel);
            var map = result.map;
            using (var rig = new NativeRig(character.GetComponent<RigExecPlayer>().asset.rigexec, "rest"))
            {
                var rest = new double[16 * rig.JointCount];
                rig.JointMatrices(1, rest);
                int Joint(string name)
                {
                    for (int j = 0; j < rig.JointCount; j++)
                        if (rig.JointPath(j).EndsWith("/" + name))
                            return j;
                    throw new ArgumentException(name);
                }
                RigQuaternion FromRest(string bone) =>
                    (map.Rotation[BoneOf(map, bone)] * RigMotionMap.FrameRotation(rest, 16 * Joint(bone)).Conjugate).Normalized;

                // The gaze: the rig's face (jaw to eyes) as the skull carries it, against the same at rest.
                var face = new double[3];
                for (int c = 0; c < 3; c++)
                    face[c] = (rest[16 * Joint("eye_l_def") + 12 + c] + rest[16 * Joint("eye_r_def") + 12 + c]) / 2 - rest[16 * Joint("jaw_def") + 12 + c];
                double restPitch = Pitch(face);
                FromRest("skull_def").Rotate(face);
                TestContext.Out.WriteLine($"gaze {Pitch(face) - restPitch:F2} degrees from the rest gaze");
                Assert.That(Math.Abs(Pitch(face) - restPitch), Is.LessThan(2.0), "a level gaze");

                foreach (var side in new[] { "l", "r" })
                {
                    var up = new double[] { 0, 1, 0 };
                    FromRest($"ankle_{side}_def").Rotate(up);
                    double tilt = Math.Acos(Math.Min(1, up[1])) * 180 / Math.PI;
                    int ball = BoneOf(map, $"ball_{side}_def"), toe = BoneOf(map, $"toe_{side}_def");
                    double ballLift = map.Position[3 * ball + 1] - rest[16 * Joint($"ball_{side}_def") + 13];
                    double toeLift = map.Position[3 * toe + 1] - rest[16 * Joint($"toe_{side}_def") + 13];
                    TestContext.Out.WriteLine($"{side} foot: sole tilt {tilt:F2} degrees, ball {ballLift:F2} cm, toe {toeLift:F2} cm off the floor");
                    Assert.That(tilt, Is.LessThan(2.0), $"{side} sole flat");
                    Assert.That(Math.Abs(toeLift), Is.LessThan(1.0), $"{side} toe down");
                    Assert.That(Math.Abs(ballLift), Is.LessThan(1.0), $"{side} ball down");
                }
            }

            // The chest's top where the source's is: its Neck1, scaled about the floor like the hips.
            var neck = new double[3];
            result.source.Position(0, table.Joint("Neck1"), neck);
            int top = BoneOf(map, "neck_base_def");
            double[] wanted = { map.Scale * neck[0], map.Scale * (neck[1] - map.SourceFloor) + map.RigFloor, map.Scale * neck[2] };
            double off = 0;
            for (int c = 0; c < 3; c++)
                off += (map.Position[3 * top + c] - wanted[c]) * (map.Position[3 * top + c] - wanted[c]);
            off = Math.Sqrt(off);
            TestContext.Out.WriteLine($"chest top {off:F2} cm from the source's");
            Assert.That(off, Is.LessThan(1.0), "the chest where the source's is");
        }

        // The world slide of each planted ankle over a clip whose feet are flagged planted throughout while the hips
        // walk forward 1 cm a frame and sink: played back through an Animator, the travel put back when it was
        // taken out.
        double PlantedSlide(RigRootMotion rootMotion, out double unpinned)
        {
            var table = Table();
            int frames = 8;
            var identity = new RigQuaternion(1, 0, 0, 0);
            string npz = Clip(table, frames, (f, j) => identity, f => new[] { 0, 0.95 - 0.004 * f, 0.01 * f });
            var character = Character();
            var player = character.GetComponent<RigExecPlayer>();
            var result = RigMotionBake.Bake(character, npz, JsonUtility.ToJson(table), rootMotion);
            unpinned = 100 * 0.01 * (frames - 1) * result.map.Scale;
            var animator = character.AddComponent<Animator>();
            var graph = PlayableGraph.Create("planted");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, result.clip);
                AnimationPlayableOutput.Create(graph, "planted", animator).SetSourcePlayable(playable);
                var joints = new double[16 * player.Rig.JointCount];
                var ankles = new List<int>();
                for (int j = 0; j < player.Rig.JointCount; j++)
                    if (player.Rig.JointPath(j).EndsWith("/ankle_l_def") || player.Rig.JointPath(j).EndsWith("/ankle_r_def"))
                        ankles.Add(j);
                var first = new double[2 * ankles.Count];
                double worst = 0;
                for (int f = 0; f < frames; f++)
                {
                    playable.SetTime(f / result.source.frameRate);
                    graph.Evaluate();
                    player.Evaluate();
                    player.Rig.JointMatrices(0, joints);
                    for (int k = 0; k < ankles.Count; k++)
                    {
                        double x = joints[16 * ankles[k] + 12], z = joints[16 * ankles[k] + 14];
                        if (result.source.inPlace)
                        {
                            x += result.map.Scale * result.source.root[3 * f];
                            z += result.map.Scale * result.source.root[3 * f + 1];
                        }
                        if (f == 0)
                        {
                            first[2 * k] = x;
                            first[2 * k + 1] = z;
                        }
                        worst = Math.Max(worst, Math.Sqrt((x - first[2 * k]) * (x - first[2 * k]) + (z - first[2 * k + 1]) * (z - first[2 * k + 1])));
                    }
                }
                return worst;
            }
            finally
            {
                graph.Destroy();
            }
        }

        [TestCase(RigRootMotion.InPlace)]
        [TestCase(RigRootMotion.Travel)]
        public void TheDefaultBakeHoldsPlantedFeet(RigRootMotion rootMotion)
        {
            double slide = PlantedSlide(rootMotion, out double unpinned);
            TestContext.Out.WriteLine($"{rootMotion}: planted ankles slide {slide:F3} cm in the world (the hips travel {unpinned:F1} cm)");
            Assert.That(slide, Is.LessThan(0.5), "planted feet held");
        }

        // The face's elevation per frame as played: the rig's resting face (level, square to the eyes) turned by the
        // skull from its rest.
        double[] FaceElevations(GameObject character, RigMotionBake.Result result)
        {
            var player = character.GetComponent<RigExecPlayer>();
            var animator = character.GetComponent<Animator>();
            if (animator == null)
                animator = character.AddComponent<Animator>();
            var graph = PlayableGraph.Create("gaze");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, result.clip);
                AnimationPlayableOutput.Create(graph, "gaze", animator).SetSourcePlayable(playable);
                var rest = new double[16 * player.Rig.JointCount];
                var joints = new double[16 * player.Rig.JointCount];
                player.Rig.JointMatrices(1, rest);
                int Joint(string name)
                {
                    for (int j = 0; j < player.Rig.JointCount; j++)
                        if (player.Rig.JointPath(j).EndsWith("/" + name))
                            return j;
                    throw new ArgumentException(name);
                }
                int skull = Joint("skull_def"), left = Joint("eye_l_def"), right = Joint("eye_r_def");
                double ax = rest[16 * left + 12] - rest[16 * right + 12], az = rest[16 * left + 14] - rest[16 * right + 14];
                double n = Math.Sqrt(ax * ax + az * az);
                var restSkull = RigMotionMap.FrameRotation(rest, 16 * skull);
                var elevations = new double[result.channels.Count];
                for (int f = 0; f < elevations.Length; f++)
                {
                    playable.SetTime(f / result.source.frameRate);
                    graph.Evaluate();
                    player.Evaluate();
                    player.Rig.JointMatrices(0, joints);
                    var face = new[] { -az / n, 0, ax / n };   // the eyes' line crossed with up
                    (RigMotionMap.FrameRotation(joints, 16 * skull) * restSkull.Conjugate).Rotate(face);
                    elevations[f] = -Pitch(face);
                }
                return elevations;
            }
            finally
            {
                graph.Destroy();
            }
        }

        [Test]
        public void LevelGazeTakesOutTheAveragePitchAndKeepsTheNod()
        {
            var table = Table();
            int frames = 8, head = table.Joint("Head");
            var identity = new RigQuaternion(1, 0, 0, 0);
            // Looking 20 degrees down throughout, nodding 5 either way.
            string npz = Clip(table, frames, (f, j) => j == head ? RigQuaternion.Axis(0, 20 + 5 * Math.Sin(2 * Math.PI * f / frames)) : identity,
                              f => new[] { 0, 0.95, 0 });
            var character = Character();
            var levelled = RigMotionBake.Bake(character, npz, JsonUtility.ToJson(table), RigRootMotion.InPlace, levelGaze: 1);
            var face = FaceElevations(character, levelled);
            double mean = 0, low = double.MaxValue, high = double.MinValue;
            foreach (double e in face)
            {
                mean += e / face.Length;
                low = Math.Min(low, e);
                high = Math.Max(high, e);
            }
            TestContext.Out.WriteLine($"level gaze 1: the clip looked {levelled.map.GazePitch:F2} degrees up on average, raised by " +
                                      $"{levelled.map.GazeTurn:F2}; played face {mean:F2} on average, from {low:F2} to {high:F2}");
            Assert.That(Math.Abs(mean), Is.LessThan(1.0), "level on average");
            Assert.That(high - low, Is.EqualTo(10.0).Within(1.0), "the nod kept");

            // Amount 0 changes nothing: the same bake as a table that cannot level the gaze at all.
            var none = RigMotionBake.Bake(character, npz, JsonUtility.ToJson(table), RigRootMotion.InPlace, levelGaze: 0);
            table.gaze = null;
            table.gazeNeck = null;
            var without = RigMotionBake.Bake(character, npz, JsonUtility.ToJson(table), RigRootMotion.InPlace);
            for (int f = 0; f < frames; f++)
                for (int i = 0; i < none.channels[f].Length; i++)
                    Assert.That(none.channels[f][i], Is.EqualTo(without.channels[f][i]), $"channel {i} at frame {f}");
        }

        [Test]
        public void ABakedClipGivesTheRigTheSolvedChannelsAtEveryKey()
        {
            var table = Table();
            int frames = 8;
            int leftArm = table.Joint("LeftArm"), rightForeArm = table.Joint("RightForeArm"), spine = table.Joint("Spine2");
            int leftShin = table.Joint("LeftShin"), hipsJoint = table.Joint("Hips");
            string npz = Clip(table, frames, (f, j) =>
            {
                double phase = 2 * Math.PI * f / frames;
                if (j == leftArm) return RigQuaternion.Axis(2, -60 + 20 * Math.Sin(phase)) * RigQuaternion.Axis(1, 15 * Math.Cos(phase));
                if (j == rightForeArm) return RigQuaternion.Axis(1, 40 + 30 * Math.Sin(phase));
                if (j == spine) return RigQuaternion.Axis(0, 10 * Math.Sin(phase));
                if (j == leftShin) return RigQuaternion.Axis(0, 30 + 20 * Math.Sin(phase));
                if (j == hipsJoint) return RigQuaternion.Axis(1, 25 * Math.Sin(phase));
                return new RigQuaternion(1, 0, 0, 0);
            }, f => new[] { 0.05 * Math.Sin(2 * Math.PI * f / frames), 0.93, 0.1 * f });
            var character = Character();
            var player = character.GetComponent<RigExecPlayer>();
            var result = RigMotionBake.Bake(character, npz, JsonUtility.ToJson(table), RigRootMotion.Travel);
            Assert.That(result.channels.Count, Is.EqualTo(frames));
            foreach (var binding in AnimationUtility.GetCurveBindings(result.clip))
                Assert.That(AnimationUtility.GetEditorCurve(result.clip, binding).length,
                            binding.type == typeof(RigChannelValue) ? Is.EqualTo(2) : Is.EqualTo(frames), binding.propertyName);

            var animator = character.AddComponent<Animator>();
            var graph = PlayableGraph.Create("round trip");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, result.clip);
                AnimationPlayableOutput.Create(graph, "round trip", animator).SetSourcePlayable(playable);
                double worstTurn = 0, worstMove = 0;
                for (int f = 0; f < frames; f++)
                {
                    playable.SetTime(f / result.source.frameRate);
                    graph.Evaluate();
                    player.Evaluate();
                    for (int k = 0; k < result.map.Controls.Count; k++)
                    {
                        var control = result.map.Controls[k].control;
                        for (int s = 0; s < RigControl.Slots; s++)
                        {
                            if (!control.Offers(s))
                                continue;
                            double got = player.GetChannel(player.FindChannel(control.inputs[s]));
                            double want = result.channels[f][RigControl.Slots * k + s];
                            double off = Math.Abs(got - want);
                            if (s < 3)
                                worstMove = Math.Max(worstMove, off);
                            else if (s < 6)
                                worstTurn = Math.Max(worstTurn, off);
                            Assert.That(off, Is.LessThan(s < 3 ? 1e-3 : s < 6 ? 2e-3 : 1e-6),
                                        $"{control.name}.{RigControl.SlotAttrs[s]} at frame {f}");
                        }
                    }
                    foreach (var hold in result.map.Holds)
                        Assert.That(player.GetChannel(player.FindChannel(hold.field.input)), Is.EqualTo(hold.value),
                                    $"{hold.control.name}.{hold.field.name} held");
                }
                TestContext.Out.WriteLine($"{result.map.Controls.Count} controls over {frames} keys: played translations within " +
                                          $"{worstMove:G3} cm, rotations within {worstTurn:G3} degrees of the solved");
            }
            finally
            {
                graph.Destroy();
            }
        }

        [Serializable]
        class PythonControl
        {
            public string name;
            public string[] attrs;
            public double[] values;     // frame-major: values[frame * attrs.Length + i]
        }

        [Serializable]
        class PythonRoot
        {
            public double[] x, z, turn;
        }

        [Serializable]
        class PythonClip
        {
            public string format;
            public int frames;
            public double scale, travelScale;
            public RigMotionRecord options;
            public PythonControl[] controls;
            public RigMotionHold[] holds;
            public PythonRoot root;
        }

        // The reference Python bake and this one on the same clip and character: the same channels, for every choice
        // the table offers. The test data holds the first frames of a Kimodo walk baked in Python, in
        // RigData/agreement: walk.motion.json with the table's defaults, and walk.<option>.motion.json for each other
        // option of a group. Each is baked here with the choices its file records.
        [Test]
        public void ThePythonBakeGivesTheseChannels()
        {
            string folder = Path.Combine(DataFolder, "agreement");
            string npz = Path.Combine(folder, "walk.npz"), defaults = Path.Combine(folder, "walk.motion.json");
            RigTestData.Need(Path.Combine("agreement", "walk.npz"), "a Kimodo walk and its Python bakes (agreement/)");
            RigTestData.Need(Path.Combine("agreement", "walk.motion.json"), "a Kimodo walk and its Python bakes (agreement/)");
            var table = Table();
            var compared = new HashSet<string>();
            var files = Directory.GetFiles(folder, "walk*.motion.json");
            Array.Sort(files, StringComparer.Ordinal);
            foreach (var file in files)
            {
                var python = JsonUtility.FromJson<PythonClip>(File.ReadAllText(file));
                Assert.That(python.format, Does.EndWith("-motion"), "a motion clip file");
                Assert.That(python.options?.tableOptions, Is.Not.Null.And.Not.Empty, $"{Path.GetFileName(file)} records its choices");
                var result = RigMotionBake.Bake(Character(), npz, JsonUtility.ToJson(table), RigRootMotion.InPlace,
                                                options: python.options.tableOptions);
                string choices = string.Join(", ", python.options.tableOptions);
                Assert.That(result.record.tableOptions, Is.EqualTo(python.options.tableOptions), $"{choices}: recorded as the Python's");
                foreach (var name in python.options.tableOptions)
                    compared.Add(name);
                // The scales, and the travel taken out as root curves (scaled by the travel scale), as the Python's.
                Assert.That(result.record.scale, Is.EqualTo(python.scale).Within(1e-12 * python.scale), $"{choices}: scale");
                Assert.That(result.record.travelScale, Is.EqualTo(python.travelScale).Within(1e-12 * python.travelScale),
                            $"{choices}: travel scale");
                RigMotionBake.RootCurves(result, out var x, out var z, out var turn);
                double worstRoot = 0;
                for (int f = 0; f < python.frames; f++)
                    worstRoot = Math.Max(worstRoot, Math.Max(Math.Abs(x[f] - python.root.x[f]),
                                                             Math.Max(Math.Abs(z[f] - python.root.z[f]), Math.Abs(turn[f] - python.root.turn[f]))));
                TestContext.Out.WriteLine($"{choices}: scale {result.record.scale:F6}, travel scale {result.record.travelScale:F6}; " +
                                          $"root curves within {worstRoot:G3} of the Python's");
                Assert.That(worstRoot, Is.LessThan(1e-9), $"{choices}: root curves");
                Agree(python, result, choices);
            }
            // Every option of every group was compared, so a choice cannot drift unseen.
            foreach (var option in table.options ?? Array.Empty<RigMotionOption>())
                if (!string.IsNullOrEmpty(option.group))
                    Assert.That(compared, Does.Contain(option.name), $"no Python bake with {option.name} in {folder}");
        }

        static void Agree(PythonClip python, RigMotionBake.Result result, string choices)
        {
            Assert.That(result.channels.Count, Is.EqualTo(python.frames));
            double worstRotate = 0, worstTranslate = 0;
            string worst = "";
            int compared = 0;
            foreach (var control in python.controls)
            {
                int k = -1;
                for (int i = 0; i < result.map.Controls.Count; i++)
                    if (result.map.Controls[i].control.name == control.name)
                        k = i;
                Assert.That(k, Is.GreaterThanOrEqualTo(0), $"{choices}: Unity solves {control.name} too");
                for (int a = 0; a < control.attrs.Length; a++)
                {
                    int slot = Array.IndexOf(RigControl.SlotAttrs, control.attrs[a]);
                    for (int f = 0; f < python.frames; f++)
                    {
                        double d = Math.Abs(result.channels[f][RigControl.Slots * k + slot] - control.values[f * control.attrs.Length + a]);
                        compared++;
                        if (slot >= 3 && d > worstRotate)
                            (worstRotate, worst) = (d, $"{control.name}.{control.attrs[a]} frame {f}");
                        if (slot < 3)
                            worstTranslate = Math.Max(worstTranslate, d);
                    }
                }
            }
            TestContext.Out.WriteLine($"{choices}: {compared} channel values over {python.frames} frames: rotations within " +
                                      $"{worstRotate:G3} degrees ({worst}), translations within {worstTranslate:G3} cm of the Python bake's");
            Assert.That(python.controls.Length, Is.EqualTo(result.map.Controls.Count), $"{choices}: the same controls");
            Assert.That(result.map.Holds.Count, Is.EqualTo(python.holds.Length), $"{choices}: the same holds");
            foreach (var hold in python.holds)
            {
                RigMotionMap.Held held = null;
                foreach (var h in result.map.Holds)
                    if (h.control.name == hold.control && h.field.name == hold.attr)
                        held = h;
                Assert.That(held, Is.Not.Null, $"{choices}: Unity holds {hold.control}.{hold.attr} too");
                Assert.That(held.value, Is.EqualTo(hold.value), $"{choices}: {hold.control}.{hold.attr} held at the Python's value");
            }
            Assert.That(worstRotate, Is.LessThan(1e-6), $"{choices}: rotations agree");
            Assert.That(worstTranslate, Is.LessThan(1e-6), $"{choices}: translations agree");
        }

        // ---- the table's options, as the reference Python bake makes them (the same sentences)

        static (RigMotionGroup group, RigMotionOption[] options) FirstGroup(RigMotionTable table)
        {
            foreach (var group in table.groups ?? Array.Empty<RigMotionGroup>())
            {
                var options = Array.FindAll(table.options, o => o.group == group.name);
                if (options.Length >= 2)
                    return (group, options);
            }
            Assert.Ignore("the motion table has no group of two options or more");
            return (null, null);
        }

        [Test]
        public void TheTablesOptionsAreCheckedAndChosenAsThePythonDoes()
        {
            var table = Table();
            var (group, options) = FirstGroup(table);
            var fallback = Array.Find(options, o => o.@default) ?? options[0];
            var other = Array.Find(options, o => o != fallback);
            var refused = Assert.Throws<ArgumentException>(() => table.CheckOptions(new[] { "noSuchOption" }));
            Assert.That(refused.Message, Is.EqualTo("the motion table has no option noSuchOption (" +
                                                    string.Join(", ", Array.ConvertAll(table.options, o => o.name)) + ")"));
            refused = Assert.Throws<ArgumentException>(() => table.WithOptions(new[] { other.name, fallback.name }));
            Assert.That(refused.Message, Is.EqualTo($"{other.name} and {fallback.name} are both " +
                                                    $"{(string.IsNullOrEmpty(group.label) ? group.name : group.label)} choices, and a bake takes one; pick one"));
            // Names are taken once each, in the table's order; empty names are none.
            Assert.That(table.CheckOptions(new[] { other.name, "", other.name }), Is.EqualTo(new[] { other.name }));
            Assert.That(table.Chosen(null), Does.Contain(fallback.name), "no names: the group's default");
            Assert.That(table.Chosen(new[] { other.name }), Does.Contain(other.name).And.Not.Contain(fallback.name));
            Assert.That(table.WithOptions(null).applied, Is.EqualTo(table.Chosen(null)));
            Assert.That(table.WithOptions(new[] { other.name }).applied, Is.EqualTo(table.Chosen(new[] { other.name })));
        }

        [Test]
        public void AnOptionSetsBoneKeysLeavesControlsOutAndHolds()
        {
            var table = Table();
            foreach (var option in table.options ?? Array.Empty<RigMotionOption>())
            {
                var applied = table.WithOptions(new[] { option.name });
                foreach (var keys in option.bones ?? Array.Empty<RigMotionBoneKeys>())
                    if (!string.IsNullOrEmpty(keys.match))
                        Assert.That(Array.Find(applied.bones, b => b.target == keys.target).match, Is.EqualTo(keys.match),
                                    $"{option.name}: {keys.target} matched by {keys.match}");
                foreach (var control in option.unsolved ?? Array.Empty<string>())
                {
                    Assert.That(Array.FindIndex(table.controls, c => c.control == control), Is.GreaterThanOrEqualTo(0));
                    Assert.That(Array.FindIndex(applied.controls, c => c.control == control), Is.LessThan(0),
                                $"{option.name}: {control} left out of the solve");
                }
                foreach (var hold in option.holds ?? Array.Empty<RigMotionHold>())
                {
                    var found = Array.FindAll(applied.holds, h => h.control == hold.control && h.attr == hold.attr);
                    Assert.That(found.Length, Is.EqualTo(1), $"{option.name}: one hold of {hold.control}.{hold.attr}");
                    Assert.That(found[0].value, Is.EqualTo(hold.value));
                }
            }
            // The table itself is left as it was.
            Assert.That(JsonUtility.ToJson(Table()), Is.EqualTo(JsonUtility.ToJson(table)));
            // An option naming a bone or a control the table has not is refused, saying which.
            var bad = JsonUtility.FromJson<RigMotionTable>(JsonUtility.ToJson(table));
            bad.options = new[]
            {
                new RigMotionOption { name = "noBone", bones = new[] { new RigMotionBoneKeys { target = "no_such_bone", match = "turn" } } },
                new RigMotionOption { name = "noControl", unsolved = new[] { "Zed", "Abc" } },
            };
            Assert.That(Assert.Throws<ArgumentException>(() => bad.WithOptions(new[] { "noBone" })).Message,
                        Is.EqualTo("option noBone: the table has no bone no_such_bone"));
            Assert.That(Assert.Throws<ArgumentException>(() => bad.WithOptions(new[] { "noControl" })).Message,
                        Is.EqualTo("option noControl: the table solves no Abc, Zed"));
        }

        [Test]
        public void AnUnknownMatchIsRefusedAndAnOldRecordReadsAsBefore()
        {
            var bone = new RigMotionBone { target = "a_bone", match = "sideways" };
            Assert.That(Assert.Throws<ArgumentException>(() => RigMotionTable.Match(bone)).Message,
                        Is.EqualTo("a_bone: no match sideways (source, turn)"));
            Assert.That(RigMotionTable.Match(new RigMotionBone { target = "a_bone" }), Is.EqualTo("source"));

            var table = Table();
            var (group, options) = FirstGroup(table);
            var fallback = Array.Find(options, o => o.@default) ?? options[0];
            var other = Array.Find(options, o => o != fallback);
            // A record with no table options at all was baked before the group had a default: its "before".
            var old = RigMotionRecord.FromJson("{\"table\":\"t.json\",\"rootMotion\":\"inplace\",\"pinFeet\":true,\"levelGaze\":0,\"sweeps\":3}");
            Assert.That(old.tableOptions, Is.Null);
            string before = string.IsNullOrEmpty(group.before) ? fallback.name : group.before;
            Assert.That(table.Recorded(old.tableOptions)[group.name], Is.EqualTo(before));
            // A record names every choice it was baked with, so one naming none of the group's options was baked before the
            // group was: its "before" (its default where it has none); one naming an option took that.
            Assert.That(table.Recorded(new string[0])[group.name], Is.EqualTo(before));
            Assert.That(table.Recorded(new[] { other.name })[group.name], Is.EqualTo(other.name));
            // A clip that names a clavicle choice and no legs choice was baked with the legs as before.
            var legs = Array.Find(table.groups, g => g.name == "legs");
            if (legs != null)
                Assert.That(table.Recorded(new[] { other.name })["legs"], Is.EqualTo(legs.before));
            var round = RigMotionRecord.FromJson(JsonUtility.ToJson(new RigMotionRecord { tableOptions = new[] { other.name } }));
            Assert.That(round.tableOptions, Is.EqualTo(new[] { other.name }));
            Assert.That(RigMotionRecord.FromJson(""), Is.Null);
        }

        [Test]
        public void AnOptionSetsTheTablesLegKeysAndWhatThisBakeDoesNotDoIsRefusedInWords()
        {
            var table = Table();
            // No names: every group's default applied in full (its controls left out, its holds and keys set).
            var defaults = table.WithOptions(null);
            Assert.That(JsonUtility.ToJson(defaults), Is.EqualTo(JsonUtility.ToJson(table.WithOptions(table.Chosen(null)))));
            foreach (var option in table.options ?? Array.Empty<RigMotionOption>())
            {
                if (option.set == null || string.IsNullOrEmpty(option.set.travel))
                    continue;
                var applied = table.WithOptions(new[] { option.name });
                Assert.That((applied.travel, applied.knee, applied.feet, applied.footPin),
                            Is.EqualTo((option.set.travel, option.set.knee, option.set.feet, option.set.footPin)), option.name);
            }
            // A key an option may not set, read from the file (JsonUtility alone would drop it), is refused when applied.
            string json = File.ReadAllText(RigTestData.Table("kimodo_soma77.json"));
            int at = json.IndexOf("\"set\"", StringComparison.Ordinal);
            Assume.That(at, Is.GreaterThan(0), "the table's options set keys");
            string bad = json.Substring(0, at) + "\"set\": {\"stride\": \"long\"},\n   \"was\"" + json.Substring(at + 5);
            var read = RigMotionTable.FromJson(bad);
            var named = Array.Find(read.options, o => o.unknownSet != null && o.unknownSet.Length > 0);
            Assert.That(named, Is.Not.Null);
            Assert.That(Assert.Throws<ArgumentException>(() => read.WithOptions(new[] { named.name })).Message,
                        Is.EqualTo($"option {named.name}: stride is not a key an option sets (travel, knee, feet, footPin)"));
            // A value the map does not do is refused, saying which values it does.
            var odd = JsonUtility.FromJson<RigMotionTable>(JsonUtility.ToJson(defaults));
            odd.knee = "elbow";
            var character = Character();
            var player = character.GetComponent<RigExecPlayer>();
            var refused = Assert.Throws<ArgumentException>(() =>
                new RigMotionMap(player.Rig, character.transform.Find(RigControls.RootName), odd));
            Assert.That(refused.Message, Is.EqualTo("the motion table's knee is 'elbow' (points, thigh)"));
        }

        [Test]
        public void ASavedBakeRecordsItsChoices()
        {
            string folder = Path.Combine(DataFolder, "agreement");
            string npz = Path.Combine(folder, "walk.npz");
            RigTestData.Need(Path.Combine("agreement", "walk.npz"), "a Kimodo walk (agreement/walk.npz)");
            var table = Table();
            var (_, options) = FirstGroup(table);
            var other = Array.Find(options, o => !o.@default) ?? options[0];
            const string clipPath = "Assets/RigTestRecord.anim";
            try
            {
                var clip = RigMotionBake.BakeToAsset(Character(), npz, JsonUtility.ToJson(table), RigRootMotion.InPlace, 1, clipPath,
                                                     out var result, options: new[] { other.name }, tableName: "table.json");
                var record = RigMotionBake.ReadRecord(clip);
                Assert.That(record, Is.Not.Null);
                Assert.That(record.tableOptions, Is.EqualTo(table.Chosen(new[] { other.name })));
                Assert.That(record.table, Is.EqualTo("table.json"));
                Assert.That(record.rootMotion, Is.EqualTo("inplace"));
                Assert.That(record.sweeps, Is.EqualTo(1));
            }
            finally
            {
                AssetDatabase.DeleteAsset(clipPath);
            }
        }
    }
}
