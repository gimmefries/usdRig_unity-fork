// Where the tests' reference data is, and what a test does when it is not there.
//
// Most of these tests compare the package against data made outside Unity, by the tool chain the
// package came from: a character exported with a pose battery (battery.json: for each pose the rig
// evaluator's posed points and control frames, and the character imported under Assets/RigTest), the
// motion tables, Python bakes of a Kimodo walk for the agreement test, and an export from usdRig
// v0.2.0 for the refusals. The folder is the one RIGEXEC_TEST_DATA names, else RigData in the Unity
// project. A test whose data is not there is ignored, saying what it needs, rather than failed.
//
// The motion tables are also found beside the package in the plugin repository (MotionTables), so
// the tests of the tables' options run from there with no other data.

using System;
using System.IO;
using NUnit.Framework;

namespace RigExec.Tests
{
    internal static class RigTestData
    {
        public static string Folder
        {
            get
            {
                var named = Environment.GetEnvironmentVariable("RIGEXEC_TEST_DATA");
                return string.IsNullOrEmpty(named) ? Path.Combine(Directory.GetCurrentDirectory(), "RigData") : named;
            }
        }

        /// <summary>The data file `name` (a path under Folder); the calling test is ignored when it is not there.</summary>
        public static string Need(string name, string what = null)
        {
            string path = Path.Combine(Folder, name);
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: this test needs {what ?? "reference data made outside Unity (a character exported with its pose battery)"}; " +
                              "RIGEXEC_TEST_DATA names the folder that holds it");
            return path;
        }

        /// <summary>A motion table: from Folder, else from the plugin repository's MotionTables beside the package;
        /// the calling test is ignored when neither has it.</summary>
        public static string Table(string name)
        {
            string path = Path.Combine(Folder, name);
            if (File.Exists(path))
                return path;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(RigExecPlayer).Assembly);
            if (package != null)
            {
                string beside = Path.GetFullPath(Path.Combine(package.resolvedPath, "..", "..", "MotionTables", name));
                if (File.Exists(beside))
                    return beside;
            }
            return Need(name, "the motion table " + name);
        }
    }
}
