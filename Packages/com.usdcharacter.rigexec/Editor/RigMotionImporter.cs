// Imports a motion clip file (.rigmotion) as an AnimationClip on a character's controls. The file holds a clip
// already solved for one character: per frame the values of its controls' channels, the channels held for the
// whole clip, and the travel taken out of the body as root curves (the format: docs, "The .rigmotion file").
// Nothing is solved here: the values become curves through each control's own conversion (RigClipCurves, as
// RigMotionBake's clips are made), so one Animator plays both kinds of clip.
//
// The character. A file named "<character>@<clip>.rigmotion" belongs to "<character>.rigexec" in the same folder
// (Unity's own model@clip convention); a file without "@" to the one .rigexec in its folder. The clip's curves
// are made from that character's imported prefab, so the import depends on the character's and is made again
// when the character is.
//
// Each clip is its own asset, so a clip added, changed or removed later imports, or goes, alone; the character
// is not imported again. The clip is the main object (drag it onto an Animator Controller); beside it is its
// record (RigMotionInfo), which the Inspector shows: the clip's name, where it came from, its frames and rate,
// the table's choices it was baked with and its calibration.
//
// Travel (the importer's setting, on by default): the clip's root curves become root motion (MotionT, MotionQ),
// so the character travels when its Animator applies root motion; off, the clip plays in place. A clip whose
// file carries its travel in the body (no root curves) travels whichever is chosen, and the import says so.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace RigExec.Editor
{
    [ScriptedImporter(1, "rigmotion")]
    public sealed class RigMotionImporter : ScriptedImporter
    {
        /// <summary>The format id a motion clip file carries, and an earlier id of the same format, read alike.</summary>
        public const string Format = "rigexec-motion", EarlierFormat = "autorig-motion";
        public const int Version = 1;

        [Tooltip("Travel: the clip's travel as root motion, applied when the character's Animator applies root motion. " +
                 "Off: the clip plays in place")]
        public bool travel = true;
        [Tooltip("Loop the clip (a walk or run cycle)")]
        public bool loop;

        public override void OnImportAsset(AssetImportContext ctx)
        {
            RigMotionFile file;
            try
            {
                file = RigMotionFile.FromJson(File.ReadAllText(ctx.assetPath), ctx.assetPath);
            }
            catch (Exception error)
            {
                ctx.LogImportError($"{ctx.assetPath}: {error.Message}");
                return;
            }
            string stem = Path.GetFileNameWithoutExtension(ctx.assetPath);
            int at = stem.IndexOf('@');
            string clipName = at >= 0 ? stem.Substring(at + 1) : stem;
            string rigexec = Character(ctx.assetPath, at >= 0 ? stem.Substring(0, at) : null, out string missing);
            if (rigexec == null)
            {
                ctx.LogImportError($"{ctx.assetPath}: {missing}");
                return;
            }
            ctx.DependsOnArtifact(rigexec);
            var character = AssetDatabase.LoadAssetAtPath<GameObject>(rigexec);
            if (character == null)
            {
                // Unity can import the clip before its character when both are due (the character changed, or the
                // project opened); it imports the clip again once the character is in. A warning, not an error: it goes
                // with that import.
                ctx.LogImportWarning($"{ctx.assetPath}: {rigexec} is not imported yet, so the clip is not made; it is made " +
                                     "when the character imports");
                return;
            }
            var info = ScriptableObject.CreateInstance<RigMotionInfo>();
            info.name = clipName + " (record)";
            info.character = rigexec;
            info.record = file.Record(clipName);
            info.travelDistance = file.travel != null ? file.travel.distance : 0;
            info.travelSpeed = file.travel != null ? file.travel.speed : 0;
            AnimationClip clip;
            try
            {
                clip = Make(character, file, clipName, travel, info, out var warnings);
                foreach (var warning in warnings)
                    ctx.LogImportWarning($"{ctx.assetPath}: {warning}");
            }
            catch (Exception error)
            {
                ctx.LogImportError($"{ctx.assetPath}: {error.Message}");
                return;
            }
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loop;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            ctx.AddObjectToAsset("clip", clip);
            ctx.AddObjectToAsset("record", info);
            ctx.SetMainObject(clip);
        }

        /// <summary>The character's .rigexec for the clip file at `path`: "<character>.rigexec" beside it when the name
        /// gives one, else the one .rigexec in its folder; null with the reason when there is none.</summary>
        public static string Character(string path, string named, out string missing)
        {
            string folder = Path.GetDirectoryName(path).Replace('\\', '/');
            missing = null;
            if (named != null)
            {
                string rigexec = $"{folder}/{named}.rigexec";
                if (File.Exists(rigexec))
                    return rigexec;
                missing = $"no {rigexec}: a clip named <character>@<clip>.rigmotion is played by <character>.rigexec beside it";
                return null;
            }
            var found = Directory.GetFiles(folder, "*.rigexec");
            if (found.Length == 1)
                return found[0].Replace('\\', '/');
            missing = found.Length == 0
                ? $"no .rigexec in {folder}: put the clip beside its character, named <character>@<clip>.rigmotion"
                : $"{found.Length} .rigexec files in {folder}: name the clip <character>@<clip>.rigmotion to say whose it is";
            return null;
        }

        /// <summary>The clip of `file` on `character` (an imported character, or a scene instance of one): curves bound
        /// from the character's root, as RigMotionBake binds them.</summary>
        public static AnimationClip Make(GameObject character, RigMotionFile file, string name, bool travel, RigMotionInfo info,
                                         out List<string> warnings)
        {
            warnings = new List<string>();
            var all = character.GetComponentsInChildren<RigControl>(true);
            if (all.Length == 0)
                throw new InvalidOperationException($"{character.name} has no controls (it imported without them: its Inspector says why)");
            var byPath = new Dictionary<string, RigControl>();
            var byName = new Dictionary<string, RigControl>();
            foreach (var control in all)
            {
                byPath[control.path] = control;
                byName[control.name] = control;
            }
            int frames = file.frames;
            float rate = (float)file.frameRate;
            var clip = new AnimationClip { name = name, frameRate = rate };
            var unknown = new List<string>();
            int made = 0;
            foreach (var entry in file.controls ?? Array.Empty<RigMotionFileControl>())
            {
                if (!(entry.path != null && byPath.TryGetValue(entry.path, out var control)) && !byName.TryGetValue(entry.name ?? "", out control))
                {
                    unknown.Add(entry.name);
                    continue;
                }
                int width = entry.attrs.Length;
                if (entry.values == null || entry.values.Length != frames * width)
                    throw new InvalidDataException($"{entry.name}: {entry.values?.Length ?? 0} values for {frames} frames of {width} channels");
                string path = AnimationUtility.CalculateTransformPath(control.transform, character.transform);
                var slot = new int[width];
                bool moves = false, turns = false, scales = false;
                for (int i = 0; i < width; i++)
                {
                    slot[i] = Array.IndexOf(RigControl.SlotAttrs, entry.attrs[i]);
                    moves |= slot[i] >= 0 && slot[i] < 3;
                    turns |= slot[i] >= 3 && slot[i] < 6;
                    scales |= slot[i] >= 6;
                    if (slot[i] < 0)
                    {
                        // A channel that is not a transform channel: its field, keyed once a frame.
                        string attr = entry.attrs[i].StartsWith("avars:") ? entry.attrs[i].Substring(6) : entry.attrs[i];
                        var field = control.transform.Find(attr);
                        if (field == null || field.GetComponent<RigChannelValue>() == null)
                        {
                            warnings.Add($"{entry.name} has no channel {attr}; its curve is left out");
                            continue;
                        }
                        var values = new float[frames];
                        for (int f = 0; f < frames; f++)
                            values[f] = (float)entry.values[f * width + i];
                        RigClipCurves.Field(clip, AnimationUtility.CalculateTransformPath(field, character.transform), values, rate);
                    }
                }
                var nine = new double[RigControl.Slots];
                RigClipCurves.Control(clip, path, control, frames, rate, f =>
                {
                    Array.Copy(control.slotDefaults, nine, RigControl.Slots);
                    for (int i = 0; i < width; i++)
                        if (slot[i] >= 0)
                            nine[slot[i]] = entry.values[f * width + i];
                    return nine;
                }, moves, turns, scales);
                made++;
            }
            if (unknown.Count > 0)
                warnings.Add($"{character.name} has no control {string.Join(", ", unknown)}; the clip was made for another rig, or a " +
                             "control is not an animator's");
            int held = 0;
            foreach (var hold in file.holds ?? Array.Empty<RigMotionFileHold>())
            {
                string attr = hold.attr.StartsWith("avars:") ? hold.attr.Substring(6) : hold.attr;
                var field = byName.TryGetValue(hold.control ?? "", out var control) ? control.transform.Find(attr) : null;
                if (field == null || field.GetComponent<RigChannelValue>() == null)
                {
                    warnings.Add($"{character.name} has no channel {hold.control}.{attr} to hold at {hold.value}");
                    continue;
                }
                RigClipCurves.Hold(clip, AnimationUtility.CalculateTransformPath(field, character.transform), hold.value, frames, rate);
                held++;
            }
            bool root = file.HasRoot;
            if (travel && root)
                RigClipCurves.Root(clip, file.root.x, file.root.z, file.root.turn, rate);
            else if (!travel && !root && file.options != null && file.options.rootMotion == "travel")
                warnings.Add("the clip carries its travel in the body (it was baked travelling), so it travels though Travel is off");
            clip.EnsureQuaternionContinuity();
            if (info != null)
            {
                info.rootMotion = travel && root;
                info.controls = made;
                info.holds = held;
            }
            return clip;
        }
    }

    // ---- the file ----

    [Serializable]
    public class RigMotionFileControl
    {
        public string name;
        public string path;
        public string[] attrs;
        public double[] values;     // frame-major: values[frame * attrs.Length + i]
    }

    [Serializable]
    public class RigMotionFileHold
    {
        public string control;
        public string attr;
        public double value;
    }

    [Serializable]
    public class RigMotionFileRoot
    {
        public double[] x, z, turn;
    }

    [Serializable]
    public class RigMotionFileTravel
    {
        public double distance, speed;
    }

    [Serializable]
    public class RigMotionFileSource
    {
        public string kind, file, prompt;
        public double duration;
    }

    [Serializable]
    public class RigMotionFileCalibration
    {
        public string hash, model;
    }

    /// <summary>A motion clip file as read (docs: "The .rigmotion file").</summary>
    [Serializable]
    public class RigMotionFile
    {
        public string format;
        public int version;
        public string name;
        public double frameRate;
        public int frames;
        public double scale;
        public double travelScale;      // absent in clips baked before the legs' choice: the same as scale
        public RigMotionFileSource source;
        public RigMotionRecord options;
        public RigMotionFileControl[] controls;
        public RigMotionFileHold[] holds;
        public RigMotionFileRoot root;
        public RigMotionFileTravel travel;
        public RigMotionFileCalibration calibration;

        public bool HasRoot => root != null && root.x != null && root.x.Length == frames && root.z != null &&
                               root.z.Length == frames && root.turn != null && root.turn.Length == frames;

        public static RigMotionFile FromJson(string json, string path)
        {
            var file = JsonUtility.FromJson<RigMotionFile>(json);
            if (file == null || file.format != RigMotionImporter.Format && file.format != RigMotionImporter.EarlierFormat)
                throw new InvalidDataException($"not a motion clip file (format \"{file?.format}\"; this package reads " +
                                               $"\"{RigMotionImporter.Format}\")");
            if (file.version != RigMotionImporter.Version)
                throw new InvalidDataException($"a motion clip file of version {file.version}; this package reads version {RigMotionImporter.Version}");
            if (file.frames < 1 || !(file.frameRate > 0))
                throw new InvalidDataException($"{file.frames} frames at {file.frameRate} a second");
            // As RigMotionRecord.FromJson: a file without "tableOptions" was baked before they were recorded.
            if (file.options != null && !json.Contains("\"tableOptions\""))
                file.options.tableOptions = null;
            return file;
        }

        /// <summary>The record of the clip (its options, with what the clip is).</summary>
        public RigMotionRecord Record(string clipName)
        {
            var record = options ?? new RigMotionRecord();
            record.name = string.IsNullOrEmpty(name) ? clipName : name;
            record.source = source?.file ?? "";
            record.prompt = source?.prompt ?? "";
            record.frames = frames;
            record.frameRate = frameRate;
            record.calibration = calibration?.hash ?? "";
            record.scale = scale;
            record.travelScale = travelScale > 0 ? travelScale : scale;
            return record;
        }
    }

    /// <summary>The importer's Inspector: the Travel and Loop settings, and the clip's record.</summary>
    [CustomEditor(typeof(RigMotionImporter))]
    public sealed class RigMotionImporterEditor : ScriptedImporterEditor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("travel"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("loop"));
            serializedObject.ApplyModifiedProperties();
            ApplyRevertGUI();
            var importer = (RigMotionImporter)target;
            var info = AssetDatabase.LoadAssetAtPath<RigMotionInfo>(importer.assetPath);
            if (info == null)
                return;
            var r = info.record;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Clip", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.TextField("Character", info.character);
                EditorGUILayout.TextField("Name", r.name);
                EditorGUILayout.TextField("Frames", $"{r.frames} at {r.frameRate:0.##} a second ({(r.frames - 1) / Math.Max(r.frameRate, 1e-9):0.00} s)");
                if (!string.IsNullOrEmpty(r.prompt))
                    EditorGUILayout.TextArea(r.prompt, EditorStyles.wordWrappedLabel);
                EditorGUILayout.TextField("Source", r.source);
                EditorGUILayout.TextField("Table", r.table);
                EditorGUILayout.TextField("Choices", r.tableOptions != null ? string.Join(", ", r.tableOptions) : "(not recorded)");
                EditorGUILayout.TextField("Baked", $"{r.rootMotion}, feet {(r.pinFeet ? "pinned" : "free")}, level gaze {r.levelGaze:0.##}, {r.sweeps} sweeps");
                EditorGUILayout.TextField("Calibration", string.IsNullOrEmpty(r.calibration) ? "none" : r.calibration);
                EditorGUILayout.TextField("Travel", info.rootMotion
                    ? $"root motion, {info.travelDistance / 100:0.##} m at {info.travelSpeed / 100:0.##} m/s"
                    : "in place");
                EditorGUILayout.TextField("Curves", $"{info.controls} controls, {info.holds} held channels");
            }
        }
    }
}
