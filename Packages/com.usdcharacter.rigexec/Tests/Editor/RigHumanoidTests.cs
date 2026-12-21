// The Humanoid Avatar the importer builds on a proxy skeleton (RigHumanoid), on the fitted character
// the test data imports with the Biped's humanoid table beside it (RigTestData).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace RigExec.Tests
{
    public class RigHumanoidTests
    {
        static string DataFolder
        {
            get
            {
                var named = Environment.GetEnvironmentVariable("RIGEXEC_TEST_DATA");
                return string.IsNullOrEmpty(named) ? Path.Combine(Directory.GetCurrentDirectory(), "RigData") : named;
            }
        }

        const string Bare = "Assets/RigTestNoHumanoid";
        readonly List<GameObject> made = new List<GameObject>();

        [TearDown]
        public void Clean()
        {
            foreach (var go in made)
                if (go != null)
                    UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
            if (AssetDatabase.IsValidFolder(Bare))
                AssetDatabase.DeleteAsset(Bare);
        }

        static string AssetPath => JsonUtility.FromJson<ControlBattery>(File.ReadAllText(RigTestData.Need("battery.json"))).asset;

        static Avatar AvatarOf(string asset) => AssetDatabase.LoadAllAssetsAtPath(asset).OfType<Avatar>().SingleOrDefault();

        [Test]
        public void TheImportedCharacterHasAHumanAvatarWithEveryRequiredBone()
        {
            var avatar = AvatarOf(AssetPath);
            Assert.That(avatar, Is.Not.Null, "an Avatar sub-asset");
            Assert.That(avatar.isValid && avatar.isHuman, "valid and human");
            Assert.That(avatar.name, Does.EndWith("Avatar"));
            var mapped = new HashSet<string>(avatar.humanDescription.human.Select(b => b.humanName));
            var missing = Enumerable.Range(0, HumanTrait.BoneCount).Where(HumanTrait.RequiredBone)
                                    .Select(i => HumanTrait.BoneName[i]).Where(n => !mapped.Contains(n)).ToList();
            Assert.That(missing, Is.Empty, "every required human bone is mapped");
            TestContext.Out.WriteLine($"{avatar.name}: {mapped.Count} human bones mapped");
        }

        [Test]
        public void TheDescriptionIsUnitysTPoseAndTheRestIsOurAPose()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetPath);
            var avatar = AvatarOf(AssetPath);
            var character = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            made.Add(character);
            var proxy = character.transform.Find(RigHumanoid.ProxyName);
            Assert.That(proxy, Is.Not.Null, "the proxy skeleton");
            var bones = proxy.GetComponentsInChildren<Transform>(true).Where(t => t != proxy).ToDictionary(t => t.name);
            var human = avatar.humanDescription.human.ToDictionary(b => b.humanName, b => b.boneName);

            // At rest the proxy is the rig's rest joints, in Unity space: our A-pose.
            var player = character.GetComponent<RigExecPlayer>();
            using (var rig = new NativeRig(player.asset.rigexec, "rest"))
            {
                var rest = new double[16 * rig.JointCount];
                rig.JointMatrices(1, rest);
                double worst = 0;
                for (int j = 0; j < rig.JointCount; j++)
                {
                    string path = rig.JointPath(j), name = path.Substring(path.LastIndexOf('/') + 1);
                    if (!bones.TryGetValue(name, out var bone))
                        continue;
                    var at = RigSpace.Point((float)rest[16 * j + 12], (float)rest[16 * j + 13], (float)rest[16 * j + 14]);
                    worst = Math.Max(worst, (bone.position - at).magnitude);
                }
                Assert.That(worst, Is.LessThan(1e-4), "the proxy at rest sits on the rig's rest joints");
            }
            var aPose = bones.ToDictionary(p => p.Key, p => p.Value.position - bones[human["Hips"]].position);

            Vector3 Bone(string humanName) => bones[human[humanName]].position;
            double Elevation(Vector3 v) => Math.Asin(Mathf.Clamp(v.normalized.y, -1, 1)) * 180 / Math.PI;
            double restArm = Elevation(Bone("LeftLowerArm") - Bone("LeftUpperArm"));

            var handler = new HumanPoseHandler(avatar, character.transform);
            var pose = new HumanPose();
            handler.GetHumanPose(ref pose);
            var captured = new HumanPose { bodyPosition = pose.bodyPosition, bodyRotation = pose.bodyRotation, muscles = (float[])pose.muscles.Clone() };

            // The description is a T-pose: the arms level, the legs straight down.
            foreach (var skeletonBone in avatar.humanDescription.skeleton)
                if (bones.TryGetValue(skeletonBone.name, out var described))
                    described.localRotation = skeletonBone.rotation;
            var report = new List<string>();
            foreach (var side in new[] { "Left", "Right" })
            {
                double upper = Elevation(Bone(side + "LowerArm") - Bone(side + "UpperArm"));
                double fore = Elevation(Bone(side + "Hand") - Bone(side + "LowerArm"));
                double thigh = Elevation(Bone(side + "LowerLeg") - Bone(side + "UpperLeg"));
                double shin = Elevation(Bone(side + "Foot") - Bone(side + "LowerLeg"));
                report.Add($"{side}: upper arm {upper:F1}, forearm {fore:F1}, thigh {thigh:F1}, shin {shin:F1}");
                Assert.That(Math.Abs(upper), Is.LessThan(1), $"{side} upper arm level");
                Assert.That(Math.Abs(fore), Is.LessThan(1), $"{side} forearm level");
                Assert.That(thigh, Is.LessThan(-89), $"{side} thigh down");
                Assert.That(shin, Is.LessThan(-89), $"{side} shin down");
            }
            TestContext.Out.WriteLine($"rest upper arm {restArm:F1} degrees of elevation; the description's: " + string.Join("; ", report));
            Assert.That(restArm, Is.LessThan(-30), "the rest is an A-pose");

            // Unity reads that T-pose as its own: zero muscles is Unity's neutral pose (knees and elbows bent, arms
            // part way down), and a T-pose is these values on every humanoid.
            var tPose = new HumanPose();
            handler.GetHumanPose(ref tPose);
            float Muscle(string name) => tPose.muscles[Array.IndexOf(HumanTrait.MuscleName, name)];
            var expected = new Dictionary<string, float>
            {
                ["Arm Down-Up"] = 0.4f, ["Arm Front-Back"] = 0.3f, ["Forearm Stretch"] = 1f,
                ["Upper Leg Front-Back"] = 0.6f, ["Lower Leg Stretch"] = 1f,
            };
            foreach (var side in new[] { "Left", "Right" })
                foreach (var pair in expected)
                    Assert.That(Muscle($"{side} {pair.Key}"), Is.EqualTo(pair.Value).Within(0.05), $"{side} {pair.Key}");
            // Its hands are flat and open: each finger straight, its first bone in the palm's plane. Unity reads the
            // description's fingers at the same muscle values whatever their shape (as it reads the arms at 0.4), so
            // the flat hand is checked by its shape; the values are logged.
            // The description names finger bones with spaces ("Left Index Proximal"), the body's without.
            double bent = 0, offPalm = 0;
            foreach (var side in new[] { "Left", "Right" })
            {
                var palm = Vector3.Cross(Bone($"{side} Index Proximal") - Bone($"{side} Little Proximal"),
                                         Bone($"{side} Middle Proximal") - Bone(side + "Hand")).normalized;
                foreach (var finger in new[] { "Index", "Middle", "Ring", "Little" })
                {
                    Vector3 a = Bone($"{side} {finger} Intermediate") - Bone($"{side} {finger} Proximal");
                    Vector3 b = Bone($"{side} {finger} Distal") - Bone($"{side} {finger} Intermediate");
                    bent = Math.Max(bent, Vector3.Angle(a, b));
                    offPalm = Math.Max(offPalm, Math.Abs(90 - Vector3.Angle(a, palm)));
                }
                bent = Math.Max(bent, Vector3.Angle(Bone($"{side} Thumb Intermediate") - Bone($"{side} Thumb Proximal"),
                                                    Bone($"{side} Thumb Distal") - Bone($"{side} Thumb Intermediate")));
            }
            TestContext.Out.WriteLine($"the description's hands: fingers bent at most {bent:F2} degrees, {offPalm:F2} out of the palm");
            Assert.That(bent, Is.LessThan(1), "straight fingers and thumbs");
            Assert.That(offPalm, Is.LessThan(1), "fingers in the palm's plane");
            var fingers = HumanTrait.MuscleName.Where(n => Regex.IsMatch(n, "^(Left|Right) (Thumb|Index|Middle|Ring|Little) ")).ToList();
            TestContext.Out.WriteLine("finger muscles at the description: " + string.Join(", ", fingers.Select(n => $"{n} {Muscle(n):F2}")));
            double fingerWorst = fingers.Where(n => !n.Contains("Thumb")).Max(n => Math.Abs(Muscle(n)));
            TestContext.Out.WriteLine($"largest finger muscle (not the thumb) {fingerWorst:F2}");

            // And the rest's own pose puts our A-pose back.
            handler.SetHumanPose(ref captured);
            // The fingers' rest (curled, the thumb across the palm) is partly outside Unity's default finger ranges
            // measured from the flat hand, so they are held to a looser bound than the body.
            var back = new Dictionary<bool, (double cm, string joint)> { [false] = (0, ""), [true] = (0, "") };
            foreach (var pair in bones)
                if (human.ContainsValue(pair.Key))
                {
                    bool finger = Regex.IsMatch(pair.Key, "^(thumb|index|middle|ring|pinky)_");
                    double d = 100 * (pair.Value.position - bones[human["Hips"]].position - aPose[pair.Key]).magnitude;
                    if (d > back[finger].cm)
                        back[finger] = (d, pair.Key);
                }
            TestContext.Out.WriteLine($"the rest's human pose puts the body back within {back[false].cm:F2} cm ({back[false].joint}), " +
                                      $"the fingers within {back[true].cm:F2} cm ({back[true].joint})");
            Assert.That(back[false].cm, Is.LessThan(1), "the A-pose back");
            Assert.That(back[true].cm, Is.LessThan(3), "the fingers' rest back, near enough");
            handler.Dispose();
        }

        [Test]
        public void ACharacterWithoutATableImportsWithoutAnAvatar()
        {
            AssetDatabase.CreateFolder("Assets", "RigTestNoHumanoid");
            string name = Path.GetFileNameWithoutExtension(AssetPath);
            string folder = Path.GetDirectoryName(AssetPath);
            File.Copy(Path.Combine(folder, name + ".rigmesh"), Path.Combine(Bare, name + ".rigmesh"));
            File.Copy(Path.Combine(folder, name + ".rigexec"), Path.Combine(Bare, name + ".rigexec"));
            LogAssert.Expect(LogType.Log, new Regex("no humanoid table .* so no Humanoid Avatar"));
            AssetDatabase.Refresh();
            string asset = $"{Bare}/{name}.rigexec";
            var character = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
            Assert.That(character, Is.Not.Null, "the character still imports");
            Assert.That(character.GetComponent<RigExecPlayer>(), Is.Not.Null);
            Assert.That(AvatarOf(asset), Is.Null, "no Avatar");
            Assert.That(character.transform.Find(RigHumanoid.ProxyName), Is.Null, "no proxy skeleton");
        }
    }
}
