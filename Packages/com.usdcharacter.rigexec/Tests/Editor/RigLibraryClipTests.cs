// A motion clip file (.rigmotion) imported onto the battery's character (RigMotionImporter): the clip the test data
// holds as RigData/agreement/walk.motion.json (a Kimodo walk solved by the reference Python bake, its travel as root
// curves), and the reference evaluator's replay of it, walk.replay.bin (float32 x, y, z of every body point at every
// frame: the rig given the file's channel values, nothing else). Sampled at the first, second, a middle and the last
// frame, the rig must be given the file's values on every channel and pose the body as the replay did; with Travel
// the character must go as far and turn as much as the root curves say, and in place not at all.

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using RigExec.Editor;

namespace RigExec.Tests
{
    public class RigLibraryClipTests
    {
        [Serializable]
        class Battery
        {
            public string asset;
            public string pointsPath;
        }

        string clipPath;
        Battery battery;
        RigMotionFile file;
        string json;
        readonly List<GameObject> made = new List<GameObject>();

        [OneTimeSetUp]
        public void Import()
        {
            battery = JsonUtility.FromJson<Battery>(File.ReadAllText(RigTestData.Need("battery.json")));
            string source = RigTestData.Need(Path.Combine("agreement", "walk.motion.json"),
                                             "a Kimodo walk solved by the reference bake (agreement/walk.motion.json)");
            json = File.ReadAllText(source);
            file = RigMotionFile.FromJson(json, source);
            string character = Path.GetFileNameWithoutExtension(battery.asset);
            clipPath = $"{Path.GetDirectoryName(battery.asset).Replace('\\', '/')}/{character}@walk.rigmotion";
            File.WriteAllText(clipPath, json);
            AssetDatabase.ImportAsset(clipPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        }

        [OneTimeTearDown]
        public void Remove()
        {
            if (clipPath != null)
                AssetDatabase.DeleteAsset(clipPath);
        }

        [TearDown]
        public void Clean()
        {
            foreach (var go in made)
                if (go != null)
                    UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
        }

        void Reimport(bool travel)
        {
            var importer = (RigMotionImporter)AssetImporter.GetAtPath(clipPath);
            if (importer.travel != travel)
            {
                importer.travel = travel;
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();
            }
        }

        GameObject Character()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(battery.asset);
            Assert.That(prefab, Is.Not.Null, $"{battery.asset} did not import as a character");
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            made.Add(go);
            var player = go.GetComponent<RigExecPlayer>();
            Assert.That(player.IsOpen, "the player opens from the imported asset when enabled");
            player.SetThreaded(false);
            return go;
        }

        [Test]
        public void TheClipImportsWithItsRecord()
        {
            Reimport(true);
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            Assert.That(clip, Is.Not.Null, $"{clipPath} imported no clip");
            Assert.That(clip.frameRate, Is.EqualTo((float)file.frameRate));
            Assert.That(clip.length, Is.EqualTo((file.frames - 1) / (float)file.frameRate).Within(1e-5));
            var record = RigMotionBake.ReadRecord(clip);
            Assert.That(record, Is.Not.Null);
            Assert.That(record.frames, Is.EqualTo(file.frames));
            Assert.That(record.tableOptions, Is.EqualTo(file.options.tableOptions));
            Assert.That(record.rootMotion, Is.EqualTo(file.options.rootMotion));
            Assert.That(record.calibration, Is.EqualTo(file.calibration?.hash ?? ""));
            var info = AssetDatabase.LoadAssetAtPath<RigMotionInfo>(clipPath);
            Assert.That(info.controls, Is.EqualTo(file.controls.Length), "every control of the file became curves");
            Assert.That(info.holds, Is.EqualTo(file.holds.Length), "every held channel became a curve");
            TestContext.Out.WriteLine($"{clipPath}: {record.frames} frames at {record.frameRate} a second, {info.controls} controls, " +
                                      $"{info.holds} held channels, choices {string.Join(", ", record.tableOptions ?? new string[0])}");
        }

        [Test]
        public unsafe void EveryFrameSampledGivesTheRigTheFilesValuesAndTheReplaysBody()
        {
            string replayFile = RigTestData.Need(Path.Combine("agreement", "walk.replay.bin"),
                                                 "the reference evaluator's replay of agreement/walk.motion.json (walk.replay.bin)");
            Reimport(true);
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            var character = Character();
            var player = character.GetComponent<RigExecPlayer>();
            var replay = File.ReadAllBytes(replayFile);
            int body = player.Rig.PointsIndex(battery.pointsPath);
            int count = player.Rig.PointsSize(body);
            Assert.That(replay.Length, Is.EqualTo(12 * count * file.frames), "the replay holds every point at every frame");
            var animator = character.AddComponent<Animator>();
            var graph = PlayableGraph.Create("library clip");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                AnimationPlayableOutput.Create(graph, "library clip", animator).SetSourcePlayable(playable);
                double worstMove = 0, worstTurn = 0, worstPoint = 0;
                foreach (int f in new[] { 0, 1, file.frames / 2, file.frames - 1 })
                {
                    playable.SetTime(f / file.frameRate);
                    graph.Evaluate();
                    player.Evaluate();
                    foreach (var control in file.controls)
                        for (int i = 0; i < control.attrs.Length; i++)
                        {
                            string input = $"{control.path}.{control.attrs[i]}";
                            int channel = player.FindChannel(input);
                            Assert.That(channel, Is.GreaterThanOrEqualTo(0), input);
                            double want = control.values[f * control.attrs.Length + i];
                            double off = Math.Abs(player.GetChannel(channel) - want);
                            bool turn = control.attrs[i].StartsWith("avars:r");
                            if (turn)
                                worstTurn = Math.Max(worstTurn, off);
                            else
                                worstMove = Math.Max(worstMove, off);
                            Assert.That(off, Is.LessThan(turn ? 2e-3 : 1e-3), $"{input} at frame {f}");
                        }
                    foreach (var hold in file.holds)
                    {
                        string attr = hold.attr.StartsWith("avars:") ? hold.attr : "avars:" + hold.attr;
                        int channel = -1;
                        for (int c = 0; c < player.ChannelCount && channel < 0; c++)
                            if (player.ChannelName(c).EndsWith("/" + hold.control + "." + attr))
                                channel = c;
                        Assert.That(channel, Is.GreaterThanOrEqualTo(0), $"{hold.control}.{attr}");
                        Assert.That(player.GetChannel(channel), Is.EqualTo(hold.value), $"{hold.control}.{attr} held at frame {f}");
                    }
                    var points = player.Rig.PointsData(body);
                    int at = 12 * count * f;
                    for (int p = 0; p < 3 * count; p++)
                        worstPoint = Math.Max(worstPoint, Math.Abs(points[p] - BitConverter.ToSingle(replay, at + 4 * p)));
                }
                TestContext.Out.WriteLine($"{file.controls.Length} controls at frames 0, 1, {file.frames / 2}, {file.frames - 1}: channels within " +
                                          $"{worstMove:G3} cm and {worstTurn:G3} degrees of the file's; {count} body points within " +
                                          $"{worstPoint:G3} cm of the reference replay");
                Assert.That(worstPoint, Is.LessThan(5e-3), "the body as the reference evaluator posed it");
            }
            finally
            {
                graph.Destroy();
            }
        }

        // Played frame by frame through an Animator that applies root motion: how far the character went and how much it
        // turned, from where it started.
        (float distance, float turn) Travelled(AnimationClip clip)
        {
            var character = Character();
            var animator = character.AddComponent<Animator>();
            animator.applyRootMotion = true;
            var graph = PlayableGraph.Create("travel");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                AnimationPlayableOutput.Create(graph, "travel", animator).SetSourcePlayable(playable);
                graph.Play();
                graph.Evaluate(0);
                for (int f = 1; f < file.frames; f++)
                    graph.Evaluate(1f / (float)file.frameRate);
                var moved = character.transform.position;
                return (new Vector2(moved.x, moved.z).magnitude, character.transform.eulerAngles.y);
            }
            finally
            {
                graph.Destroy();
            }
        }

        [Test]
        public void WithTravelTheCharacterGoesAsFarAsTheRootCurvesSayAndInPlaceItStays()
        {
            Assert.That(file.HasRoot, "the reference walk carries its travel as root curves");
            int last = file.frames - 1;
            // Metres; the turn as Unity's yaw (rig space is right-handed, so a turn of a degrees about y is -a here).
            float distance = (float)(Math.Sqrt(file.root.x[last] * file.root.x[last] + file.root.z[last] * file.root.z[last]) / 100);
            float turn = (float)(file.root.turn[0] - file.root.turn[last]);
            Reimport(true);
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            var bindings = AnimationUtility.GetCurveBindings(clip);
            Assert.That(Array.FindAll(bindings, b => b.propertyName.StartsWith("MotionT") || b.propertyName.StartsWith("MotionQ")).Length,
                        Is.EqualTo(7), "MotionT x, y, z and MotionQ x, y, z, w");
            var (went, turned) = Travelled(clip);
            TestContext.Out.WriteLine($"travel: the root curves end {distance:F4} m from the start, turned {turn:F3} degrees; the character " +
                                      $"went {went:F4} m and turned {Mathf.DeltaAngle(0, turned):F3}");
            Assert.That(went, Is.EqualTo(distance).Within(1e-3f + 1e-3f * distance));
            Assert.That(Mathf.DeltaAngle(turn, turned), Is.EqualTo(0).Within(0.05f));

            Reimport(false);
            clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            Assert.That(Array.FindAll(AnimationUtility.GetCurveBindings(clip), b => b.propertyName.StartsWith("Motion")), Is.Empty,
                        "in place: no root motion");
            (went, turned) = Travelled(clip);
            Assert.That(went, Is.EqualTo(0).Within(1e-6f));
            Assert.That(Mathf.DeltaAngle(0, turned), Is.EqualTo(0).Within(1e-4f));
            Reimport(true);
        }

        [Test]
        public void AFileOfAnotherFormatOrWithoutItsCharacterIsRefusedInWords()
        {
            Assert.Throws<InvalidDataException>(() => RigMotionFile.FromJson("{\"format\":\"something-else\",\"version\":1}", "x"));
            Assert.Throws<InvalidDataException>(() => RigMotionFile.FromJson(json.Replace("\"version\":1", "\"version\":2"), "x"));
            string folder = Path.GetDirectoryName(battery.asset).Replace('\\', '/');
            Assert.That(RigMotionImporter.Character($"{folder}/nobody@walk.rigmotion", "nobody", out string missing), Is.Null);
            Assert.That(missing, Does.Contain("nobody.rigexec"));
            string character = Path.GetFileNameWithoutExtension(battery.asset);
            Assert.That(RigMotionImporter.Character(clipPath, character, out _), Is.EqualTo(battery.asset));
        }
    }
}
