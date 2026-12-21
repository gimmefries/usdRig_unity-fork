// The GPU normals path against the CPU one: where compute shaders run, every pose of the battery
// drawn both ways, positions equal and normals within a stated angle; where they do not (batch mode
// with no graphics device), the player stays on the CPU path and draws exactly what it always did.

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using Is = NUnit.Framework.Is;

namespace RigExec.Tests
{
    public class RigGpuNormalsTests
    {
        // Both paths sum the same faces in the same order but do not round alike (the GPU's square root and
        // reciprocal), which matters only where a point's faces nearly cancel. Measured on Direct3D 12: median
        // 1.5e-8 rad, 99.9% within 2e-7, 11 of 316,624 over 1e-5, the worst 0.0029 rad (0.16 degrees).
        const double ToleranceRadians = 5e-3, ToleranceAlmostAll = 1e-6;

        static Battery loaded;
        static Battery battery => loaded ??= Load();
        readonly List<GameObject> made = new List<GameObject>();

        static Battery Load()
        {
            return JsonUtility.FromJson<Battery>(File.ReadAllText(RigTestData.Need("battery.json")));
        }

        [TearDown]
        public void Clean()
        {
            foreach (var go in made)
                if (go != null)
                    UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
        }

        RigExecPlayer Player(bool gpu)
        {
            var go = new GameObject(gpu ? "gpu normals" : "cpu normals");
            made.Add(go);
            var player = go.AddComponent<RigExecPlayer>();
            player.rigexecPath = battery.rigexec;
            player.sidecarPath = battery.sidecar;
            player.normalsOnGpu = gpu;
            player.Open();
            return player;
        }

        static void SetPose(RigExecPlayer player, BatteryPose pose)
        {
            player.ResetChannels();
            for (int i = 0; i < pose.inputs.Length; i++)
                player.SetChannel(player.FindChannel(pose.inputs[i]), pose.values[i]);
            player.Evaluate();
        }

        // The angle between two directions in double, from their cross and dot products (exact near zero, where an
        // arccosine of a float dot product cannot tell anything under about 5e-4 rad).
        static double Angle(Vector3 a, Vector3 b)
        {
            double ax = a.x, ay = a.y, az = a.z, bx = b.x, by = b.y, bz = b.z;
            double cx = ay * bz - az * by, cy = az * bx - ax * bz, cz = ax * by - ay * bx;
            return Math.Atan2(Math.Sqrt(cx * cx + cy * cy + cz * cz), ax * bx + ay * by + az * bz);
        }

        [Test]
        public void GpuNormalsMatchTheCpusOrTheCpuPathStays()
        {
            var cpu = Player(false);
            var gpu = Player(true);
            if (!RigGpuNormals.Supported)
            {
                Assert.That(gpu.Meshes[0].OnGpu, Is.False, "no compute shaders: the CPU path stays");
                foreach (var pose in battery.poses)
                {
                    SetPose(cpu, pose);
                    SetPose(gpu, pose);
                    var a = cpu.Meshes[0].Vertices;
                    var b = gpu.Meshes[0].Vertices;
                    for (int v = 0; v < a.Length; v++)
                        if (!a[v].Equals(b[v]))
                            Assert.Fail($"{pose.name}: vertex {v} differs on the fallback");
                }
                TestContext.Out.WriteLine($"compute shaders not supported here ({SystemInfo.graphicsDeviceType}): " +
                                          "the CPU path stayed and drew the same vertices");
                return;
            }
            Assert.That(gpu.Meshes[0].OnGpu, "compute shaders are supported, so normals are made on the GPU");
            var mesh = gpu.Meshes[0].Mesh;
            int stride = mesh.GetVertexBufferStride(0);
            Assert.That(stride, Is.EqualTo(24));
            var data = new float[mesh.vertexCount * 6];
            double worstAngle = 0, worstPosition = 0;
            int over = 0, worstVertex = -1, compared = 0;
            var angles = new List<double>();
            foreach (var pose in battery.poses)
            {
                SetPose(cpu, pose);
                SetPose(gpu, pose);
                using (var buffer = mesh.GetVertexBuffer(0))
                    buffer.GetData(data);
                var expected = cpu.Meshes[0].Vertices;
                compared += expected.Length;
                for (int v = 0; v < expected.Length; v++)
                {
                    var p = new Vector3(data[6 * v], data[6 * v + 1], data[6 * v + 2]);
                    var n = new Vector3(data[6 * v + 3], data[6 * v + 4], data[6 * v + 5]);
                    worstPosition = Math.Max(worstPosition, (p - expected[v].position).magnitude);
                    if (expected[v].normal.sqrMagnitude > 0 && n.sqrMagnitude > 0)
                    {
                        double angle = Angle(n, expected[v].normal);
                        angles.Add(angle);
                        worstAngle = Math.Max(worstAngle, angle);
                        if (angle > 1e-5)
                            over++;
                        if (angle == worstAngle)
                            worstVertex = v;
                    }
                }
                var bounds = cpu.Meshes[0].Mesh.bounds;
                Assert.That((mesh.bounds.min - bounds.min).magnitude + (mesh.bounds.max - bounds.max).magnitude,
                            Is.LessThan(1e-6f), $"{pose.name}: bounds");
            }
            angles.Sort();
            double At(double q) => angles.Count == 0 ? 0 : angles[(int)Math.Min(angles.Count - 1, q * angles.Count)];
            TestContext.Out.WriteLine($"normal angles to the CPU's: median {At(0.5):G3}, 99% {At(0.99):G3}, " +
                                      $"99.9% {At(0.999):G3} rad");
            TestContext.Out.WriteLine($"{SystemInfo.graphicsDeviceType}: positions within {worstPosition:G3} m, normals " +
                                      $"within {worstAngle:G3} rad ({worstAngle * 180 / Math.PI:G3} degrees) of the CPU's; " +
                                      $"{over} of {compared} vertex normals more than 1e-5 rad off, the worst at vertex {worstVertex}");
            Assert.That(worstPosition, Is.LessThan(1e-6), "positions");
            Assert.That(worstAngle, Is.LessThan(ToleranceRadians), "normals, every one");
            Assert.That(At(0.999), Is.LessThan(ToleranceAlmostAll), "normals, 99.9% of them");
        }
    }
}
