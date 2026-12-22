// Bakes a motion clip from another skeleton onto a character's controls: an AnimationClip that keys
// the control Transforms and channel fields at the source's frame rate, one key per source frame,
// which opens in the Animation window and can be edited like any other.
//
//   Assets > RigExec > Bake Motion onto Character...   with a motion selected in the Project window
//   Tools > RigExec > Bake Motion Clip...
//
// The motion is a Unity Humanoid clip (RigHumanoidSource), or a file of a kind another package reads: a
// RigMotionReader, registered with RigMotionBake.Register, turns its files into a RigMotionClip on its
// table's skeleton, and the window, the menu, Bake and BakeToAsset take them (docs/api.md).
//
// The window takes the motion, the character (a scene instance of an imported .rigexec), the motion
// table for the source rig and the character's template (MotionTables/), where the travel goes, how
// many solving sweeps to make, and where to write the clip. The solving is RigMotionMap's; here the
// solved channels become curves through each control's own conversion (RigControl.Local), so a key
// holds exactly what the rig was given. Held channels (an IK/FK switch, autoClav) are keyed too, so
// the clip says what it relies on.
//
// With the travel in place, the root's motion is written as the generic root motion curves
// (MotionT, MotionQ) that an Animator applies to the character when it applies root motion.
//
// The table's choices (its option groups, e.g. how the clavicles follow) are made as the Python bake makes
// them (RigMotionTable.WithOptions), and a saved clip records what it was baked with in its importer's
// userData, in the shape of the Python clip file's "options" (RigMotionRecord; ReadRecord). A package whose
// importer keeps such a record elsewhere registers a way to read it (RegisterRecordReader).
//
// The tests' RigExecBatch.Motion runs the same in batch mode and plays each clip back to check it.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace RigExec.Editor
{
    /// <summary>A kind of motion the bake reads. Unity Humanoid clips are one, built in; a package that reads another
    /// skeleton's motion files registers its own (RigMotionBake.Register, from an [InitializeOnLoad] class), and the
    /// bake window, its menu, RigMotionBake.Bake and BakeToAsset take them (docs/api.md).</summary>
    public abstract class RigMotionReader
    {
        /// <summary>The motion table format it reads (a table's "format"); a table of another format is refused.</summary>
        public abstract string Format { get; }

        /// <summary>What it takes, in a few words for the bake window ("a Unity Humanoid clip").</summary>
        public abstract string Takes { get; }

        /// <summary>Whether `motion` (a project asset) is one it reads.</summary>
        public abstract bool Accepts(UnityEngine.Object motion);

        /// <summary>An AssetDatabase search that finds its tables, the window's first guess; null for none.</summary>
        public virtual string TableSearch => null;

        /// <summary>The motion in rig space on `table`'s skeleton (RigMotionClip.FromFrames), for `character` (a scene
        /// instance with its controls). The table's options are applied already.</summary>
        public abstract RigMotionClip Read(GameObject character, UnityEngine.Object motion, RigMotionTable table,
                                           RigRootMotion rootMotion);
    }

    sealed class RigHumanoidReader : RigMotionReader
    {
        public override string Format => "unity-humanoid";
        public override string Takes => "a Unity Humanoid clip";
        public override bool Accepts(UnityEngine.Object motion) => motion is AnimationClip clip && clip.humanMotion;
        public override string TableSearch => "t:TextAsset humanoid_proxy";

        public override RigMotionClip Read(GameObject character, UnityEngine.Object motion, RigMotionTable table, RigRootMotion rootMotion) =>
            RigHumanoidSource.Read(character, (AnimationClip)motion, table, rootMotion);
    }

    public static class RigMotionBake
    {
        public sealed class Result
        {
            public AnimationClip clip;
            public RigMotionClip source;
            public RigMotionMap map;
            public readonly List<double[]> channels = new List<double[]>();    // per frame: 9 per solved control
            public readonly List<double[]> targets = new List<double[]>();     // per frame: 3 per bone
            public readonly List<double[]> rotationTargets = new List<double[]>();   // per frame: w, x, y, z per bone
            public double seconds;
            public int executes;
            public RigMotionRecord record;      // what it was baked with (Save writes it beside the clip)
        }

        static readonly List<RigMotionReader> readers = new List<RigMotionReader> { new RigHumanoidReader() };
        static readonly List<Func<string, RigMotionRecord>> recordReaders = new List<Func<string, RigMotionRecord>>();

        /// <summary>Adds a kind of motion the bake reads; one of the same type registered already is replaced.</summary>
        public static void Register(RigMotionReader reader)
        {
            if (reader == null)
                throw new ArgumentNullException(nameof(reader));
            readers.RemoveAll(r => r.GetType() == reader.GetType());
            readers.Add(reader);
        }

        /// <summary>The kinds of motion the bake reads, the built-in Humanoid reader first.</summary>
        public static IReadOnlyList<RigMotionReader> Readers => readers;

        /// <summary>The reader that takes `motion`, or null.</summary>
        public static RigMotionReader ReaderFor(UnityEngine.Object motion) => motion == null ? null : readers.Find(r => r.Accepts(motion));

        /// <summary>Adds a way to read what a clip was baked with, for a package whose importer keeps the record in its
        /// own sub-asset: given the clip's asset path, its record, or null when the clip is not one of its own.
        /// ReadRecord asks these first.</summary>
        public static void RegisterRecordReader(Func<string, RigMotionRecord> read)
        {
            if (read == null)
                throw new ArgumentNullException(nameof(read));
            if (!recordReaders.Contains(read))
                recordReaders.Add(read);
        }

        /// <summary>Solve `motion` (a project asset a reader takes: ReaderFor) on `character` (a scene instance with its
        /// controls) and make the clip; nothing is written to the project. `sweeps` passes over the table's stages per
        /// frame; `pinFeet` (on by default) holds planted feet where they land, from the motion's contact flags or its
        /// feet's height and speed; `levelGaze` (0 to 1, 0 by default) takes out that share of the clip's average face
        /// pitch; `options`: the table's options to take (RigMotionTable.WithOptions), a group's default where none is
        /// named.</summary>
        public static Result Bake(GameObject character, UnityEngine.Object motion, string tableJson, RigRootMotion rootMotion,
                                  int sweeps = 3, bool pinFeet = true, double levelGaze = 0, IEnumerable<string> options = null)
        {
            var reader = ReaderFor(motion);
            if (reader == null)
                throw new ArgumentException($"no motion reader takes {(motion == null ? "nothing" : AssetDatabase.GetAssetPath(motion))}");
            var table = RigMotionTable.FromJson(tableJson).WithOptions(options);
            if (table.format != reader.Format)
                throw new ArgumentException($"the table reads {table.format} motion; {motion.name} needs a {reader.Format} table");
            return Bake(character, reader.Read(character, motion, table, rootMotion), rootMotion, motion.name, sweeps, pinFeet, levelGaze);
        }

        /// <summary>Solve a source clip already read (RigMotionClip) on `character` and make the clip named `name`. The
        /// clip's table is taken as it is: its options applied already (WithOptions), or the table's defaults.</summary>
        public static Result Bake(GameObject character, RigMotionClip source, RigRootMotion rootMotion, string name, int sweeps = 3,
                                  bool pinFeet = true, double levelGaze = 0)
        {
            var player = character.GetComponent<RigExecPlayer>();
            if (player == null)
                throw new ArgumentException($"{character.name} is not a character (no RigExecPlayer)");
            var root = character.transform.Find(RigControls.RootName);
            if (root == null)
                throw new ArgumentException($"{character.name} has no {RigControls.RootName}");
            var table = source.table;
            var result = new Result { source = source };
            var started = Stopwatch.StartNew();
            using (var rig = player.asset != null
                       ? new NativeRig(player.asset.rigexec, player.asset.name, true)
                       : new NativeRig(player.rigexecPath, true))
            {
                var map = result.map = new RigMotionMap(rig, root, table) { PinFeet = pinFeet, LevelGaze = levelGaze };
                map.Prepare(result.source);
                for (int f = 0; f < result.source.frames; f++)
                {
                    // The first frame starts from rest, so it is given more sweeps.
                    map.Solve(f, f == 0 ? sweeps + 3 : sweeps);
                    var values = new double[RigControl.Slots * map.Controls.Count];
                    for (int k = 0; k < map.Controls.Count; k++)
                        Array.Copy(map.Controls[k].channels, 0, values, RigControl.Slots * k, RigControl.Slots);
                    result.channels.Add(values);
                    result.targets.Add((double[])map.TargetPosition.Clone());
                    var rotations = new double[4 * map.BoneCount];
                    for (int b = 0; b < map.BoneCount; b++)
                    {
                        var q = map.TargetRotation[b];
                        rotations[4 * b] = q.w;
                        rotations[4 * b + 1] = q.x;
                        rotations[4 * b + 2] = q.y;
                        rotations[4 * b + 3] = q.z;
                    }
                    result.rotationTargets.Add(rotations);
                }
                result.executes = map.Executes;
            }
            result.seconds = started.Elapsed.TotalSeconds;
            result.clip = Clip(character, result, rootMotion, name);
            if ((table.applied == null || table.applied.Length == 0) && table.groups != null && table.groups.Length > 0)
                throw new ArgumentException("the clip's table has choices and none applied: read it with RigMotionTable.WithOptions");
            result.record = new RigMotionRecord
            {
                table = "", rootMotion = rootMotion == RigRootMotion.InPlace ? "inplace" : "travel", pinFeet = pinFeet,
                levelGaze = levelGaze, sweeps = sweeps,
                // As the Python clip records them: the table's applied choices, or its defaults (an empty "applied", as
                // JsonUtility reads a table without one, is the defaults too: they are empty only when it has none).
                tableOptions = table.applied != null && table.applied.Length > 0 ? table.applied : table.Chosen(null),
                name = name, frames = result.source.frames, frameRate = result.source.frameRate,
                scale = result.map.Scale, travelScale = result.map.TravelScale,
            };
            return result;
        }

        static AnimationClip Clip(GameObject character, Result result, RigRootMotion rootMotion, string name)
        {
            var source = result.source;
            float rate = (float)source.frameRate;
            int frames = result.channels.Count;
            var clip = new AnimationClip { name = name, frameRate = rate };
            var nine = new double[RigControl.Slots];
            var map = result.map;
            for (int k = 0; k < map.Controls.Count; k++)
            {
                var solved = map.Controls[k];
                string path = AnimationUtility.CalculateTransformPath(solved.control.transform, character.transform);
                int at = RigControl.Slots * k;
                RigClipCurves.Control(clip, path, solved.control, frames, rate, f =>
                {
                    Array.Copy(result.channels[f], at, nine, 0, RigControl.Slots);
                    return nine;
                }, solved.moves, solved.turns);
            }
            foreach (var hold in map.Holds)
                RigClipCurves.Hold(clip, AnimationUtility.CalculateTransformPath(hold.field.transform, character.transform),
                                   hold.value, frames, rate);
            if (rootMotion == RigRootMotion.InPlace)
            {
                RootCurves(result, out var x, out var z, out var turn);
                RigClipCurves.Root(clip, x, z, turn, rate);
            }
            clip.EnsureQuaternionContinuity();
            return clip;
        }

        /// <summary>The travel taken out of the pose, as the clip's root curves (and the Python clip file's "root"): per frame
        /// the root's place on the floor from the first frame, scaled by the map's TravelScale, and its turn about the
        /// vertical (degrees).</summary>
        public static void RootCurves(Result result, out double[] x, out double[] z, out double[] turn)
        {
            var source = result.source;
            double scale = result.map.TravelScale;
            int frames = result.channels.Count;
            x = new double[frames];
            z = new double[frames];
            turn = new double[frames];
            for (int f = 0; f < frames; f++)
            {
                x[f] = scale * (source.root[3 * f] - source.root[0]);
                z[f] = scale * (source.root[3 * f + 1] - source.root[1]);
                turn[f] = source.root[3 * f + 2];
            }
        }

        /// <summary>Bake `motion` and save the clip at `clipPath` (an asset path); returns the saved clip. `tableName` is
        /// kept in the clip's record.</summary>
        public static AnimationClip BakeToAsset(GameObject character, UnityEngine.Object motion, string tableJson, RigRootMotion rootMotion,
                                                int sweeps, string clipPath, out Result result, bool pinFeet = true, double levelGaze = 0,
                                                IEnumerable<string> options = null, string tableName = "")
        {
            result = Bake(character, motion, tableJson, rootMotion, sweeps, pinFeet, levelGaze, options);
            result.record.table = tableName ?? "";
            return Save(character, AssetDatabase.GetAssetPath(motion), result, clipPath);
        }

        /// <summary>Solve a Unity Humanoid clip on `character`, played on its proxy skeleton with its Avatar
        /// (RigHumanoidSource), with a unity-humanoid table (MotionTables/humanoid_proxy.json for the Biped).</summary>
        public static Result BakeHumanoid(GameObject character, AnimationClip humanoid, string tableJson,
                                          RigRootMotion rootMotion = RigRootMotion.InPlace, int sweeps = 3, bool pinFeet = true,
                                          double levelGaze = 0, IEnumerable<string> options = null)
        {
            var source = RigHumanoidSource.Read(character, humanoid, RigMotionTable.FromJson(tableJson).WithOptions(options), rootMotion);
            return Bake(character, source, rootMotion, humanoid.name, sweeps, pinFeet, levelGaze);
        }

        public static AnimationClip BakeHumanoidToAsset(GameObject character, AnimationClip humanoid, string tableJson,
                                                        RigRootMotion rootMotion, int sweeps, string clipPath, out Result result,
                                                        bool pinFeet = true, double levelGaze = 0,
                                                        IEnumerable<string> options = null, string tableName = "")
        {
            result = BakeHumanoid(character, humanoid, tableJson, rootMotion, sweeps, pinFeet, levelGaze, options);
            result.record.table = tableName ?? "";
            return Save(character, AssetDatabase.GetAssetPath(humanoid), result, clipPath);
        }

        /// <summary>Save a bake's clip at `clipPath` (an asset path) with its record in the clip's importer userData,
        /// `from` (the motion's file) as the record's source; returns the saved clip.</summary>
        public static AnimationClip Save(GameObject character, string from, Result result, string clipPath)
        {
            AssetDatabase.DeleteAsset(clipPath);
            AssetDatabase.CreateAsset(result.clip, clipPath);
            AssetDatabase.SaveAssets();
            // What it was baked with, kept with the clip (its .meta), as the Python clip file's "options".
            var importer = AssetImporter.GetAtPath(clipPath);
            result.record.source = Path.GetFileName(from);
            importer.userData = JsonUtility.ToJson(result.record);
            importer.SaveAndReimport();
            UnityEngine.Debug.Log($"motion: {from} onto {character.name}: {result.channels.Count} frames, " +
                                  $"{result.map.Controls.Count} controls, {result.executes} executes in {result.seconds:F1} s -> {clipPath}");
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
        }

        /// <summary>What a clip was baked with: what a registered record reader gives (RegisterRecordReader), else for a
        /// clip saved by a bake its importer's userData; null for a clip that records nothing. A record without
        /// "tableOptions" (written before they were recorded) gives null tableOptions, which RigMotionTable.Recorded
        /// reads as each group's "before".</summary>
        public static RigMotionRecord ReadRecord(AnimationClip clip)
        {
            string path = AssetDatabase.GetAssetPath(clip);
            if (string.IsNullOrEmpty(path))
                return null;
            foreach (var read in recordReaders)
            {
                var record = read(path);
                if (record != null)
                    return record;
            }
            var importer = AssetImporter.GetAtPath(path);
            return importer != null ? RigMotionRecord.FromJson(importer.userData) : null;
        }

        [MenuItem("Assets/RigExec/Bake Motion onto Character...", false, 2000)]
        static void BakeSelected() => RigMotionBakeWindow.Open(Selection.activeObject);

        [MenuItem("Assets/RigExec/Bake Motion onto Character...", true)]
        static bool CanBakeSelected() => ReaderFor(Selection.activeObject) != null;

        [MenuItem("Tools/RigExec/Bake Motion Clip...")]
        static void OpenWindow() => RigMotionBakeWindow.Open(Selection.activeObject);
    }

    /// <summary>The bake command's window: the clip, the character, the table and the choices, each a field.</summary>
    public sealed class RigMotionBakeWindow : EditorWindow
    {
        [SerializeField] UnityEngine.Object motion;     // what a reader takes: a Humanoid AnimationClip, or another kind's file
        [SerializeField] GameObject character;
        [SerializeField] TextAsset table;
        [SerializeField] RigRootMotion rootMotion = RigRootMotion.InPlace;
        [SerializeField] int sweeps = 3;
        [SerializeField] bool pinFeet = true;
        [SerializeField] float levelGaze;
        [SerializeField] string clipPath = "";
        [SerializeField] List<string> choices = new List<string>();     // the option taken in each of the table's groups
        [SerializeField] TextAsset choicesOf;                           // the table they were made for

        public static void Open(UnityEngine.Object selected)
        {
            var window = GetWindow<RigMotionBakeWindow>(true, "Bake Motion Clip");
            if (RigMotionBake.ReaderFor(selected) != null)
                window.motion = selected;
            if (window.character == null)
            {
                var players = UnityEngine.Object.FindObjectsByType<RigExecPlayer>(FindObjectsSortMode.None);
                if (Selection.activeGameObject != null && Selection.activeGameObject.GetComponent<RigExecPlayer>() != null)
                    window.character = Selection.activeGameObject;
                else if (players.Length == 1)
                    window.character = players[0].gameObject;
            }
            window.SuggestTable();
            window.SuggestPath();
            window.minSize = new Vector2(420, 230);
        }

        // A table of the format the motion's reader reads, found by the reader's search.
        void SuggestTable()
        {
            var reader = RigMotionBake.ReaderFor(motion);
            if (reader == null)
                return;
            string format = $"\"{reader.Format}\"";
            if (table != null && table.text.Contains(format) || reader.TableSearch == null)
                return;
            foreach (var guid in AssetDatabase.FindAssets(reader.TableSearch))
            {
                var found = AssetDatabase.LoadAssetAtPath<TextAsset>(AssetDatabase.GUIDToAssetPath(guid));
                if (found != null && found.text.Contains(format))
                {
                    table = found;
                    break;
                }
            }
        }

        // One popup per group of the table's options (the clavicles, say), its default taken until another is picked.
        // Returns why the table's choices cannot be read, or null.
        string Choices()
        {
            if (table == null)
                return null;
            RigMotionTable read;
            try
            {
                read = RigMotionTable.FromJson(table.text);
            }
            catch (Exception error)
            {
                return $"{table.name}: {error.Message}";
            }
            if (choicesOf != table)
            {
                choicesOf = table;
                choices = new List<string>(read.Chosen(null));
            }
            var options = read.options ?? Array.Empty<RigMotionOption>();
            foreach (var group in read.groups ?? Array.Empty<RigMotionGroup>())
            {
                var ofGroup = Array.FindAll(options, o => o.group == group.name);
                if (ofGroup.Length == 0)
                    continue;
                int current = Array.FindIndex(ofGroup, o => choices.Contains(o.name));
                if (current < 0)
                    current = Math.Max(0, Array.FindIndex(ofGroup, o => o.@default));
                var labels = Array.ConvertAll(ofGroup, o => new GUIContent(string.IsNullOrEmpty(o.label) ? o.name : o.label, o.about));
                int picked = EditorGUILayout.Popup(new GUIContent(string.IsNullOrEmpty(group.label) ? group.name : group.label, group.about),
                                                   current, labels);
                foreach (var option in ofGroup)
                    choices.Remove(option.name);
                choices.Add(ofGroup[picked].name);
            }
            return null;
        }

        void SuggestPath()
        {
            if (motion == null)
                return;
            string folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(motion)).Replace('\\', '/');
            clipPath = $"{folder}/{motion.name}{(character != null ? "_" + character.name : "")}.anim";
        }

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            var picked = EditorGUILayout.ObjectField(new GUIContent("Motion", $"{Takes()} in the project"),
                                                     motion, typeof(UnityEngine.Object), false);
            if (picked != motion && (picked == null || RigMotionBake.ReaderFor(picked) != null))
            {
                motion = picked;
                SuggestTable();
            }
            character = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Character", "A scene instance of an imported .rigexec"),
                                                                character, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
                SuggestPath();
            table = (TextAsset)EditorGUILayout.ObjectField(new GUIContent("Motion table", "The source rig onto the character's template (MotionTables/ for the Biped)"),
                                                           table, typeof(TextAsset), false);
            var read = Choices();
            rootMotion = (RigRootMotion)EditorGUILayout.EnumPopup(new GUIContent("Travel", "Travel: baked into the body. InPlace: root motion curves"),
                                                                  rootMotion);
            sweeps = EditorGUILayout.IntSlider(new GUIContent("Sweeps", "Passes over the solving stages per frame"), sweeps, 1, 8);
            pinFeet = EditorGUILayout.Toggle(new GUIContent("Pin feet", "Hold planted feet where they land (the clip's contact " +
                                             "flags; for a Humanoid clip, found from the feet's height and speed)"),
                                             pinFeet);
            levelGaze = EditorGUILayout.Slider(new GUIContent("Level gaze", "The share of the clip's average face pitch to take out " +
                                               "(its nods and looks stay)"), levelGaze, 0, 1);
            clipPath = EditorGUILayout.TextField("Clip", clipPath);
            bool ready = motion != null && character != null && character.GetComponent<RigExecPlayer>() != null && table != null &&
                         clipPath.StartsWith("Assets/") && clipPath.EndsWith(".anim");
            using (new EditorGUI.DisabledScope(!ready))
                if (GUILayout.Button("Bake"))
                {
                    string tableName = Path.GetFileName(AssetDatabase.GetAssetPath(table));
                    var clip = RigMotionBake.BakeToAsset(character, motion, table.text, rootMotion, sweeps, clipPath, out _, pinFeet,
                                                         levelGaze, choices, tableName);
                    EditorGUIUtility.PingObject(clip);
                }
            if (read != null)
                EditorGUILayout.HelpBox(read, MessageType.Warning);
            if (!ready)
                EditorGUILayout.HelpBox($"Needs {Takes()}, a character in the scene with its controls, a motion table and a clip path " +
                                        "under Assets/ ending .anim.", MessageType.Info);
        }

        // What the readers take, as one phrase: "a Unity Humanoid clip, or ...".
        static string Takes()
        {
            var takes = new List<string>();
            foreach (var reader in RigMotionBake.Readers)
                takes.Add(reader.Takes);
            return string.Join(", or ", takes);
        }
    }
}
