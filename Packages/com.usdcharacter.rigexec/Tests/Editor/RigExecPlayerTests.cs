// The player against the rig evaluator: a fitted character's bake, posed through the battery made
// with the evaluator's points for each pose (RigData/battery.json in the test project, or the folder
// RIGEXEC_TEST_DATA names; RigTestData). Points must come through C#
// exactly as the evaluator gave them, and the render vertices exactly as the stated conversion
// (x negated, centimetres to metres by one float multiply) makes them.

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace RigExec.Tests
{
    [Serializable]
    public class BatteryPose
    {
        public string name;
        public string[] inputs;
        public double[] values;
        public string points;     // float32 xyz per body point, rig space, from the evaluator
    }

    [Serializable]
    public class Battery
    {
        public string rigexec;
        public string sidecar;
        public string pointsPath;
        public BatteryPose[] poses;
    }

    public class RigExecPlayerTests
    {
        static string DataFolder
        {
            get
            {
                var named = Environment.GetEnvironmentVariable("RIGEXEC_TEST_DATA");
                return string.IsNullOrEmpty(named) ? Path.Combine(Directory.GetCurrentDirectory(), "RigData") : named;
            }
        }

        static Battery battery;
        static readonly Dictionary<string, float[]> reference = new Dictionary<string, float[]>();
        readonly List<GameObject> made = new List<GameObject>();

        [OneTimeSetUp]
        public void Load()
        {
            var file = RigTestData.Need("battery.json");
            battery = JsonUtility.FromJson<Battery>(File.ReadAllText(file));
            foreach (var pose in battery.poses)
            {
                var bytes = File.ReadAllBytes(Path.Combine(DataFolder, pose.points));
                var points = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, points, 0, bytes.Length);
                reference[pose.name] = points;
            }
        }

        [TearDown]
        public void Clean()
        {
            foreach (var go in made)
                UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
        }

        RigExecPlayer Player(bool threaded)
        {
            var go = new GameObject("player " + (threaded ? "threaded" : "serial"));
            made.Add(go);
            var player = go.AddComponent<RigExecPlayer>();
            player.rigexecPath = battery.rigexec;
            player.sidecarPath = battery.sidecar;
            player.threaded = threaded;
            player.Open();
            return player;
        }

        static void Pose(RigExecPlayer player, BatteryPose pose)
        {
            player.ResetChannels();
            for (int i = 0; i < pose.inputs.Length; i++)
            {
                int channel = player.FindChannel(pose.inputs[i]);
                Assert.That(channel, Is.GreaterThanOrEqualTo(0), $"{pose.name}: no channel {pose.inputs[i]}");
                player.SetChannel(channel, pose.values[i]);
            }
            player.Evaluate();
        }

        static unsafe float[] RigPoints(RigExecPlayer player)
        {
            int index = player.Rig.PointsIndex(battery.pointsPath);
            var points = new float[player.Rig.PointsSize(index) * 3];
            float* data = player.Rig.PointsData(index);
            for (int i = 0; i < points.Length; i++)
                points[i] = data[i];
            return points;
        }

        /// <summary>Faces whose front, as Unity winds them (clockwise seen from the front, so the front
        /// normal is cross(b - a, c - a)), lies on the side their corners' normals point to.</summary>
        static (int faces, int agreeing) FacesAgreeingWithNormals(RigMeshDeformer deformer)
        {
            var vertices = deformer.Vertices;
            int faces = 0, agreeing = 0;
            for (int s = 0; s < deformer.Mesh.subMeshCount; s++)
            {
                var indices = deformer.Mesh.GetIndices(s);
                int step = deformer.Mesh.GetTopology(s) == MeshTopology.Quads ? 4 : 3;
                for (int i = 0; i < indices.Length; i += step)
                {
                    var a = vertices[indices[i]].position;
                    var front = step == 4
                        ? Vector3.Cross(vertices[indices[i + 2]].position - a,
                                        vertices[indices[i + 3]].position - vertices[indices[i + 1]].position)
                        : Vector3.Cross(vertices[indices[i + 1]].position - a, vertices[indices[i + 2]].position - a);
                    var normal = Vector3.zero;
                    for (int k = 0; k < step; k++)
                        normal += vertices[indices[i + k]].normal;
                    faces++;
                    if (Vector3.Dot(front, normal) > 0f)
                        agreeing++;
                }
            }
            return (faces, agreeing);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TheBatteryMatchesTheWorkerAfterTheConversion(bool threaded)
        {
            var player = Player(threaded);
            Assert.That(player.Meshes.Count, Is.EqualTo(1));
            var mesh = player.Meshes[0];
            var map = player.Sidecar.meshes[0].vertexPointIndices;
            var failures = new List<string>();
            foreach (var pose in battery.poses)
            {
                Pose(player, pose);
                var expected = reference[pose.name];
                var got = RigPoints(player);
                Assert.That(got.Length, Is.EqualTo(expected.Length), pose.name);
                int differing = 0;
                for (int i = 0; i < got.Length; i++)
                    if (BitConverter.SingleToInt32Bits(got[i]) != BitConverter.SingleToInt32Bits(expected[i]))
                        differing++;
                int converted = 0;
                var vertices = mesh.Vertices;
                for (int v = 0; v < vertices.Length; v++)
                {
                    int p = map[v];
                    var stated = new Vector3(-expected[3 * p] * 0.01f, expected[3 * p + 1] * 0.01f, expected[3 * p + 2] * 0.01f);
                    var at = vertices[v].position;
                    if (!(at.x == stated.x && at.y == stated.y && at.z == stated.z))
                        converted++;
                    if (Mathf.Abs(vertices[v].normal.magnitude - 1f) > 1e-4f)
                        failures.Add($"{pose.name}: vertex {v} normal length {vertices[v].normal.magnitude}");
                }
                var (faces, agreeing) = FacesAgreeingWithNormals(mesh);
                if (differing > 0)
                    failures.Add($"{pose.name}: {differing} rig point coordinates differ from the evaluator's");
                if (converted > 0)
                    failures.Add($"{pose.name}: {converted} render vertices are not the converted worker point");
                if (agreeing < 0.99 * faces)
                    failures.Add($"{pose.name}: only {agreeing} of {faces} faces front the side their normals point to");
                TestContext.Out.WriteLine($"{pose.name}: points exact, {vertices.Length} vertices exact, " +
                                          $"{100.0 * agreeing / faces:F2}% of faces front along their normals");
                if (failures.Count > 20)
                    break;
            }
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        [Test]
        public void ThreadedEqualsSerial()
        {
            var serial = Player(false);
            var threaded = Player(true);
            Assert.That(threaded.Rig.Threaded && !serial.Rig.Threaded);
            for (int round = 0; round < 3; round++)
                foreach (var pose in battery.poses)
                {
                    Pose(serial, pose);
                    Pose(threaded, pose);
                    Assert.That(RigPoints(threaded), Is.EqualTo(RigPoints(serial)), $"{pose.name}, round {round}");
                    var a = serial.Meshes[0].Vertices;
                    var b = threaded.Meshes[0].Vertices;
                    for (int v = 0; v < a.Length; v++)
                        if (!a[v].Equals(b[v]))
                            Assert.Fail($"{pose.name}, round {round}: vertex {v} differs");
                }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NothingAllocatesPerFrameAfterWarmUp(bool threaded)
        {
            var player = Player(threaded);
            var steps = new List<(int channel, double value)[]>();
            foreach (var pose in battery.poses)
            {
                var step = new (int, double)[player.ChannelCount];
                int n = 0;
                for (int c = 0; c < player.ChannelCount; c++)
                    step[n++] = (c, player.ChannelDefault(c));
                for (int i = 0; i < pose.inputs.Length; i++)
                    step[player.FindChannel(pose.inputs[i])] = (player.FindChannel(pose.inputs[i]), pose.values[i]);
                steps.Add(step);
            }
            void Frame(int k)
            {
                var step = steps[k % steps.Count];
                for (int i = 0; i < step.Length; i++)
                    player.SetChannel(step[i].channel, step[i].value);
                player.Evaluate();
            }
            for (int k = 0; k < 3 * steps.Count; k++)
                Frame(k);
            int executes = player.Executes;
            for (int k = 0; k < steps.Count; k++)
            {
                int frame = k + 1;
                Assert.That(() => Frame(frame), Is.Not.AllocatingGCMemory(), battery.poses[frame % steps.Count].name);
            }
            Assert.That(player.Executes, Is.EqualTo(executes + steps.Count));
            Assert.That(() => { player.Evaluate(); }, Is.Not.AllocatingGCMemory());
            Assert.That(player.Evaluate(), Is.False, "nothing changed, so nothing executes");
        }

        [Test]
        public void OnlyChangedChannelsExecuteAndOnlyMovedMeshesUpload()
        {
            var player = Player(false);
            int jaw = -1;
            foreach (var pose in battery.poses)
                if (pose.name == "jaw open")
                    jaw = player.FindChannel(pose.inputs[0]);
            Assert.That(jaw, Is.GreaterThanOrEqualTo(0));
            int executes = player.Executes, uploads = player.Uploads;
            Assert.That(player.Evaluate(), Is.False);
            double rest = player.GetChannel(jaw);
            player.SetChannel(jaw, rest + 10);
            player.SetChannel(jaw, rest);
            Assert.That(player.Evaluate(), Is.False, "a value set back before the frame is no change");
            player.SetChannel(jaw, rest + 10);
            Assert.That(player.Evaluate(), Is.True);
            Assert.That((player.Executes, player.Uploads), Is.EqualTo((executes + 1, uploads + 1)));
            Assert.That(player.Rig.PointsChanged(player.Rig.PointsIndex(battery.pointsPath)), Is.True);
        }

        [Test]
        public void TheMeshKeepsTheTargetsQuadsUvsAndSlots()
        {
            var player = Player(false);
            var entry = player.Sidecar.meshes[0];
            var mesh = player.Meshes[0].Mesh;
            Assert.That(mesh.vertexCount, Is.EqualTo(entry.vertexCount));
            Assert.That(mesh.subMeshCount, Is.EqualTo(entry.submeshes.Length));
            int quads = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var topology = entry.submeshes[s].topology == "quads" ? MeshTopology.Quads : MeshTopology.Triangles;
                Assert.That(mesh.GetTopology(s), Is.EqualTo(topology));
                var indices = mesh.GetIndices(s);
                var stored = entry.submeshes[s].indices;
                Assert.That(indices.Length, Is.EqualTo(stored.Length));
                int step = topology == MeshTopology.Quads ? 4 : 3;
                for (int i = 0; i < indices.Length; i += step)
                {
                    // Unity's winding is the file's reversed, starting from the same corner.
                    Assert.That(indices[i], Is.EqualTo(stored[i]));
                    for (int k = 1; k < step; k++)
                        Assert.That(indices[i + k], Is.EqualTo(stored[i + step - k]));
                }
                if (topology == MeshTopology.Quads)
                    quads += indices.Length / 4;
            }
            Assert.That(quads, Is.GreaterThan(0));
            var uvs = new List<Vector2>();
            mesh.GetUVs(0, uvs);
            Assert.That(uvs, Is.EqualTo(entry.uvs));
            var renderer = player.GetComponentInChildren<MeshRenderer>();
            Assert.That(renderer.sharedMaterials.Length, Is.EqualTo(mesh.subMeshCount));
            TestContext.Out.WriteLine($"{mesh.vertexCount} vertices, {quads} quads, {entry.materials.Length} slots");
        }
    }
}
