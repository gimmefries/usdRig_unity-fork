// What the native library was built against, asked of the library itself (rxc_usdrig_commit,
// rxc_rigexec_format), and whether a character's files can be played with it.
//
// A .rigexec plays only with the usdRig format it was baked for, and a .rigmesh says which usdRig
// commit made its rig files (madeWith.usdRig, written by whatever made them: prepare_rig.py, or another
// exporter). Files this library cannot play are refused with one plain sentence: made with another
// (older) usdRig, make its .rigexec and .rigmesh again with this one.
// Nothing is opened in the native library for a .rigmesh that is refused, and a .rigexec of another
// format is named as such rather than as broken.

using System;
using System.Text.RegularExpressions;

namespace RigExec
{
    /// <summary>The usdRig the loaded rigexec_c library was built against.</summary>
    public static class RigBuild
    {
        static bool asked;
        static string commit = "unknown";
        static int format;
        static string library = "";

        /// <summary>The usdRig commit (the full hash), or "unknown" when the library was built from sources that
        /// were not a git checkout, or predates the query.</summary>
        public static string UsdRigCommit { get { Ask(); return commit; } }

        /// <summary>The .rigexec format version the library plays; 0 when the library predates the query.</summary>
        public static int RigexecFormat { get { Ask(); return format; } }

        /// <summary>The library's own version line (rxc_version), "" when the library cannot be loaded.</summary>
        public static string Library { get { Ask(); return library; } }

        /// <summary>The commit's first seven characters, as git shows it.</summary>
        public static string ShortCommit => Short(UsdRigCommit);

        /// <summary>"usdRig d9d84d0, .rigexec format 80", for an inspector or a message.</summary>
        public static string Describe()
        {
            Ask();
            if (library.Length == 0)
                return "rigexec_c is not loaded";
            return format > 0 ? $"usdRig {Short(commit)}, .rigexec format {format}" : $"usdRig {Short(commit)}";
        }

        internal static string Short(string hash) => hash == null ? "" : hash.Length > 7 && hash != "unknown" ? hash.Substring(0, 7) : hash;

        static void Ask()
        {
            if (asked)
                return;
            asked = true;
            try
            {
                library = Native.Text(Native.rxc_version());
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException)
            {
                return;
            }
            try
            {
                commit = Native.Text(Native.rxc_usdrig_commit());
                format = Native.rxc_rigexec_format();
            }
            catch (EntryPointNotFoundException)
            {
                // A library built before it could say: the commit from its version line, the format unknown.
                var found = Regex.Match(library, @"\(usdRig ([0-9a-f]{7,40})\)");
                commit = found.Success ? found.Groups[1].Value : "unknown";
                format = 0;
            }
        }
    }

    /// <summary>A character's files that this package cannot play (made with another usdRig, or a damaged .rigmesh); the
    /// message says what to do.</summary>
    public sealed class RigFilesException : InvalidOperationException
    {
        public RigFilesException(string message) : base(message) { }
    }

    /// <summary>Whether a character's .rigexec and .rigmesh can be played with the loaded library.</summary>
    public static class RigFiles
    {
        /// <summary>What every refusal of older or other files ends with, whatever tool made them.</summary>
        public const string MakeAgain = "Make its .rigexec and .rigmesh again with this usdRig.";

        static readonly Regex FormatRefusal = new Regex(@"unsupported \.rigexec format version (\d+)");

        /// <summary>Why a .rigmesh's rig files cannot be played with this library (they were made with another usdRig
        /// commit, or the .rigmesh names none, as every export from before the files said); null when they can. A
        /// library that does not know its own commit checks only that the .rigmesh names one.</summary>
        public static string SidecarProblem(RigMeshFile sidecar, string name)
        {
            string made = sidecar?.madeWith?.usdRig;
            if (string.IsNullOrEmpty(made))
                return $"{name} was made with an older usdRig (its .rigmesh does not say which); this package plays "
                     + $"{RigBuild.Describe()}. {MakeAgain}";
            string ours = RigBuild.UsdRigCommit;
            if (ours == "unknown" || SameCommit(made, ours))
                return null;
            return $"{name} was made with usdRig {RigBuild.Short(made)}; this package plays {RigBuild.Describe()}. {MakeAgain}";
        }

        /// <summary>The plain sentence for a .rigexec the library would not open because of its format (from the
        /// library's own reason); null when the reason is something else (a damaged file, say).</summary>
        public static string FormatProblem(string reason, string name)
        {
            if (reason == null)
                return null;
            var found = FormatRefusal.Match(reason);
            if (found.Success)
            {
                int theirs = int.Parse(found.Groups[1].Value);
                int ours = RigBuild.RigexecFormat;
                if (ours > 0 && theirs > ours)
                    return $"{name} was made with a newer usdRig (.rigexec format {theirs}); this package plays "
                         + $"{RigBuild.Describe()}. Build the package's native library against that usdRig, or "
                         + "make its .rigexec and .rigmesh again with this one.";
                return $"{name} was made with an older usdRig (.rigexec format {theirs}); this package plays "
                     + $"{RigBuild.Describe()}. {MakeAgain}";
            }
            if (reason.Contains("old REXB container"))
                return $"{name} was made with an older usdRig (an older .rigexec container); this package plays "
                     + $"{RigBuild.Describe()}. {MakeAgain}";
            return null;
        }

        /// <summary>Throws RigFilesException when SidecarProblem finds one.</summary>
        public static void Require(RigMeshFile sidecar, string name)
        {
            string problem = SidecarProblem(sidecar, name);
            if (problem != null)
                throw new RigFilesException(problem);
        }

        /// <summary>Two commits are the same when one is a prefix of the other, seven characters or more.</summary>
        public static bool SameCommit(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return false;
            int n = Math.Min(a.Length, b.Length);
            return n >= 7 && string.CompareOrdinal(a, 0, b, 0, n) == 0;
        }
    }
}
