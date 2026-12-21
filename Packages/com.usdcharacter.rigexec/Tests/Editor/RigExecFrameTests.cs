// Executes off the main thread (RigExecFrame) against the synchronous player: the same points and
// vertices, bit for bit, whether each rig runs serially on its worker or spreads over the pool; a
// player disabled or destroyed while its execute is out is dropped cleanly; Edit mode stays
// synchronous; nothing allocates per frame; and in Play mode the player loop collects the
// executes before rendering, evaluating a player every Nth frame when asked. The automatic layout
// (spread for one or two executing players, serial per worker from three), and late collection, where
// nothing an execute writes is seen before it is collected. Also the blend a player draws between
// two evaluations.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace RigExec.Tests
{
    public class RigExecFrameTests
    {
        static Battery loaded;
        readonly List<GameObject> made = new List<GameObject>();

        // Loaded on first use: entering Play mode reloads the domain, which clears statics.
        static Battery battery => loaded ??= Load();

        static Battery Load()
        {
            var file = RigTestData.Need("battery.json");
            return JsonUtility.FromJson<Battery>(File.ReadAllText(file));
        }

        [TearDown]
        public void Clean()
        {
            RigExecFrame.Complete();
            foreach (var go in made)
                if (go != null)
                    UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
        }

        RigExecPlayer Player(bool threaded, bool offMain)
        {
            var go = new GameObject($"player {(threaded ? "threaded" : "serial")} {(offMain ? "off main" : "main")}");
            made.Add(go);
            var player = go.AddComponent<RigExecPlayer>();
            player.rigexecPath = battery.rigexec;
            player.sidecarPath = battery.sidecar;
            player.threaded = threaded;
            player.automaticThreading = false;
            player.executeOffMainThread = offMain;
            player.Open();
            return player;
        }

        RigExecPlayer AutomaticPlayer()
        {
            var player = Player(true, true);
            player.automaticThreading = true;
            return player;
        }

        // Frames with nothing started, so the layout's count of last frame's executes is 0.
        static void QuietFrames()
        {
            RigExecFrame.Complete();
            RigExecFrame.Complete();
        }

        static void SetPose(RigExecPlayer player, BatteryPose pose)
        {
            player.ResetChannels();
            for (int i = 0; i < pose.inputs.Length; i++)
                player.SetChannel(player.FindChannel(pose.inputs[i]), pose.values[i]);
        }

        static unsafe void AssertSame(RigExecPlayer expected, RigExecPlayer got, string what)
        {
            int index = expected.Rig.PointsIndex(battery.pointsPath);
            int size = expected.Rig.PointsSize(index) * 3;
            float* a = expected.Rig.PointsData(index), b = got.Rig.PointsData(got.Rig.PointsIndex(battery.pointsPath));
            for (int i = 0; i < size; i++)
                if (BitConverter.SingleToInt32Bits(a[i]) != BitConverter.SingleToInt32Bits(b[i]))
                    Assert.Fail($"{what}: point coordinate {i} differs");
            var va = expected.Meshes[0].Vertices;
            var vb = got.Meshes[0].Vertices;
            for (int v = 0; v < va.Length; v++)
                if (!va[v].Equals(vb[v]))
                    Assert.Fail($"{what}: vertex {v} differs");
            var ma = new List<Vector3>();
            var mb = new List<Vector3>();
            expected.Meshes[0].Mesh.GetVertices(ma);
            got.Meshes[0].Mesh.GetVertices(mb);
            Assert.That(mb, Is.EqualTo(ma), $"{what}: the uploaded meshes differ");
            Assert.That(got.ControlFrames, Is.EqualTo(expected.ControlFrames), $"{what}: control frames differ");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void OffTheMainThreadGivesTheSynchronousPoints(bool threaded)
        {
            var reference = Player(threaded, false);
            var players = new[] { Player(threaded, true), Player(threaded, true), Player(threaded, true) };
            for (int round = 0; round < 2; round++)
                foreach (var pose in battery.poses)
                {
                    SetPose(reference, pose);
                    reference.Evaluate();
                    foreach (var player in players)
                    {
                        SetPose(player, pose);
                        player.BeginEvaluate();
                    }
                    Assert.That(RigExecFrame.Pending, Is.LessThanOrEqualTo(players.Length));
                    RigExecFrame.Complete();
                    Assert.That(RigExecFrame.Pending, Is.EqualTo(0));
                    foreach (var player in players)
                    {
                        Assert.That(player.Executing, Is.False);
                        AssertSame(reference, player, $"{pose.name}, round {round}");
                    }
                }
            TestContext.Out.WriteLine($"last frame: results ready {RigExecFrame.ReadyMs:F2} ms after the first start, " +
                                      $"main thread waited {RigExecFrame.WaitMs:F2} ms, collected in {RigExecFrame.CollectMs:F2} ms");
        }

        [Test]
        public void APlayerDisabledOrDestroyedMidFrameIsDroppedCleanly()
        {
            var reference = Player(true, false);
            var kept = Player(true, true);
            var disabled = Player(true, true);
            var destroyed = Player(true, true);
            var pose = battery.poses[battery.poses.Length - 1];
            foreach (var player in new[] { reference, kept, disabled, destroyed })
                SetPose(player, pose);
            reference.Evaluate();
            Assert.That(kept.BeginEvaluate() && disabled.BeginEvaluate() && destroyed.BeginEvaluate());
            disabled.gameObject.SetActive(false);
            UnityEngine.Object.DestroyImmediate(destroyed.gameObject);
            Assert.That(disabled.IsOpen, Is.False);
            Assert.That(RigExecFrame.Pending, Is.LessThanOrEqualTo(1));
            Assert.DoesNotThrow(RigExecFrame.Complete);
            AssertSame(reference, kept, "the player left running");

            disabled.gameObject.SetActive(true);
            Assert.That(disabled.IsOpen);
            SetPose(disabled, pose);
            Assert.That(disabled.BeginEvaluate());
            RigExecFrame.Complete();
            AssertSame(reference, disabled, "the player enabled again");
        }

        [Test]
        public void EvaluatingAtOnceCollectsAnExecuteStillOut()
        {
            var reference = Player(true, false);
            var player = Player(true, true);
            var poses = battery.poses;
            SetPose(player, poses[1]);
            Assert.That(player.BeginEvaluate());
            SetPose(player, poses[2]);
            player.Evaluate();
            Assert.That(RigExecFrame.Pending, Is.EqualTo(0));
            SetPose(reference, poses[2]);
            reference.Evaluate();
            AssertSame(reference, player, "after an execute collected by Evaluate");
        }

        [Test]
        public void TheLayoutSpreadsForOneOrTwoAndIsSerialFromThree()
        {
            var players = new[] { AutomaticPlayer(), AutomaticPlayer(), AutomaticPlayer() };
            var jaw = players[0].FindChannel(battery.poses[5].inputs[0]);
            int step = 0;
            bool[] Frame(int count)
            {
                var spread = new bool[count];
                step++;
                for (int i = 0; i < count; i++)
                {
                    players[i].SetChannel(jaw, step);
                    Assert.That(players[i].BeginEvaluate());
                    spread[i] = players[i].Rig.Threaded;
                }
                RigExecFrame.Complete();
                return spread;
            }
            QuietFrames();
            Assert.That(Frame(1), Is.EqualTo(new[] { true }), "one alone: spread");
            Assert.That(Frame(2), Is.EqualTo(new[] { true, true }), "two: spread");
            Assert.That(Frame(3), Is.EqualTo(new[] { true, true, false }), "the third of a frame runs serially");
            Assert.That(Frame(3), Is.EqualTo(new[] { false, false, false }), "after a frame of three, all serially");
            Assert.That(Frame(1), Is.EqualTo(new[] { false }), "the frame after three still counts three");
            Assert.That(Frame(1), Is.EqualTo(new[] { true }), "then one alone again: spread");

            players[0].automaticThreading = false;
            players[0].threaded = false;
            Assert.That(Frame(1), Is.EqualTo(new[] { false }), "'Threaded' off overrides when automatic is off");
            players[0].automaticThreading = true;
            void Quiet(int count)
            {
                step++;
                for (int i = 0; i < count; i++)
                {
                    players[i].SetChannel(jaw, step);
                    players[i].BeginEvaluate();
                }
                RigExecFrame.Complete();
            }
            Quiet(1);
            Assert.That(() => { Quiet(3); Quiet(1); Quiet(1); }, Is.Not.AllocatingGCMemory(), "switching layouts");
        }

        [Test]
        public void CollectedLateNothingIsSeenBeforeTheNextFrame()
        {
            var reference = Player(true, false);
            var player = Player(true, true);
            player.collectNextFrame = true;
            var poses = battery.poses;
            SetPose(player, poses[1]);
            Assert.That(player.BeginEvaluate(true));
            RigExecFrame.Complete();
            Assert.That(RigExecFrame.Pending, Is.EqualTo(1), "a late execute is not collected before rendering");
            RigExecFrame.CompleteLate();

            var frames = (double[])player.ControlFrames.Clone();
            var vertices = player.Meshes[0].Vertices.ToArray();
            var uploaded = new List<Vector3>();
            player.Meshes[0].Mesh.GetVertices(uploaded);
            SetPose(player, poses[poses.Length - 1]);
            Assert.That(player.BeginEvaluate(true));
            while (player.Executing)
                System.Threading.Thread.Yield();
            RigExecFrame.Complete();   // this frame's rendering: the finished execute is still not shown
            Assert.That(player.ControlFrames, Is.EqualTo(frames), "control frames before the collection");
            Assert.That(player.Meshes[0].Vertices.ToArray(), Is.EqualTo(vertices), "vertices before the collection");
            var still = new List<Vector3>();
            player.Meshes[0].Mesh.GetVertices(still);
            Assert.That(still, Is.EqualTo(uploaded), "the uploaded mesh before the collection");

            RigExecFrame.CompleteLate();   // the next frame, before its LateUpdate
            Assert.That(RigExecFrame.Pending, Is.EqualTo(0));
            SetPose(reference, poses[poses.Length - 1]);
            reference.Evaluate();
            AssertSame(reference, player, "collected the next frame");
            TestContext.Out.WriteLine($"late collection: waited {RigExecFrame.LateWaitMs:F2} ms, " +
                                      $"collected in {RigExecFrame.LateCollectMs:F2} ms");
        }

        [Test]
        public void EditModeEvaluatesAtOnce()
        {
            var player = Player(true, true);
            player.updateEvery = 4;
            SetPose(player, battery.poses[1]);
            int executes = player.Executes;
            player.gameObject.SendMessage("LateUpdate");
            Assert.That(RigExecFrame.Pending, Is.EqualTo(0), "nothing left on the pool");
            Assert.That(player.Executes, Is.EqualTo(executes + 1), "executed in LateUpdate itself, rate ignored");
        }

        [Test]
        public void NothingAllocatesPerFrameOffTheMainThread()
        {
            var players = new[] { Player(true, true), Player(false, true) };
            void Frame(int k)
            {
                var pose = battery.poses[k % battery.poses.Length];
                foreach (var player in players)
                {
                    for (int i = 0; i < pose.inputs.Length; i++)
                        player.SetChannel(player.FindChannel(pose.inputs[i]), pose.values[i] + 0.5 * (k & 1));
                    player.BeginEvaluate();
                }
                RigExecFrame.Complete();
            }
            for (int k = 0; k < 2 * battery.poses.Length; k++)
                Frame(k);
            for (int k = 0; k < battery.poses.Length; k++)
            {
                int frame = k + 1;
                Assert.That(() => Frame(frame), Is.Not.AllocatingGCMemory(), battery.poses[frame % battery.poses.Length].name);
            }
        }

        [Test]
        public void ABlendLiesBetweenTheLastTwoEvaluations()
        {
            var player = Player(false, false);
            var deformer = player.Meshes[0];
            deformer.KeepPrevious();
            SetPose(player, battery.poses[1]);
            player.Evaluate();
            var first = new Vector3[deformer.VertexCount];
            for (int v = 0; v < first.Length; v++)
                first[v] = deformer.Vertices[v].position;
            SetPose(player, battery.poses[battery.poses.Length - 1]);
            player.Evaluate();
            Assert.That(deformer.CanBlend);
            var shown = new List<Vector3>();
            float worst = 0f;
            foreach (float t in new[] { 0f, 0.5f, 1f })
            {
                deformer.Blend(t);
                deformer.Mesh.GetVertices(shown);
                for (int v = 0; v < first.Length; v++)
                {
                    var expected = Vector3.LerpUnclamped(first[v], deformer.Vertices[v].position, t);
                    worst = Mathf.Max(worst, (shown[v] - expected).magnitude);
                }
            }
            Assert.That(worst, Is.LessThan(1e-6f), "blended positions");
            TestContext.Out.WriteLine($"blend within {worst:G3} m of the linear blend");
        }

        [UnityTest]
        public IEnumerator InPlayModeThePlayerLoopCollectsBeforeRendering()
        {
            yield return new EnterPlayMode();
            var every = Player(true, true);
            var half = Player(true, true);
            half.updateEvery = 2;
            var hidden = Player(true, true);   // no camera sees it
            hidden.offScreenUpdateEvery = 0;
            var later = AutomaticPlayer();
            later.collectNextFrame = true;
            var jaw = every.FindChannel(battery.poses[5].inputs[0]);
            int startEvery = every.Executes, startHalf = half.Executes, startHidden = hidden.Executes;
            int startLater = later.Executes;
            long startCollected = RigExecFrame.CollectedTotal;
            const int frames = 12;
            for (int f = 0; f < frames; f++)
            {
                every.SetChannel(jaw, f);
                half.SetChannel(jaw, f);
                hidden.SetChannel(jaw, f);
                later.SetChannel(jaw, f);
                yield return null;
                Assert.That(RigExecFrame.Pending, Is.LessThanOrEqualTo(4), "nothing left over from earlier frames");
            }
            int ranEvery = every.Executes - startEvery, ranHalf = half.Executes - startHalf;
            TestContext.Out.WriteLine($"{frames} frames: {ranEvery} executes at every frame, {ranHalf} at every 2nd");
            Assert.That(ranEvery, Is.InRange(frames - 1, frames));
            Assert.That(ranHalf, Is.InRange(frames / 2 - 1, frames / 2 + 1));
            Assert.That(hidden.Executes - startHidden, Is.EqualTo(0), "off screen with 0: not evaluated at all");
            Assert.That(hidden.UpdateEveryNow(), Is.EqualTo(0));
            Assert.That(later.Executes - startLater, Is.InRange(frames - 1, frames), "collected late, every frame");
            // Where it sits: first in PostLateUpdate, which follows every LateUpdate and holds the rendering.
            var loop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
            var phases = Array.ConvertAll(loop.subSystemList, s => s.type);
            int late = Array.IndexOf(phases, typeof(UnityEngine.PlayerLoop.PreLateUpdate));
            int post = Array.IndexOf(phases, typeof(UnityEngine.PlayerLoop.PostLateUpdate));
            Assert.That(late, Is.GreaterThanOrEqualTo(0).And.LessThan(post));
            var postSystems = Array.ConvertAll(loop.subSystemList[post].subSystemList, s => s.type);
            Assert.That(postSystems[0], Is.EqualTo(typeof(RigExecFrame)));
            Assert.That(Array.IndexOf(postSystems, typeof(UnityEngine.PlayerLoop.PostLateUpdate.FinishFrameRendering)),
                        Is.GreaterThan(0));
            // Late collection: first in PreLateUpdate, the next frame's, before its Animator and LateUpdate.
            Assert.That(loop.subSystemList[late].subSystemList[0].type.DeclaringType, Is.EqualTo(typeof(RigExecFrame)));
            long collected = RigExecFrame.CollectedTotal - startCollected;
            TestContext.Out.WriteLine($"{collected} executes collected by the player loop");
            Assert.That(collected, Is.GreaterThanOrEqualTo(ranEvery + ranHalf + frames - 4), "the player loop collects them");
            yield return new ExitPlayMode();
        }
    }
}
