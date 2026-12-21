// A Unity Humanoid clip baked onto the controls (RigHumanoidSource, RigMotionBake.BakeHumanoid), on a
// clip made here from muscle curves: it starts at the character's rest pose (read back through its
// Avatar), moves the root forward for a second, then stands with a slow sideways drift while the
// left arm rises, the right knee bends and the left index finger curls. The character and the tables
// are the ones in the test data (RigData and Assets/RigTest; RigTestData).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using RigExec.Editor;

namespace RigExec.Tests
{
    public class RigHumanoidMotionTests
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

        [TearDown]
        public void Clean()
        {
            foreach (var go in made)
                if (go != null)
                    UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
        }

        const int Frames = 61, Moving = 30;     // two seconds at 30 a second; the root moves over the first
        const double Travel = 0.6, Drift = 0.03;    // metres forward, then sideways while standing

        static string TableJson()
        {
            return File.ReadAllText(RigTestData.Table("humanoid_proxy.json"));
        }

        GameObject Character()
        {
            var battery = JsonUtility.FromJson<ControlBattery>(File.ReadAllText(RigTestData.Need("battery.json")));
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(battery.asset));
            made.Add(go);
            go.GetComponent<RigExecPlayer>().SetThreaded(false);
            return go;
        }

        // A clip's property for a muscle: the fingers' are named "LeftHand.Index.1 Stretched" in clips.
        static string Property(string muscle)
        {
            var finger = Regex.Match(muscle, @"^(Left|Right) (Thumb|Index|Middle|Ring|Little) (\d) (.+)$");
            return finger.Success ? $"{finger.Groups[1]}Hand.{finger.Groups[2]}.{finger.Groups[3]} {finger.Groups[4]}" : muscle;
        }

        /// <summary>The coded clip, keyed every frame: the rest's muscles with `change(frame)` added.</summary>
        static AnimationClip MuscleClip(GameObject character)
        {
            var avatar = RigHumanoidSource.AvatarOf(character);
            var handler = new HumanPoseHandler(avatar, character.transform);
            var rest = new HumanPose();
            handler.GetHumanPose(ref rest);
            handler.Dispose();
            double Ramp(int f, int from, int to) => Math.Clamp((f - from) / (double)(to - from), 0, 1);
            var change = new Dictionary<string, Func<int, double>>
            {
                ["Left Arm Down-Up"] = f => 0.6 * Ramp(f, Moving, Frames - 1),
                ["Right Lower Leg Stretch"] = f => -0.8 * Ramp(f, Moving, Frames - 1),
                ["Right Upper Leg Front-Back"] = f => 0.3 * Ramp(f, Moving, Frames - 1),
                ["Left Index 1 Stretched"] = f => -1.2 * Ramp(f, Moving, Frames - 1),
                ["Left Index 2 Stretched"] = f => -1.2 * Ramp(f, Moving, Frames - 1),
                ["Left Index 3 Stretched"] = f => -1.2 * Ramp(f, Moving, Frames - 1),
            };
            var clip = new AnimationClip { name = "coded_muscles", frameRate = 30 };
            void Curve(string property, Func<int, double> value)
            {
                var keys = new Keyframe[Frames];
                for (int f = 0; f < Frames; f++)
                    keys[f] = new Keyframe(f / 30f, (float)value(f));
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), property), new AnimationCurve(keys));
            }
            for (int m = 0; m < HumanTrait.MuscleCount; m++)
            {
                string name = HumanTrait.MuscleName[m];
                float at = rest.muscles[m];
                Curve(Property(name), change.TryGetValue(name, out var by) ? f => at + by(f) : (Func<int, double>)(f => at));
            }
            Curve("RootT.x", f => rest.bodyPosition.x + Drift * Ramp(f, Moving, Frames - 1));
            Curve("RootT.y", f => rest.bodyPosition.y);
            Curve("RootT.z", f => rest.bodyPosition.z + Travel * Ramp(f, 0, Moving));
            Curve("RootQ.x", f => rest.bodyRotation.x);
            Curve("RootQ.y", f => rest.bodyRotation.y);
            Curve("RootQ.z", f => rest.bodyRotation.z);
            Curve("RootQ.w", f => rest.bodyRotation.w);
            Assert.That(clip.humanMotion, "a Humanoid clip");
            return clip;
        }

        /// <summary>Batch (run with -executeMethod by the test scripts): save the coded clip as coded_muscles.anim in the
        /// job's clipFolder, for the bake's pictures and video.</summary>
        public static void WriteCodedClip()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                var job = JsonUtility.FromJson<RigExecBatch.MotionJob>(File.ReadAllText(args[Array.IndexOf(args, "-rigexecJob") + 1]));
                var battery = JsonUtility.FromJson<ControlBattery>(File.ReadAllText(RigTestData.Need("battery.json")));
                var character = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(battery.asset));
                var clip = MuscleClip(character);
                UnityEngine.Object.DestroyImmediate(character);
                Directory.CreateDirectory(job.clipFolder);
                string path = $"{job.clipFolder}/{clip.name}.anim";
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.CreateAsset(clip, path);
                AssetDatabase.SaveAssets();
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        // The rig's joints per frame as the baked clip plays on the character (the travel left out when in place).
        static List<double[]> Played(GameObject character, RigMotionBake.Result result)
        {
            var player = character.GetComponent<RigExecPlayer>();
            var animator = character.GetComponent<Animator>();
            if (animator == null)
                animator = character.AddComponent<Animator>();
            var graph = PlayableGraph.Create("played");
            var frames = new List<double[]>();
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, result.clip);
                AnimationPlayableOutput.Create(graph, "played", animator).SetSourcePlayable(playable);
                for (int f = 0; f < result.source.frames; f++)
                {
                    playable.SetTime(f / result.source.frameRate);
                    graph.Evaluate();
                    player.Evaluate();
                    var joints = new double[16 * player.Rig.JointCount];
                    player.Rig.JointMatrices(0, joints);
                    frames.Add(joints);
                }
            }
            finally
            {
                graph.Destroy();
            }
            return frames;
        }

        static int RigJoint(NativeRig rig, string name)
        {
            for (int j = 0; j < rig.JointCount; j++)
                if (rig.JointPath(j).EndsWith("/" + name))
                    return j;
            throw new ArgumentException($"no joint {name}");
        }

        [Test]
        public void ABakedHumanoidClipPutsTheRigsJointsWhereTheProxysAre()
        {
            var character = Character();
            var clip = MuscleClip(character);
            var table = RigMotionTable.FromJson(TableJson());
            var result = RigMotionBake.BakeHumanoid(character, clip, TableJson(), pinFeet: false);
            var source = result.source;
            Assert.That(source.inPlace, "the default bake is in place");
            Assert.That(source.frames, Is.EqualTo(Frames));
            TestContext.Out.WriteLine($"root at the end: {source.root[3 * (Frames - 1)]:F1}, {source.root[3 * (Frames - 1) + 1]:F1} cm, " +
                                      $"turn {source.root[3 * (Frames - 1) + 2]:F2}; scale {result.map.Scale:F4}");
            Assert.That(source.root[3 * (Frames - 1) + 1] - source.root[1], Is.EqualTo(100 * Travel).Within(3), "the travel is root motion");
            Assert.That(result.map.Scale, Is.EqualTo(1).Within(0.01), "the proxy has the character's proportions");

            // The proxy's joints are the rig's: every rest alignment is (nearly) none.
            double align = Enumerable.Range(0, result.map.BoneCount).Max(b => result.map.AlignAngle(b));
            TestContext.Out.WriteLine($"largest rest alignment {align:F3} degrees");
            Assert.That(align, Is.LessThan(0.5), "the rest alignments are identity");

            // In place: the hips stay over the origin while the root travels.
            int hips = table.Joint("hips_def");
            double hipsAway = Enumerable.Range(0, Frames).Max(f => Math.Abs(source.positions[3 * (f * source.joints + hips) + 2]));
            Assert.That(hipsAway, Is.LessThan(5), "in place, the hips do not travel");

            // The source as the bake places it: its lowest ball on the rig's floor (the proxy's floor is where
            // Unity's humanoid put its feet, which is not exactly the rig's rest), scaled about it.
            var map = result.map;
            double Expected(int f, int j, int c)
            {
                double v = source.positions[3 * (f * source.joints + j) + c];
                return c == 1 ? (v - map.SourceFloor) * map.Scale + map.RigFloor : v * map.Scale;
            }
            TestContext.Out.WriteLine($"floors: the proxy's lowest ball {map.SourceFloor:F2} cm, the rig's {map.RigFloor:F2} cm");
            var player = character.GetComponent<RigExecPlayer>();
            var played = Played(character, result);
            var worst = new Dictionary<string, (double cm, string joint, int frame)> { ["body"] = (0, "", 0), ["fingers"] = (0, "", 0) };
            var each = new List<(double cm, string joint, int frame)>();
            for (int j = 0; j < table.joints.Length; j++)
            {
                string name = table.joints[j];
                int rig = RigJoint(player.Rig, name);
                string group = Regex.IsMatch(name, "^(thumb|index|middle|ring|pinky)_") ? "fingers" : "body";
                var mine = (cm: 0.0, joint: name, frame: 0);
                for (int f = 0; f < Frames; f++)
                {
                    double d = 0;
                    for (int c = 0; c < 3; c++)
                    {
                        double e = played[f][16 * rig + 12 + c] - Expected(f, j, c);
                        d += e * e;
                    }
                    d = Math.Sqrt(d);
                    if (d > worst[group].cm)
                        worst[group] = (d, name, f);
                    if (d > mine.cm)
                        mine = (d, name, f);
                }
                each.Add(mine);
            }
            TestContext.Out.WriteLine("worst joints: " + string.Join(", ", each.OrderByDescending(e => e.cm).Take(6)
                                                                               .Select(e => $"{e.joint} {e.cm:F2} cm (frame {e.frame})")));
            foreach (var pair in worst)
                TestContext.Out.WriteLine($"{pair.Key}: worst {pair.Value.cm:F2} cm ({pair.Value.joint}, frame {pair.Value.frame})");
            Assert.That(worst["body"].cm, Is.LessThan(1.0), "the body's joints where the proxy's are");
            Assert.That(worst["fingers"].cm, Is.LessThan(0.5), "the fingers' joints where the proxy's are");

            // The arm rose, the knee bent and the finger curled on the proxy, so the measure above is not of a still pose.
            int elbow = table.Joint("elbow_l_def"), knee = table.Joint("knee_r_def"), tip = table.Joint("index_004_l_def");
            double Moved(int j) => Math.Sqrt(Enumerable.Range(0, 3).Sum(c => Math.Pow(
                source.positions[3 * ((Frames - 1) * source.joints + j) + c] - source.positions[3 * (Moving * source.joints + j) + c], 2)));
            TestContext.Out.WriteLine($"moved while standing: left elbow {Moved(elbow):F1} cm, right knee {Moved(knee):F1} cm, " +
                                      $"left index tip {Moved(tip):F1} cm");
            Assert.That(Moved(elbow), Is.GreaterThan(5));
            Assert.That(Moved(knee), Is.GreaterThan(5));
            Assert.That(Moved(tip), Is.GreaterThan(2));
        }

        [Test]
        public void APlantedFootIsFoundFromTheFeetAndHeld()
        {
            var character = Character();
            var clip = MuscleClip(character);
            var table = RigMotionTable.FromJson(TableJson());
            var result = RigMotionBake.BakeHumanoid(character, clip, TableJson());
            var source = result.source;
            int Flag(string joint) => Array.FindIndex(table.contacts, c => c.source == joint);
            int leftAnkle = Flag("ankle_l_def"), rightAnkle = Flag("ankle_r_def");
            string Flags(int flag) => new string(Enumerable.Range(0, Frames).Select(f => source.Contact(f, flag) ? '|' : '.').ToArray());
            TestContext.Out.WriteLine($"left ankle  {Flags(leftAnkle)}\nright ankle {Flags(rightAnkle)}");
            Assert.That(Enumerable.Range(0, Moving).Count(f => source.Contact(f, leftAnkle)), Is.LessThan(3), "not planted while the root moves");
            Assert.That(Enumerable.Range(Moving + 2, Frames - Moving - 2).All(f => source.Contact(f, leftAnkle)),
                        "the standing left foot planted throughout");
            Assert.That(source.Contact(Frames - 1, rightAnkle), Is.False, "the right foot lifted by the knee bend");

            // Held: the planted left ankle does not slide in the world, though the body drifts sideways.
            var player = character.GetComponent<RigExecPlayer>();
            var played = Played(character, result);
            int ankle = RigJoint(player.Rig, "ankle_l_def"), sourceAnkle = table.Joint("ankle_l_def");
            double World(int f, int c, double pose) => pose + (c == 0 ? source.root[3 * f] : c == 2 ? source.root[3 * f + 1] : 0) * result.map.Scale;
            int first = Moving + 2;
            double slide = 0, drifted = 0;
            for (int f = first; f < Frames; f++)
            {
                double s = 0, d = 0;
                foreach (int c in new[] { 0, 2 })
                {
                    s += Math.Pow(World(f, c, played[f][16 * ankle + 12 + c]) - World(first, c, played[first][16 * ankle + 12 + c]), 2);
                    d += Math.Pow(World(f, c, source.positions[3 * (f * source.joints + sourceAnkle) + c]) -
                                  World(first, c, source.positions[3 * (first * source.joints + sourceAnkle) + c]), 2);
                }
                slide = Math.Max(slide, Math.Sqrt(s));
                drifted = Math.Max(drifted, Math.Sqrt(d));
            }
            TestContext.Out.WriteLine($"planted left ankle: the proxy's slides {drifted:F2} cm in the world, the baked one {slide:F2} cm");
            Assert.That(drifted, Is.GreaterThan(1), "the clip drifts the planted foot");
            Assert.That(slide, Is.LessThan(0.5), "the bake holds it");
        }
    }
}
