// What the package says about the usdRig behind it, and how it refuses files made with another usdRig:
// the library's own build (RigBuild), the sentences RigFiles writes, and a player and an import handed
// such files (they must say so once, in words, draw nothing and throw nothing). Then a damaged .rigmesh
// (cut short, a block outside the file), refused the same way, and an open that fails for any other reason,
// which must leave the player closed.
//
// The test character (RigData/battery.json; RigTestData) is exported with this
// package's usdRig. Sidecars that name no usdRig or another one are made here from its .rigmesh by
// rewriting the header. A .rigexec of an older format cannot be made here: RigData/older/ holds one
// (older.rigexec and older.rigmesh, an export from usdRig v0.2.0) when the test data has it; without it the
// two tests that need one are ignored, saying so.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace RigExec.Tests
{
    public class RigFilesTests
    {
        const string AnotherCommit = "0123456789abcdef0123456789abcdef01234567";
        const string OlderFolder = "Assets/RigTestOlder";

        static string DataFolder
        {
            get
            {
                var named = Environment.GetEnvironmentVariable("RIGEXEC_TEST_DATA");
                return string.IsNullOrEmpty(named) ? Path.Combine(Directory.GetCurrentDirectory(), "RigData") : named;
            }
        }

        static Battery battery;
        string scratch;
        readonly List<GameObject> made = new List<GameObject>();

        [OneTimeSetUp]
        public void Load()
        {
            var file = RigTestData.Need("battery.json");
            battery = JsonUtility.FromJson<Battery>(File.ReadAllText(file));
        }

        [SetUp]
        public void Scratch()
        {
            scratch = Path.Combine(Path.GetTempPath(), "rigexec_files_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
        }

        [TearDown]
        public void Clean()
        {
            foreach (var go in made)
                if (go != null)
                    UnityEngine.Object.DestroyImmediate(go);
            made.Clear();
            if (Directory.Exists(scratch))
                Directory.Delete(scratch, true);
            if (AssetDatabase.IsValidFolder(OlderFolder))
                AssetDatabase.DeleteAsset(OlderFolder);
        }

        static string Expected(string name, string what) =>
            $"{name} was made with {what}; this package plays {RigBuild.Describe()}. Make its .rigexec and .rigmesh again with this usdRig.";

        [Test]
        public void TheLibrarySaysWhichUsdRigItPlays()
        {
            Assert.That(RigBuild.UsdRigCommit, Does.Match("^[0-9a-f]{40}$"), "the full commit, from the library");
            Assert.That(RigBuild.RigexecFormat, Is.GreaterThan(0));
            StringAssert.Contains($"(usdRig {RigBuild.ShortCommit})", RigBuild.Library);
            Assert.That(RigBuild.Describe(), Is.EqualTo($"usdRig {RigBuild.ShortCommit}, .rigexec format {RigBuild.RigexecFormat}"));
            // The test character was exported with this usdRig, and its .rigmesh says so.
            var sidecar = RigMeshFile.Read(battery.sidecar);
            Assert.That(sidecar.madeWith, Is.Not.Null);
            Assert.That(RigFiles.SameCommit(sidecar.madeWith.usdRig, RigBuild.UsdRigCommit), sidecar.madeWith.usdRig);
            Assert.That(RigFiles.SidecarProblem(sidecar, "hero"), Is.Null);
        }

        [Test]
        public void ASidecarThatNamesNoUsdRigOrAnotherIsRefusedInWords()
        {
            string none = $"hero was made with an older usdRig (its .rigmesh does not say which); this package plays "
                        + $"{RigBuild.Describe()}. Make its .rigexec and .rigmesh again with this usdRig.";
            Assert.That(RigFiles.SidecarProblem(new RigMeshFile(), "hero"), Is.EqualTo(none));
            Assert.That(RigFiles.SidecarProblem(new RigMeshFile { madeWith = new RigMeshMadeWith() }, "hero"), Is.EqualTo(none));
            var other = new RigMeshFile { madeWith = new RigMeshMadeWith { usdRig = AnotherCommit } };
            Assert.That(RigFiles.SidecarProblem(other, "hero"), Is.EqualTo(Expected("hero", "usdRig 0123456")));
            var ours = new RigMeshFile { madeWith = new RigMeshMadeWith { usdRig = RigBuild.ShortCommit } };
            Assert.That(RigFiles.SidecarProblem(ours, "hero"), Is.Null, "seven characters name the same commit");
            Assert.Throws<RigFilesException>(() => RigFiles.Require(other, "hero"));
        }

        [Test]
        public void AFormatTheLibraryRefusesIsSaidInWords()
        {
            Assert.That(RigFiles.FormatProblem("unsupported .rigexec format version 32 (this reader reads 80); rebake", "hero"),
                        Is.EqualTo(Expected("hero", "an older usdRig (.rigexec format 32)")));
            int newer = RigBuild.RigexecFormat + 1;
            Assert.That(RigFiles.FormatProblem($"unsupported .rigexec format version {newer} (this reader reads 80); rebake", "hero"),
                        Does.StartWith($"hero was made with a newer usdRig (.rigexec format {newer})"));
            Assert.That(RigFiles.FormatProblem("not a v4 .rigexec (old REXB container); rebake", "hero"),
                        Is.EqualTo(Expected("hero", "an older usdRig (an older .rigexec container)")));
            Assert.That(RigFiles.FormatProblem("malformed .rigexec: the FlatBuffers verifier refused it", "hero"), Is.Null,
                        "a damaged file is not called old");
        }

        [Test]
        public void APlayerGivenASidecarThatNamesNoUsdRigSaysSoOnceAndDrawsNothing()
        {
            var (rigexec, sidecar) = Pair("unstamped", battery.rigexec, Restamp(File.ReadAllBytes(battery.sidecar), null));
            string expected = $"unstamped was made with an older usdRig (its .rigmesh does not say which); this package "
                            + $"plays {RigBuild.Describe()}. Make its .rigexec and .rigmesh again with this usdRig.";
            int warnings = 0;
            void Count(string text, string _, LogType type)
            {
                if (type == LogType.Warning && text.Contains(expected))
                    warnings++;
            }
            Application.logMessageReceived += Count;
            try
            {
                var player = Player("unstamped", rigexec, sidecar);
                Assert.That(player.IsOpen, Is.False);
                Assert.That(player.Problem, Is.EqualTo(expected));
                // Enabled again, opened again, evaluated by the editor's loop: still nothing drawn, nothing more logged.
                player.enabled = false;
                player.enabled = true;
                player.Open();
                Assert.That(player.IsOpen, Is.False);
                Assert.That(player.Problem, Is.EqualTo(expected));
                Assert.That(player.transform.childCount, Is.EqualTo(0), "nothing drawn");
            }
            finally
            {
                Application.logMessageReceived -= Count;
            }
            Assert.That(warnings, Is.EqualTo(1), "said once");
        }

        [Test]
        public void APlayerGivenASidecarOfAnotherUsdRigSaysWhich()
        {
            var (rigexec, sidecar) = Pair("other", battery.rigexec, Restamp(File.ReadAllBytes(battery.sidecar), AnotherCommit));
            var player = Player("other", rigexec, sidecar);
            Assert.That(player.IsOpen, Is.False);
            Assert.That(player.Problem, Is.EqualTo(Expected("other", "usdRig 0123456")));
        }

        [Test]
        public void APlayerGivenAnOlderRigexecSaysItsFormat()
        {
            string older = Older(".rigexec");
            // The .rigmesh is this usdRig's, so the refusal is the .rigexec's own: the library names its format.
            var (rigexec, sidecar) = Pair("oldformat", older, File.ReadAllBytes(battery.sidecar));
            var refused = Assert.Throws<RigFilesException>(() => new NativeRig(rigexec));
            Assert.That(refused.Message, Does.Match(@"^oldformat was made with an older usdRig \(\.rigexec format \d+\); "
                                                    + Regex.Escape($"this package plays {RigBuild.Describe()}. Make its .rigexec and .rigmesh again with this usdRig.")));
            var player = Player("oldformat", rigexec, sidecar);
            Assert.That(player.IsOpen, Is.False);
            var format = Regex.Match(player.Problem ?? "", @"\.rigexec format (\d+)\)");
            Assert.That(format.Success, player.Problem);
            Assert.That(int.Parse(format.Groups[1].Value), Is.LessThan(RigBuild.RigexecFormat));
        }

        [Test]
        public void AnOlderExportImportsWithoutItsControlsAndSaysWhy()
        {
            string rigexec = Older(".rigexec"), sidecar = Older(".rigmesh");
            AssetDatabase.CreateFolder("Assets", OlderFolder.Substring("Assets/".Length));
            File.Copy(sidecar, Path.Combine(OlderFolder, "older.rigmesh"));
            File.Copy(rigexec, Path.Combine(OlderFolder, "older.rigexec"));
            AssetDatabase.Refresh();
            string asset = OlderFolder + "/older.rigexec";
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
            Assert.That(root, Is.Not.Null, "the character imports, to say what is wrong with it");
            var player = root.GetComponent<RigExecPlayer>();
            Assert.That(player.asset.problem, Does.StartWith("older was made with an older usdRig"));
            Assert.That(player.asset.problem, Does.EndWith("Make its .rigexec and .rigmesh again with this usdRig."));
            Assert.That(root.transform.Find(RigControls.RootName), Is.Null, "no controls for a rig that cannot play");
            var placed = (GameObject)PrefabUtility.InstantiatePrefab(root);
            made.Add(placed);
            var placedPlayer = placed.GetComponent<RigExecPlayer>();
            Assert.That(placedPlayer.IsOpen, Is.False);
            Assert.That(placedPlayer.Problem, Is.EqualTo(player.asset.problem));
        }

        [Test]
        public void AnOpenThatFailsLeavesThePlayerClosedWithTheReasonAndTheNextOpenWorks()
        {
            // The rig opens and the first meshes are drawn, then a mesh does not have the rig's point count.
            var good = File.ReadAllBytes(battery.sidecar);
            var (rigexec, broken) = Pair("mismatch", battery.rigexec, Rewrite(good, file =>
            {
                var meshes = new List<RigMeshEntry>(file.meshes);
                var extra = JsonUtility.FromJson<RigMeshEntry>(JsonUtility.ToJson(meshes[0]));
                extra.pointCount++;
                meshes.Add(extra);
                file.meshes = meshes.ToArray();
            }));
            var go = new GameObject("mismatch");
            made.Add(go);
            var player = go.AddComponent<RigExecPlayer>();
            player.rigexecPath = rigexec;
            player.sidecarPath = broken;
            var failed = Assert.Throws<InvalidDataException>(() => player.Open());
            Assert.That(player.IsOpen, Is.False);
            Assert.That(player.Rig, Is.Null);
            Assert.That(player.Meshes.Count, Is.EqualTo(0));
            Assert.That(player.transform.childCount, Is.EqualTo(0), "nothing left drawn");
            Assert.That(player.Problem, Does.Contain(failed.Message));
            player.sidecarPath = battery.sidecar;
            player.Open();
            Assert.That(player.IsOpen);
            Assert.That(player.Problem, Is.Null);
            Assert.That(player.transform.childCount, Is.EqualTo(player.Meshes.Count));
            Assert.That(player.Meshes.Count, Is.GreaterThan(0));
        }

        static RigFilesException Refused(byte[] data)
        {
            var refused = Assert.Throws<RigFilesException>(() => RigMeshFile.Read(data, "hero"));
            Assert.That(refused.Message, Does.StartWith("hero: "));
            Assert.That(refused.Message, Does.Contain("the file is cut short or not a .rigmesh of this version"));
            TestContext.Out.WriteLine(refused.Message);
            return refused;
        }

        static byte[] First(byte[] data, int count)
        {
            var part = new byte[count];
            Array.Copy(data, part, count);
            return part;
        }

        [Test]
        public void ARigmeshCutShortIsRefusedInWords()
        {
            var good = File.ReadAllBytes(battery.sidecar);
            int header = BitConverter.ToInt32(good, 8);
            StringAssert.Contains("this file has 10", Refused(First(good, 10)).Message);
            StringAssert.Contains($"the header should be {header} bytes and {header / 2} are there", Refused(First(good, 16 + header / 2)).Message);
            int half = (good.Length - 16 - header) / 2;   // of the arrays: the header alone can be most of the file
            StringAssert.Contains($"{half} bytes follow the header", Refused(First(good, 16 + header + half)).Message);
            // The last block, by its last byte.
            var file = RigMeshFile.Read(good, "hero");
            long end = 0;
            foreach (var mesh in file.meshes)
            {
                end = Math.Max(end, Math.Max(mesh.vertexPoint.offset + 4L * mesh.vertexPoint.count, mesh.uv.offset + 4L * mesh.uv.count));
                foreach (var sub in mesh.submeshes)
                    end = Math.Max(end, sub.offset + 4L * sub.count);
            }
            Assert.DoesNotThrow(() => RigMeshFile.Read(First(good, (int)(16 + header + end)), "hero"));
            Refused(First(good, (int)(16 + header + end - 1)));
            // A player says it as it says any refusal: closed, the reason kept, nothing thrown.
            var (rigexec, sidecar) = Pair("cut", battery.rigexec, First(good, 16 + header + half));
            var player = Player("cut", rigexec, sidecar);
            Assert.That(player.IsOpen, Is.False);
            StringAssert.Contains("cut short", player.Problem);
        }

        [Test]
        public void ARigmeshBlockOutsideTheFileIsRefusedByName()
        {
            var good = File.ReadAllBytes(battery.sidecar);
            foreach (long offset in new[] { good.Length, long.MaxValue, -8 })
            {
                string message = Refused(Rewrite(good, file => file.meshes[0].uv.offset = offset)).Message;
                StringAssert.Contains("'s uv should be", message);
                StringAssert.Contains($"at byte {offset} after the header", message);
            }
        }

        [Test]
        public void ARigmeshCountThatOverflowsIsRefused()
        {
            var good = File.ReadAllBytes(battery.sidecar);
            // Four times this is 4 in 32 bits, which would fit.
            StringAssert.Contains("submeshes[0] should be 1073741825 values (4294967300 bytes)",
                                  Refused(Rewrite(good, file => file.meshes[0].submeshes[0].count = 0x40000001)).Message);
            StringAssert.Contains("'s vertexPoint should be -1 values", Refused(Rewrite(good, file => file.meshes[0].vertexPoint.count = -1)).Message);
        }

        [Test]
        public void ACutShortRigmeshImportsWithoutControlsAndSaysWhy()
        {
            AssetDatabase.CreateFolder("Assets", OlderFolder.Substring("Assets/".Length));
            var good = File.ReadAllBytes(battery.sidecar);
            File.WriteAllBytes(Path.Combine(OlderFolder, "cut.rigmesh"), First(good, good.Length / 2));
            File.Copy(battery.rigexec, Path.Combine(OlderFolder, "cut.rigexec"));
            AssetDatabase.Refresh();
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(OlderFolder + "/cut.rigexec");
            Assert.That(root, Is.Not.Null, "the character imports, to say what is wrong with it");
            StringAssert.Contains("the file is cut short", root.GetComponent<RigExecPlayer>().asset.problem);
            Assert.That(root.transform.Find(RigControls.RootName), Is.Null);
        }

        // ---- helpers

        /// <summary>A .rigmesh with its header changed by `change`; the arrays are untouched.</summary>
        static byte[] Rewrite(byte[] data, Action<RigMeshFile> change)
        {
            int length = BitConverter.ToInt32(data, 8);
            var file = JsonUtility.FromJson<RigMeshFile>(Encoding.UTF8.GetString(data, 16, length));
            change(file);
            return WithHeader(data, JsonUtility.ToJson(file));
        }

        RigExecPlayer Player(string name, string rigexec, string sidecar)
        {
            var go = new GameObject(name);
            made.Add(go);
            var player = go.AddComponent<RigExecPlayer>();
            player.rigexecPath = rigexec;
            player.sidecarPath = sidecar;
            player.Open();
            return player;
        }

        /// <summary>`name`.rigexec copied from `rigexec`, and `name`.rigmesh holding `sidecar`, in the scratch folder.</summary>
        (string rigexec, string sidecar) Pair(string name, string rigexec, byte[] sidecar)
        {
            string toRig = Path.Combine(scratch, name + ".rigexec"), toMesh = Path.Combine(scratch, name + ".rigmesh");
            File.Copy(rigexec, toRig);
            File.WriteAllBytes(toMesh, sidecar);
            return (toRig, toMesh);
        }

        static string Older(string suffix)
        {
            string path = Path.Combine(DataFolder, "older", "older" + suffix);
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: this test needs a character exported with usdRig v0.2.0 (older.rigexec "
                              + "and older.rigmesh) in RigData/older");
            return path;
        }

        /// <summary>A .rigmesh with its header's madeWith.usdRig set to `commit`, or without madeWith (null). The
        /// arrays are placed from the end of the header, so a header of another length leaves them valid.</summary>
        static byte[] Restamp(byte[] data, string commit)
        {
            int length = BitConverter.ToInt32(data, 8);
            string header = Encoding.UTF8.GetString(data, 16, length).TrimEnd(' ');
            header = Regex.Replace(header, @",""madeWith"":\{[^}]*\}", "");
            if (commit != null)
                header = header.Substring(0, header.Length - 1) + $",\"madeWith\":{{\"usdRig\":\"{commit}\"}}}}";
            return WithHeader(data, header);
        }

        static byte[] WithHeader(byte[] data, string header)
        {
            int length = BitConverter.ToInt32(data, 8);
            var bytes = new List<byte>(Encoding.UTF8.GetBytes(header));
            while (bytes.Count % 8 != 0)
                bytes.Add((byte)' ');
            var output = new byte[16 + bytes.Count + data.Length - 16 - length];
            Array.Copy(data, 0, output, 0, 8);
            Array.Copy(BitConverter.GetBytes(bytes.Count), 0, output, 8, 4);
            bytes.CopyTo(output, 16);
            Array.Copy(data, 16 + length, output, 16 + bytes.Count, data.Length - 16 - length);
            return output;
        }
    }
}
