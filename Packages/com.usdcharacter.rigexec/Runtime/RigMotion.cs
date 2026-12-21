// Motion from another skeleton onto a character's controls.
//
// A RigMotionTable pairs a source skeleton's joints with the rig's deform joints (bones) and says
// which control is solved from which joint, and how (controls). It is per source rig and per
// template (MotionTables/ holds the Biped's), so the code here knows no joint or control
// by name. A RigMotionClip is the source motion in rig space (centimetres, Y-up, right-handed).
//
// Retargeting is by rest-relative world rotations: a bone's target is the source joint's world
// rotation times the rig joint's rest rotation, with the rig's rest first matched to the source's:
// along one bone where the table names a bone to aim along (the source rests in a T-pose, the Biped
// in an A-pose, so a T-posed source puts the Biped's arms level), or as a whole frame from landmarks
// on both (the palm from the finger roots, the face from the jaw and eyes, the feet flat), because a
// bone's direction says nothing of its twist and joints are placed by different conventions. Target
// positions follow from the hips (the source's hips scaled by the ratio of hip heights) down the
// rig's own bone lengths, so the targets have the character's proportions, except bones the table
// places where the source's joint is (the top of the chest), and planted feet, when pinned.
//
// A bone the table matches by "turn" skips that rest matching: it keeps the rig's own rest where the
// source's bone is at its default, and turns from there. A table's options (groups of choices, such as
// how the clavicles follow) set such keys, leave controls out of the solve, change held values and set keys
// of the table itself (RigMotionTable.WithOptions, as the reference Python bake's with_options). A group no
// name chooses from takes its default option, applied the same way.
//
// The table's own keys an option may set say how the legs are carried over (RigMotionSet): "travel", what
// the travel across the floor is scaled by ("hips": the ratio of hip heights, as the heights are; "legs":
// the ratio of leg lengths, so the steps the rig's own legs take at the source's leg angles cover the ground
// the hips travel); "knee", where each knee's pole comes from ("points": the knee off the hip-ankle line of
// the targets; "thigh": the knee's rest direction carried by the thigh's turn, defined on a straight leg as
// well); "feet", where the ankles' targets come from ("angles": down the rig's own bones at the source's
// angles; "positions": the source's ankle measured from its hip socket, scaled by that leg's length ratio);
// and "footPin", how a planted foot is held ("rigid": the whole foot moves with its hold; "roll": a foot
// held by its ball or toe rolls about it, the ankle where the leg keeps its reach).
//
// RigMotionMap solves controls stage by stage against the rig itself: each stage executes the rig
// and moves its controls by what is left between their joints and the targets, measured in the
// spaces the rig put them in. That is the analytic map (a rotation delta, a translation, an aim,
// a pole position) with the rig's own spaces, space switches and IK under it, and it is repeated
// over a few sweeps because some controls move joints they are not solved from (the ribbon spine).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace RigExec
{
    [Serializable]
    public class RigMotionBone
    {
        public string source;       // source joint
        public string target;       // rig joint (the last element of its path)
        public string aimSource;    // rest bone directions to align, where given
        public string aimTarget;
        // Or a rest frame to align, from landmarks on each skeleton: along from, along to, across from, across
        // to. A landmark is a joint or joints joined by "+" (their middle); along "@up" is the world's up, for
        // parts that rest level on both (the feet flat, the hips and chest upright).
        public string[] frameSource;
        public string[] frameTarget;
        public string place;        // where given, the source joint whose place (scaled, like the hips) places
                                    // this bone, rather than the rig's bone lengths down from the hips
        // How its rest is matched to the source's (RigMotionTable.Match): "source" (the default) lies the rig's
        // bone along the source's at the source's default (the aim, or the landmark frame); "turn" leaves the rig's
        // bone at its own rest when the source's is at its default and turns it from there as the source's turns.
        public string match;
    }

    /// <summary>An option's keys for one bone: the bone it names (target) and the keys it sets. A key left out (null,
    /// or empty, as JsonUtility reads a key that is not there) keeps the table's value.</summary>
    [Serializable]
    public class RigMotionBoneKeys
    {
        public string target;
        public string source;
        public string aimSource;
        public string aimTarget;
        public string[] frameSource;
        public string[] frameTarget;
        public string place;
        public string match;
    }

    /// <summary>One choice the table offers (its "options"): keys set on named bones, controls left out of
    /// the solve (at the rig's defaults) and held values. The options of one group are one choice, and its
    /// default is taken where a bake names none of them.</summary>
    [Serializable]
    public class RigMotionOption
    {
        public string name;
        public string group;
        public bool @default;
        public string label;
        public string about;
        public RigMotionBoneKeys[] bones;
        public string[] unsolved;
        public RigMotionHold[] holds;
        public RigMotionSet set;            // keys of the table itself (an empty value keeps the table's)
        public string[] unknownSet;         // keys of its "set" this package does not know (RigMotionTable.FromJson);
                                            // the option is refused, saying which, when it is applied
    }

    /// <summary>The table's own keys an option may set: how the legs are carried over (see the top of this file).
    /// Empty: the table's value, or the default ("hips", "points", "angles", "rigid").</summary>
    [Serializable]
    public class RigMotionSet
    {
        public string travel;
        public string knee;
        public string feet;
        public string footPin;
    }

    /// <summary>A choice of options (e.g. the clavicles), each option naming it as its group.</summary>
    [Serializable]
    public class RigMotionGroup
    {
        public string name;
        public string label;
        public string before;     // the option every bake took before the group had a default: what a record
                                  // that names no table options at all was baked with
        public string about;
    }

    [Serializable]
    public class RigMotionControl
    {
        public string control;      // the control's name
        public string mode;         // rotate, frame (rotate and translate), aim, pole
        public string joint;        // the bone's rig joint it is solved from
        public string[] joints;     // pole: the hip, knee and ankle joints
        public int stage;
    }

    [Serializable]
    public class RigMotionHold
    {
        public string control;
        public string attr;         // a channel field, e.g. ikfk
        public double value;
    }

    [Serializable]
    public class RigMotionContact
    {
        public string source;
        public string target;
    }

    [Serializable]
    public class RigMotionTable
    {
        public string about;
        public string source;
        public string format;                 // kimodo-npz
        public double rigUnitsPerSourceUnit = 1;
        public double frameRate = 30;
        public string[] joints;               // the source's joints, in the clip's order
        public int[] parents;
        public string hips;
        public string[] ground;               // source joints whose lowest height is the floor
        public string[] targetGround;         // rig joints whose rest height is the floor
        public RigMotionContact[] contacts;   // in the order of the clip's contact flags
        public RigMotionBone[] bones;
        public RigMotionControl[] controls;
        public RigMotionHold[] holds;
        public string gaze;                   // the head's bone, for levelling the gaze (its frame's across: the eyes)
        public string[] gazeNeck;             // the neck's bones, which take their share of it
        public string travel;                 // the legs (RigMotionSet): what the travel is scaled by, hips or legs
        public string knee;                   // where the knee's pole comes from, points or thigh
        public string feet;                   // where the ankles' targets come from, angles or positions
        public string footPin;                // how a planted foot is held, rigid or roll
        public RigMotionOption[] options;     // choices a bake may make (WithOptions)
        public RigMotionGroup[] groups;
        public string[] applied;              // WithOptions: every choice made, a group's default included (Chosen)

        public static RigMotionTable FromJson(string json)
        {
            var table = JsonUtility.FromJson<RigMotionTable>(json);
            if (table.joints == null || table.parents == null || table.joints.Length != table.parents.Length)
                throw new ArgumentException("a motion table needs joints and parents of the same length");
            table.FindUnknownSets(json);
            return table;
        }

        /// <summary>The table's own keys an option may set (RigMotionSet), as the reference Python bake's SETTABLE.</summary>
        public static readonly string[] Settable = { "travel", "knee", "feet", "footPin" };
        public static readonly string[] Travels = { "hips", "legs" }, Knees = { "points", "thigh" }, Feet = { "angles", "positions" },
                                        Pins = { "rigid", "roll" };

        // JsonUtility drops the keys a class has no field for, so each option's "set" is read from the file itself:
        // a key this package does not know is kept (unknownSet) and refused when the option is applied, never ignored.
        // A value that is not a word is kept as its text, which the map refuses as it refuses any value it does not do.
        void FindUnknownSets(string json)
        {
            if (options == null || options.Length == 0 || json.IndexOf("\"set\"", StringComparison.Ordinal) < 0)
                return;
            if (!(RigJson.Parse(json) is Dictionary<string, object> file) || !file.TryGetValue("options", out var listed) ||
                !(listed is List<object> list))
                return;
            for (int i = 0; i < list.Count && i < options.Length; i++)
            {
                if (!(list[i] is Dictionary<string, object> option) || !option.TryGetValue("set", out var given) ||
                    !(given is Dictionary<string, object> keys))
                    continue;
                var unknown = new List<string>();
                foreach (var key in keys)
                {
                    if (Array.IndexOf(Settable, key.Key) < 0)
                    {
                        unknown.Add(key.Key);
                        continue;
                    }
                    if (key.Value is string)
                        continue;
                    string text = key.Value == null ? "" : Convert.ToString(key.Value, System.Globalization.CultureInfo.InvariantCulture);
                    var set = options[i].set ?? (options[i].set = new RigMotionSet());
                    switch (key.Key)
                    {
                        case "travel": set.travel = text; break;
                        case "knee": set.knee = text; break;
                        case "feet": set.feet = text; break;
                        default: set.footPin = text; break;
                    }
                }
                options[i].unknownSet = unknown.ToArray();
            }
        }

        // ---- options: the reference Python bake's _match, check_options, chosen, recorded and with_options, with
        // the same sentences

        public static readonly string[] Matches = { "source", "turn" };

        /// <summary>How `bone`'s rest is matched to the source's: "source" where the table says none.</summary>
        public static string Match(RigMotionBone bone)
        {
            string match = string.IsNullOrEmpty(bone.match) ? "source" : bone.match;
            if (Array.IndexOf(Matches, match) < 0)
                throw new ArgumentException($"{bone.target}: no match {match} ({string.Join(", ", Matches)})");
            return match;
        }

        RigMotionOption[] Options => options ?? Array.Empty<RigMotionOption>();

        /// <summary>`names` as options of the table, each once, in the table's order. A name the table has not, or two
        /// options of one group, is refused (ArgumentException) saying so.</summary>
        public string[] CheckOptions(IEnumerable<string> names)
        {
            var given = new List<string>();
            foreach (var name in names ?? Array.Empty<string>())
                if (!string.IsNullOrEmpty(name) && !given.Contains(name))
                    given.Add(name);
            var all = Options;
            foreach (var name in given)
                if (Array.FindIndex(all, o => o.name == name) < 0)
                {
                    var known = Array.ConvertAll(all, o => o.name);
                    throw new ArgumentException($"the motion table has no option {name} ({(known.Length > 0 ? string.Join(", ", known) : "none")})");
                }
            var seen = new Dictionary<string, string>();
            foreach (var name in given)
            {
                string group = Array.Find(all, o => o.name == name).group;
                if (string.IsNullOrEmpty(group))
                    continue;
                if (seen.TryGetValue(group, out var first))
                {
                    var named = Array.Find(groups ?? Array.Empty<RigMotionGroup>(), g => g.name == group);
                    string label = named != null && !string.IsNullOrEmpty(named.label) ? named.label : group;
                    throw new ArgumentException($"{first} and {name} are both {label} choices, and a bake takes one; pick one");
                }
                seen[group] = name;
            }
            var ordered = new List<string>();
            foreach (var option in all)
                if (given.Contains(option.name))
                    ordered.Add(option.name);
            return ordered.ToArray();
        }

        /// <summary>Every choice the options `names` make, a group's default where they name none of its options: what
        /// a bake records it was baked with (tableOptions), in the table's order.</summary>
        public string[] Chosen(IEnumerable<string> names)
        {
            var named = CheckOptions(names);
            var taken = new HashSet<string>();
            foreach (var option in Options)
                if (Array.IndexOf(named, option.name) >= 0 && !string.IsNullOrEmpty(option.group))
                    taken.Add(option.group);
            var chosen = new List<string>();
            foreach (var option in Options)
                if (Array.IndexOf(named, option.name) >= 0 ||
                    option.@default && !string.IsNullOrEmpty(option.group) && !taken.Contains(option.group))
                    chosen.Add(option.name);
            return chosen.ToArray();
        }

        /// <summary>Which option of each group a bake's record says it was baked with: the one its `tableOptions` name,
        /// else the group's "before" (a bake records every choice it was baked with, a group's default included, so a
        /// record naming none of a group's options was baked before the group existed, or before records named their
        /// choices: null), else the group's default.</summary>
        public Dictionary<string, string> Recorded(string[] tableOptions)
        {
            var found = new Dictionary<string, string>();
            foreach (var group in groups ?? Array.Empty<RigMotionGroup>())
            {
                string named = null;
                foreach (var name in tableOptions ?? Array.Empty<string>())
                {
                    var option = Array.Find(Options, o => o.name == name);
                    if (option != null && option.group == group.name)
                    {
                        named = name;
                        break;
                    }
                }
                if (named == null && !string.IsNullOrEmpty(group.before))
                    named = group.before;
                if (named == null)
                    named = Array.Find(Options, o => o.group == group.name && o.@default)?.name ?? "";
                found[group.name] = named;
            }
            return found;
        }

        /// <summary>A copy of the table with the options `names` applied (CheckOptions says which may go together): each
        /// sets keys of named bones, leaves controls out of the solve ("unsolved"), changes or adds held values
        /// ("holds") and sets keys of the table itself ("set"). A group none of `names` chooses from takes its default
        /// option, applied the same way. `applied` lists every choice made (Chosen). No names: the groups' defaults
        /// applied.</summary>
        public RigMotionTable WithOptions(IEnumerable<string> names)
        {
            var chosen = Chosen(names);
            var output = JsonUtility.FromJson<RigMotionTable>(JsonUtility.ToJson(this));
            bool appliedAlready = applied != null && applied.Length > 0;
            foreach (var name in chosen)
            {
                var option = Array.Find(Options, o => o.name == name);
                foreach (var keys in option.bones ?? Array.Empty<RigMotionBoneKeys>())
                {
                    var bone = Array.Find(output.bones, b => b.target == keys.target);
                    if (bone == null)
                        throw new ArgumentException($"option {name}: the table has no bone {keys.target}");
                    if (!string.IsNullOrEmpty(keys.source)) bone.source = keys.source;
                    if (!string.IsNullOrEmpty(keys.aimSource)) bone.aimSource = keys.aimSource;
                    if (!string.IsNullOrEmpty(keys.aimTarget)) bone.aimTarget = keys.aimTarget;
                    if (keys.frameSource != null && keys.frameSource.Length > 0) bone.frameSource = keys.frameSource;
                    if (keys.frameTarget != null && keys.frameTarget.Length > 0) bone.frameTarget = keys.frameTarget;
                    if (!string.IsNullOrEmpty(keys.place)) bone.place = keys.place;
                    if (!string.IsNullOrEmpty(keys.match)) bone.match = keys.match;
                }
                if (option.unknownSet != null && option.unknownSet.Length > 0)
                    throw new ArgumentException($"option {name}: {option.unknownSet[0]} is not a key an option sets " +
                                                $"({string.Join(", ", Settable)})");
                if (option.set != null)
                {
                    if (!string.IsNullOrEmpty(option.set.travel)) output.travel = option.set.travel;
                    if (!string.IsNullOrEmpty(option.set.knee)) output.knee = option.set.knee;
                    if (!string.IsNullOrEmpty(option.set.feet)) output.feet = option.set.feet;
                    if (!string.IsNullOrEmpty(option.set.footPin)) output.footPin = option.set.footPin;
                }
                var unsolved = new SortedSet<string>(option.unsolved ?? Array.Empty<string>(), StringComparer.Ordinal);
                var missing = new List<string>();
                foreach (var control in unsolved)
                    if (Array.FindIndex(output.controls, c => c.control == control) < 0)
                        missing.Add(control);
                if (missing.Count > 0 && !appliedAlready)     // (a table applied already has its defaults' left out)
                    throw new ArgumentException($"option {name}: the table solves no {string.Join(", ", missing)}");
                output.controls = Array.FindAll(output.controls, c => !unsolved.Contains(c.control));
                var holds = new List<RigMotionHold>(output.holds ?? Array.Empty<RigMotionHold>());
                foreach (var hold in option.holds ?? Array.Empty<RigMotionHold>())
                {
                    var found = holds.Find(h => h.control == hold.control && h.attr == hold.attr);
                    if (found == null)
                        holds.Add(new RigMotionHold { control = hold.control, attr = hold.attr, value = hold.value });
                    else
                        found.value = hold.value;
                }
                output.holds = holds.ToArray();
            }
            output.applied = chosen;
            return output;
        }

        public int Joint(string name)
        {
            int index = Array.IndexOf(joints, name);
            if (index < 0)
                throw new ArgumentException($"the source skeleton has no joint {name}");
            return index;
        }
    }

    /// <summary>What a bake was made with, in the shape of a motion clip file's "options" (docs: the .rigmotion file):
    /// the table's file name, the travel ("inplace" or "travel"), the feet pinned, the gaze levelled, the sweeps, and
    /// every choice of the table (tableOptions; RigMotionTable.Chosen). Then what the clip is: its name, the source it
    /// was made from (a file, and the prompt that generated it where one did), its frames and rate, and the short hash
    /// of the retarget calibration it was baked with (empty: none).</summary>
    [Serializable]
    public class RigMotionRecord
    {
        public string table;
        public string rootMotion;
        public bool pinFeet;
        public double levelGaze;
        public int sweeps;
        public string[] tableOptions;
        public string name;
        public string source;
        public string prompt;
        public int frames;
        public double frameRate;
        public string calibration;
        public double scale;            // the rig's hip height over the source's (heights, the body's proportions)
        public double travelScale;      // what the travel across the floor was scaled by (the table's "travel")

        /// <summary>A record from its JSON; null for none. tableOptions is null when the record has no "tableOptions"
        /// at all (written before they were recorded), which RigMotionTable.Recorded reads as each group's "before".</summary>
        public static RigMotionRecord FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.TrimStart()[0] != '{')
                return null;
            var record = JsonUtility.FromJson<RigMotionRecord>(json);
            if (!json.Contains("\"tableOptions\""))
                record.tableOptions = null;
            return record;
        }
    }

    public enum RigRootMotion
    {
        Travel,     // the travel stays in the body controls
        InPlace,    // the travel and turn come out of the pose, to be written as root motion
    }

    /// <summary>A source motion in rig space: world rotations and positions per frame and joint.</summary>
    public sealed class RigMotionClip
    {
        public RigMotionTable table;
        public int frames, joints;
        public double frameRate;
        public RigQuaternion[] rotations;   // [frame * joints + joint]
        public double[] positions;          // 3 per [frame * joints + joint], rig units
        public double[] restPositions;      // 3 per joint: every rotation identity, the root at the origin
        public bool inPlace;                // the root (root) was taken out of positions and rotations
        public bool[] contacts;             // [frame * contactCount + flag]
        public int contactCount;
        public double[] root;               // per frame: x, z (rig units) and the turn about y (degrees) taken out

        /// <summary>A clip from frames already in rig space: world rotations (identity at the source's rest) and
        /// positions per frame and joint, contact flags in the table's order, and per frame the root (x, z, the
        /// turn in degrees) for root motion.</summary>
        public static RigMotionClip FromFrames(RigMotionTable table, double frameRate, RigQuaternion[] rotations, double[] positions,
                                               bool[] contacts, double[] root, RigRootMotion rootMotion)
        {
            int joints = table.joints.Length, frames = rotations.Length / joints;
            if (frames < 1 || rotations.Length != frames * joints || positions.Length != 3 * frames * joints || root.Length != 3 * frames)
                throw new ArgumentException("the frames do not match the table's joints");
            int contactCount = table.contacts?.Length ?? 0;
            if (contacts != null && contacts.Length != frames * contactCount)
                throw new ArgumentException("one contact flag per frame and contact, please");
            var clip = new RigMotionClip
            {
                table = table, frames = frames, joints = joints, frameRate = frameRate, rotations = rotations, positions = positions,
                contacts = contacts, contactCount = contacts == null ? 0 : contactCount, root = root,
            };
            if (rootMotion == RigRootMotion.InPlace)
                clip.TakeOutRoot();
            clip.Rest();
            return clip;
        }

        /// <summary>Planted frames for a source without contact flags, from its contact joints' world positions
        /// (3 per [frame * joints + joint], rig units, the travel in): a joint is planted when it is near its lowest
        /// height over the clip and slow, with hysteresis so a flag does not flicker. Planted from within PlantHeight
        /// of its lowest and under PlantSpeed; let go above LiftHeight or LiftSpeed.</summary>
        public static bool[] FindContacts(RigMotionTable table, double[] positions, double frameRate)
        {
            int joints = table.joints.Length, frames = positions.Length / (3 * joints), count = table.contacts.Length;
            var contacts = new bool[frames * count];
            for (int i = 0; i < count; i++)
            {
                int j = table.Joint(table.contacts[i].source);
                double P(int f, int c) => positions[3 * (f * joints + j) + c];
                double lowest = double.MaxValue;
                for (int f = 0; f < frames; f++)
                    lowest = Math.Min(lowest, P(f, 1));
                bool on = false;
                for (int f = 0; f < frames; f++)
                {
                    int f0 = Math.Max(f - 1, 0), f1 = Math.Min(f + 1, frames - 1);
                    double speed = 0;
                    if (f1 > f0)
                    {
                        for (int c = 0; c < 3; c++)
                            speed += (P(f1, c) - P(f0, c)) * (P(f1, c) - P(f0, c));
                        speed = Math.Sqrt(speed) * frameRate / (f1 - f0);
                    }
                    double height = P(f, 1) - lowest;
                    on = on ? height <= LiftHeight && speed <= LiftSpeed : height < PlantHeight && speed < PlantSpeed;
                    contacts[f * count + i] = on;
                }
            }
            return contacts;
        }

        /// <summary>FindContacts' thresholds: rig units (cm) above the joint's lowest, and rig units a second.</summary>
        public const double PlantHeight = 3, PlantSpeed = 20, LiftHeight = 5, LiftSpeed = 40;

        public static RigMotionClip FromKimodo(Dictionary<string, NpyArray> npz, RigMotionTable table, RigRootMotion rootMotion)
        {
            NpyArray Array(string name) =>
                npz.TryGetValue(name, out var array) ? array : throw new ArgumentException($"the clip has no {name} array");
            var rotations = Array("global_rot_mats");
            var positions = Array("posed_joints");
            int frames = rotations.Dimension(0), joints = rotations.Dimension(1);
            if (joints != table.joints.Length || positions.Dimension(0) != frames || positions.Dimension(1) != joints)
                throw new ArgumentException($"the clip has {joints} joints over {frames} frames; the table's skeleton has {table.joints.Length}");
            var clip = new RigMotionClip
            {
                table = table, frames = frames, joints = joints, frameRate = table.frameRate,
                rotations = new RigQuaternion[frames * joints], positions = new double[3 * frames * joints],
                root = new double[3 * frames]
            };
            var m = new double[9];
            double units = table.rigUnitsPerSourceUnit;
            for (int i = 0; i < frames * joints; i++)
            {
                System.Array.Copy(rotations.values, 9 * i, m, 0, 9);
                clip.rotations[i] = RigQuaternion.FromMatrix(m);
                for (int c = 0; c < 3; c++)
                    clip.positions[3 * i + c] = positions.values[3 * i + c] * units;
            }
            if (npz.TryGetValue("foot_contacts", out var contacts))
            {
                clip.contactCount = contacts.Stride;
                clip.contacts = new bool[contacts.Length];
                for (int i = 0; i < contacts.Length; i++)
                    clip.contacts[i] = contacts.values[i] != 0;
            }
            var path = npz.TryGetValue("smooth_root_pos", out var smooth) ? smooth : Array("root_positions");
            npz.TryGetValue("global_root_heading", out var heading);
            double Yaw(int f) => heading == null ? 0 : Math.Atan2(heading.values[2 * f + 1], heading.values[2 * f]) * 180 / Math.PI;
            double yaw0 = Yaw(0);
            for (int f = 0; f < frames; f++)
            {
                clip.root[3 * f] = path.values[3 * f] * units;
                clip.root[3 * f + 1] = path.values[3 * f + 2] * units;
                double turn = Yaw(f) - yaw0;
                clip.root[3 * f + 2] = turn - 360 * Math.Round(turn / 360);
            }
            if (rootMotion == RigRootMotion.InPlace)
                clip.TakeOutRoot();
            clip.Rest();
            return clip;
        }

        /// <summary>The motion with each frame's root (its place on the floor and its turn) taken out.</summary>
        void TakeOutRoot()
        {
            inPlace = true;
            var v = new double[3];
            for (int f = 0; f < frames; f++)
            {
                var undo = RigQuaternion.Axis(1, -root[3 * f + 2]);
                for (int j = 0; j < joints; j++)
                {
                    int i = f * joints + j;
                    v[0] = positions[3 * i] - root[3 * f];
                    v[1] = positions[3 * i + 1];
                    v[2] = positions[3 * i + 2] - root[3 * f + 1];
                    undo.Rotate(v);
                    System.Array.Copy(v, 0, positions, 3 * i, 3);
                    rotations[i] = undo * rotations[i];
                }
            }
        }

        // The rest pose: each joint's offset from its parent, in the parent's frame, is the same in every
        // frame; laid out with every rotation identity it is the source's rest (a T-pose for Kimodo).
        void Rest()
        {
            restPositions = new double[3 * joints];
            var v = new double[3];
            for (int j = 0; j < joints; j++)
            {
                int p = table.parents[j];
                if (p < 0)
                    continue;
                for (int c = 0; c < 3; c++)
                    v[c] = positions[3 * j + c] - positions[3 * p + c];
                rotations[p].Conjugate.Rotate(v);
                for (int c = 0; c < 3; c++)
                    restPositions[3 * j + c] = restPositions[3 * p + c] + v[c];
            }
        }

        public void Position(int frame, int joint, double[] output, int at = 0) =>
            System.Array.Copy(positions, 3 * (frame * joints + joint), output, at, 3);

        public bool Contact(int frame, int flag) => contacts != null && contacts[frame * contactCount + flag];
    }

    /// <summary>Solves a character's controls from a RigMotionClip, one frame at a time (see the file's header).</summary>
    public sealed class RigMotionMap
    {
        public sealed class Keyed
        {
            public RigControl control;
            public int frame;                                   // the control's index in the rig's control frames
            public readonly int[] input = new int[RigControl.Slots];
            public readonly int[] axes = new int[3];
            public readonly double[] channels = new double[RigControl.Slots];
            public bool moves, turns;                           // whether its translate and rotate channels are solved
        }

        public sealed class Held
        {
            public RigControl control;
            public RigChannelValue field;
            public int input;
            public double value;
        }

        sealed class Step
        {
            public RigMotionControl entry;
            public Keyed keyed;
            public int bone;
            public int[] pole;              // hip, knee, ankle bones
            public double poleDistance;
            public double[] poleRest;       // the pole's direction at rest, in the ankle's rest frame
            public double[] poleThigh;      // the same, in the thigh's rest frame ("knee": "thigh")
        }

        readonly NativeRig rig;
        readonly RigMotionTable table;
        readonly double[] joints, restJoints, controls;
        readonly List<Keyed> keyed = new List<Keyed>();
        readonly List<Held> held = new List<Held>();
        readonly List<Step> steps = new List<Step>();
        readonly int[] stages;
        readonly int[] boneJoint, boneSource, boneParent;
        readonly string[] bonePaths;
        readonly RigQuaternion[] boneRest, boneAlign;
        readonly double[] boneOffset;
        readonly int[] bonePlace;
        double[] pin;                       // per frame, 3 per bone: the planted feet's hold, added to the targets
        int[] pinPoint;                     // per frame, per bone: the bone whose place a foot's pin holds (or last held), -1 none
        readonly string travel, knee, feet, footPin;    // the legs (RigMotionSet)
        readonly List<int> footAnkle = new List<int>(), footHip = new List<int>();   // each pole's ankle bone and its hip
        readonly Dictionary<int, double> legRatio = new Dictionary<int, double>();   // ankle bone: that leg's rig length over the source's
        int sourceHips = -1;
        double gazeTurn, gazeShare;         // degrees the face is raised by, and the neck's share of it
        readonly double[] gazeForward = new double[3];  // the rig's face at rest: square to the eyes, level
        readonly double[] scratch = new double[9], angles = new double[3], a = new double[3], b = new double[3], c = new double[3];
        RigMotionClip clip;
        double scale = 1, travelScale = 1, sourceFloor, rigFloor;

        public IReadOnlyList<Keyed> Controls => keyed;
        public IReadOnlyList<Held> Holds => held;
        public int BoneCount => boneJoint.Length;
        public string BoneName(int bone) => table.bones[bone].target;
        public int Executes { get; private set; }

        /// <summary>Per bone, after Solve: the target, and where the rig put the joint.</summary>
        public readonly RigQuaternion[] TargetRotation, Rotation;
        public readonly double[] TargetPosition, Position;

        /// <summary>The ratio of the rig's hip height to the source's: heights, and the body's proportions.</summary>
        public double Scale => scale;

        /// <summary>What the travel across the floor (the hips' place, and the root motion) is scaled by: the table's
        /// "travel", Scale ("hips") or the ratio of the rig's leg length to the source's ("legs").</summary>
        public double TravelScale => travelScale;

        /// <summary>The source's floor height (its ground joints at their lowest) and the rig's (rest).</summary>
        public double SourceFloor => sourceFloor;
        public double RigFloor => rigFloor;

        /// <summary>Hold planted feet where they land, from the clip's contact flags (on unless turned off before Prepare).</summary>
        public bool PinFeet { get; set; } = true;

        /// <summary>The share (0 to 1, off by default) of the clip's average face pitch to take out, so the
        /// character looks at the horizon on average while the clip's nods and looks stay (set before Prepare).</summary>
        public double LevelGaze { get; set; }

        /// <summary>After Prepare: the face's average elevation over the clip before levelling (degrees, up
        /// positive), and how far it was raised.</summary>
        public double GazePitch { get; private set; }
        public double GazeTurn => gazeTurn;

        /// <summary>After Prepare: how far (degrees) the rest alignment turns `bone`'s rest onto the source's.</summary>
        public double AlignAngle(int bone) => RigQuaternion.Angle(boneAlign[bone], new RigQuaternion(1, 0, 0, 0));

        /// <summary>The bone above `bone` in the rig's hierarchy, -1 for the root.</summary>
        public int BoneParent(int bone) => boneParent[bone];

        public RigMotionMap(NativeRig rig, Transform controlsRoot, RigMotionTable table)
        {
            this.rig = rig;
            this.table = table;
            // As the reference Python bake's Map, with its sentences.
            feet = string.IsNullOrEmpty(table.feet) ? "angles" : table.feet;
            if (Array.IndexOf(RigMotionTable.Feet, feet) < 0)
                throw new ArgumentException($"the motion table's feet is '{feet}' ({string.Join(", ", RigMotionTable.Feet)})");
            footPin = string.IsNullOrEmpty(table.footPin) ? "rigid" : table.footPin;
            if (Array.IndexOf(RigMotionTable.Pins, footPin) < 0)
                throw new ArgumentException($"the motion table's footPin is '{footPin}' ({string.Join(", ", RigMotionTable.Pins)})");
            travel = string.IsNullOrEmpty(table.travel) ? "hips" : table.travel;
            if (Array.IndexOf(RigMotionTable.Travels, travel) < 0)
                throw new ArgumentException($"the motion table's travel is '{travel}' ({string.Join(", ", RigMotionTable.Travels)})");
            knee = string.IsNullOrEmpty(table.knee) ? "points" : table.knee;
            if (Array.IndexOf(RigMotionTable.Knees, knee) < 0)
                throw new ArgumentException($"the motion table's knee is '{knee}' ({string.Join(", ", RigMotionTable.Knees)})");
            int jointCount = rig.JointCount;
            joints = new double[16 * jointCount];
            restJoints = new double[16 * jointCount];
            controls = new double[16 * rig.ControlCount];
            rig.JointMatrices(1, restJoints);
            var jointOf = new Dictionary<string, int>();
            var paths = new string[jointCount];
            for (int j = 0; j < jointCount; j++)
            {
                paths[j] = rig.JointPath(j);
                jointOf[paths[j].Substring(paths[j].LastIndexOf('/') + 1)] = j;
            }
            int Joint(string name) =>
                jointOf.TryGetValue(name, out int j) ? j : throw new ArgumentException($"the rig has no joint {name}");

            int bones = table.bones.Length;
            boneJoint = new int[bones];
            boneSource = new int[bones];
            boneParent = new int[bones];
            bonePaths = new string[bones];
            boneRest = new RigQuaternion[bones];
            boneAlign = new RigQuaternion[bones];
            boneOffset = new double[3 * bones];
            bonePlace = new int[bones];
            TargetRotation = new RigQuaternion[bones];
            Rotation = new RigQuaternion[bones];
            TargetPosition = new double[3 * bones];
            Position = new double[3 * bones];
            for (int i = 0; i < bones; i++)
            {
                boneJoint[i] = Joint(table.bones[i].target);
                boneSource[i] = table.Joint(table.bones[i].source);
                bonePaths[i] = paths[boneJoint[i]];
                boneRest[i] = FrameRotation(restJoints, 16 * boneJoint[i]);
                bonePlace[i] = string.IsNullOrEmpty(table.bones[i].place) ? -1 : table.Joint(table.bones[i].place);
            }
            // A bone's parent is the nearest bone above it in the rig's joint hierarchy.
            for (int i = 0; i < bones; i++)
            {
                boneParent[i] = -1;
                for (int k = 0; k < bones; k++)
                    if (k != i && bonePaths[i].StartsWith(bonePaths[k] + "/", StringComparison.Ordinal) &&
                        (boneParent[i] < 0 || bonePaths[k].Length > bonePaths[boneParent[i]].Length))
                        boneParent[i] = k;
                int p = boneParent[i];
                if (p < 0)
                    continue;
                for (int x = 0; x < 3; x++)
                    a[x] = restJoints[16 * boneJoint[i] + 12 + x] - restJoints[16 * boneJoint[p] + 12 + x];
                boneRest[p].Conjugate.Rotate(a);
                Array.Copy(a, 0, boneOffset, 3 * i, 3);
            }
            for (int i = 0; i < bones; i++)
                if (boneParent[i] >= 0 && Depth(boneParent[i]) >= Depth(i))
                    throw new ArgumentException("bones must come after the bones above them");

            var byName = new Dictionary<string, RigControl>();
            foreach (var control in controlsRoot.GetComponentsInChildren<RigControl>(true))
                byName[control.name] = control;
            RigControl Control(string name) =>
                byName.TryGetValue(name, out var control) ? control : throw new ArgumentException($"the character has no control {name}");
            var frameOf = new Dictionary<string, int>();
            for (int i = 0; i < rig.ControlCount; i++)
                frameOf[rig.ControlPath(i)] = i;

            var stageSet = new SortedSet<int>();
            foreach (var entry in table.controls)
            {
                var control = Control(entry.control);
                var k = keyed.Find(x => x.control == control);
                if (k == null)
                {
                    k = new Keyed { control = control, frame = frameOf.TryGetValue(control.path, out int f) ? f : -1 };
                    if (k.frame < 0)
                        throw new ArgumentException($"the rig gives no frame for {control.path}");
                    for (int s = 0; s < RigControl.Slots; s++)
                        k.input[s] = control.Offers(s) ? rig.FindInput(control.inputs[s]) : -1;
                    RigChannels.Order(control.rotationOrder, k.axes);
                    keyed.Add(k);
                }
                var step = new Step { entry = entry, keyed = k, bone = Bone(entry.joint) };
                k.turns |= entry.mode == "rotate" || entry.mode == "frame" || entry.mode == "aim";
                k.moves |= entry.mode == "frame" || entry.mode == "pole";
                if (entry.mode == "pole")
                {
                    if (entry.joints == null || entry.joints.Length != 3)
                        throw new ArgumentException($"{entry.control}: a pole needs its hip, knee and ankle joints");
                    step.pole = new[] { Bone(entry.joints[0]), Bone(entry.joints[1]), Bone(entry.joints[2]) };
                    if (!footAnkle.Contains(step.pole[2]))
                    {
                        footAnkle.Add(step.pole[2]);
                        footHip.Add(step.pole[0]);
                    }
                }
                else if (entry.mode != "rotate" && entry.mode != "frame" && entry.mode != "aim")
                    throw new ArgumentException($"{entry.control}: no mode {entry.mode} (rotate, frame, aim, pole)");
                steps.Add(step);
                stageSet.Add(entry.stage);
            }
            stages = new int[stageSet.Count];
            stageSet.CopyTo(stages);
            foreach (var hold in table.holds ?? Array.Empty<RigMotionHold>())
            {
                var control = Control(hold.control);
                var child = control.transform.Find(hold.attr);
                var field = child != null ? child.GetComponent<RigChannelValue>() : null;
                if (field == null)
                    throw new ArgumentException($"{hold.control} has no channel {hold.attr}");
                held.Add(new Held { control = control, field = field, input = rig.FindInput(field.input), value = hold.value });
            }

            // At rest, for the poles: how far each sits from its knee, and in which direction from the ankle's frame.
            Reset();
            Execute();
            foreach (var step in steps)
            {
                if (step.pole == null)
                    continue;
                int hip = boneJoint[step.pole[0]], knee = boneJoint[step.pole[1]], ankle = boneJoint[step.pole[2]];
                FramePosition(controls, 16 * step.keyed.frame, a);
                for (int x = 0; x < 3; x++)
                    b[x] = a[x] - restJoints[16 * knee + 12 + x];
                step.poleDistance = Math.Sqrt(Dot(b, b));
                Square(Slice(restJoints, 16 * hip + 12), Slice(restJoints, 16 * ankle + 12), a, b);
                double n = Math.Max(Math.Sqrt(Dot(b, b)), 1e-12);
                for (int x = 0; x < 3; x++)
                    b[x] /= n;
                step.poleThigh = (double[])b.Clone();
                boneRest[step.pole[0]].Conjugate.Rotate(step.poleThigh);
                boneRest[step.pole[2]].Conjugate.Rotate(b);
                step.poleRest = (double[])b.Clone();
            }
        }

        int Bone(string joint)
        {
            int bone = Array.FindIndex(table.bones, x => x.target == joint);
            return bone >= 0 ? bone : throw new ArgumentException($"the table has no bone for {joint}");
        }

        int Depth(int bone) => bonePaths[bone].Split('/').Length;

        /// <summary>Every solved control back to its defaults (the next Solve starts from rest).</summary>
        public void Reset()
        {
            foreach (var k in keyed)
                Array.Copy(k.control.slotDefaults, k.channels, RigControl.Slots);
        }

        /// <summary>Take `clip` as the motion to solve: the hip-height ratio, the floors and the rest alignment.</summary>
        public void Prepare(RigMotionClip clip)
        {
            if (clip.table != table)
                throw new ArgumentException("the clip was read with another table");
            this.clip = clip;
            int hips = Array.FindIndex(table.bones, x => x.source == table.hips);
            if (hips < 0)
                throw new ArgumentException($"no bone takes the hips, {table.hips}");
            double sourceGround = 0;
            foreach (var name in table.ground)
                sourceGround += clip.restPositions[3 * table.Joint(name) + 1] / table.ground.Length;
            rigFloor = 0;
            foreach (var name in table.targetGround)
                rigFloor += restJoints[16 * boneJoint[Bone(name)] + 13] / table.targetGround.Length;
            double rigGround = restJoints[16 * boneJoint[hips] + 13] - rigFloor;
            scale = rigGround / (clip.restPositions[3 * table.Joint(table.hips) + 1] - sourceGround);
            // The legs (hip to knee to ankle of each pole), the rig's and the source's (rig units, unscaled).
            double rigLeg = 0, sourceLeg = 0;
            legRatio.Clear();
            foreach (var step in steps)
            {
                if (step.pole == null)
                    continue;
                double rigOne = 0, sourceOne = 0;
                for (int seg = 0; seg < 2; seg++)
                {
                    int ja = 16 * boneJoint[step.pole[seg]] + 12, jb = 16 * boneJoint[step.pole[seg + 1]] + 12;
                    int sa = 3 * boneSource[step.pole[seg]], sb = 3 * boneSource[step.pole[seg + 1]];
                    double dx = restJoints[jb] - restJoints[ja], dy = restJoints[jb + 1] - restJoints[ja + 1], dz = restJoints[jb + 2] - restJoints[ja + 2];
                    rigOne += Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    dx = clip.restPositions[sb] - clip.restPositions[sa];
                    dy = clip.restPositions[sb + 1] - clip.restPositions[sa + 1];
                    dz = clip.restPositions[sb + 2] - clip.restPositions[sa + 2];
                    sourceOne += Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
                rigLeg += rigOne;
                sourceLeg += sourceOne;
                // Each leg's own ratio places its ankle (a fit's two legs need not be the same length).
                legRatio[step.pole[2]] = sourceOne > 0 ? rigOne / sourceOne : 0;
            }
            if ((travel == "legs" || feet == "positions") && (rigLeg <= 0 || sourceLeg <= 0))
                throw new ArgumentException("travel by legs and feet by positions need the legs: the table has no pole controls " +
                                            "(hip, knee, ankle)");
            travelScale = travel == "legs" ? rigLeg / sourceLeg : scale;
            sourceHips = table.Joint(table.hips);
            // The source's floor: its ground joints at their lowest over the clip.
            sourceFloor = double.MaxValue;
            for (int f = 0; f < clip.frames; f++)
                foreach (var name in table.ground)
                    sourceFloor = Math.Min(sourceFloor, clip.positions[3 * (f * clip.joints + table.Joint(name)) + 1]);
            for (int i = 0; i < table.bones.Length; i++)
            {
                boneAlign[i] = new RigQuaternion(1, 0, 0, 0);
                var bone = table.bones[i];
                // A bone matched by "turn" keeps the rig's own rest: no aim and no landmark frame are matched.
                if (RigMotionTable.Match(bone) == "turn" || string.IsNullOrEmpty(bone.aimSource) || string.IsNullOrEmpty(bone.aimTarget))
                    continue;
                int from = boneJoint[i], to = RigJoint(bone.aimTarget);
                int s0 = boneSource[i], s1 = table.Joint(bone.aimSource);
                boneAlign[i] = RigQuaternion.Between(
                    restJoints[16 * to + 12] - restJoints[16 * from + 12], restJoints[16 * to + 13] - restJoints[16 * from + 13],
                    restJoints[16 * to + 14] - restJoints[16 * from + 14],
                    clip.restPositions[3 * s1] - clip.restPositions[3 * s0], clip.restPositions[3 * s1 + 1] - clip.restPositions[3 * s0 + 1],
                    clip.restPositions[3 * s1 + 2] - clip.restPositions[3 * s0 + 2]);
            }
            for (int i = 0; i < table.bones.Length; i++)
            {
                var bone = table.bones[i];
                if (RigMotionTable.Match(bone) == "turn" || bone.frameSource == null || bone.frameSource.Length != 4 ||
                    bone.frameTarget == null || bone.frameTarget.Length != 4)
                    continue;
                var source = LandmarkFrame(bone.frameSource, (name, x) =>
                    clip.restPositions[3 * table.Joint(name) + x]);
                var target = LandmarkFrame(bone.frameTarget, (name, x) => restJoints[16 * RigJoint(name) + 12 + x]);
                // The rotation taking the rig's rest frame onto the source's: source * target^T (columns are axes).
                var m = new double[9];
                for (int r = 0; r < 3; r++)
                    for (int col = 0; col < 3; col++)
                        for (int k = 0; k < 3; k++)
                            m[3 * r + col] += source[3 * r + k] * target[3 * col + k];
                boneAlign[i] = RigQuaternion.FromMatrix(m);
            }
            gazeTurn = 0;
            if (!string.IsNullOrEmpty(table.gaze))
                Gaze();
            pin = null;
            pinPoint = null;
            if (PinFeet && clip.contacts != null && table.contacts != null)
                Pin();
        }

        // The gaze: the rig's face at rest (level, square to the eyes) as each frame's targets turn it. Its average
        // elevation over the clip, times LevelGaze, is taken out by turning the head's target about the level axis
        // across the face; the neck's bones turn by their share, which is the neck's part of the face's average
        // pitch above the bone below the neck, so the neck and head bend together as they do in the clip.
        void Gaze()
        {
            int head = Bone(table.gaze);
            var marks = table.bones[head].frameTarget;
            double[] across = { 1, 0, 0 };
            if (marks != null && marks.Length == 4)
                for (int x = 0; x < 3; x++)
                {
                    double sum = 0;
                    foreach (var name in marks[3].Split('+'))
                        sum += restJoints[16 * RigJoint(name.Trim()) + 12 + x] / marks[3].Split('+').Length;
                    foreach (var name in marks[2].Split('+'))
                        sum -= restJoints[16 * RigJoint(name.Trim()) + 12 + x] / marks[2].Split('+').Length;
                    across[x] = sum;
                }
            var forward = Cross(across, new double[] { 0, 1, 0 });
            Normalize(forward);
            Array.Copy(forward, gazeForward, 3);
            var neck = Array.ConvertAll(table.gazeNeck ?? Array.Empty<string>(), Bone);
            int below = neck.Length > 0 ? boneParent[neck[0]] : -1;
            double face = 0, neckPitch = 0, belowPitch = 0;
            for (int f = 0; f < clip.frames; f++)
            {
                Targets(f);
                face += Elevation(head) / clip.frames;
                if (neck.Length > 0)
                    neckPitch += Elevation(neck[neck.Length - 1]) / clip.frames;
                if (below >= 0)
                    belowPitch += Elevation(below) / clip.frames;
            }
            GazePitch = face;
            double share = 0.5;
            if (neck.Length > 0 && below >= 0 && Math.Abs(face - belowPitch) > 1)
                share = Math.Max(0, Math.Min(1, (neckPitch - belowPitch) / (face - belowPitch)));
            gazeShare = neck.Length > 0 ? share : 0;
            gazeTurn = -Math.Max(0, Math.Min(1, LevelGaze)) * face;
        }

        // How far above the horizon a bone's target turns the rig's resting face (degrees).
        double Elevation(int bone)
        {
            Array.Copy(gazeForward, a, 3);
            (TargetRotation[bone] * boneRest[bone].Conjugate).Rotate(a);
            return Math.Asin(Math.Max(-1, Math.Min(1, a[1]))) * 180 / Math.PI;
        }

        bool IsGazeBone(int bone, out double share)
        {
            share = 0;
            if (gazeTurn == 0)
                return false;
            if (table.bones[bone].target == table.gaze)
            {
                share = 1;
                return true;
            }
            share = gazeShare;
            return table.gazeNeck != null && Array.IndexOf(table.gazeNeck, table.bones[bone].target) >= 0;
        }

        // A frame from landmarks (see RigMotionBone.frameSource), as a 3x3 matrix whose columns are its axes:
        // x along, y the across direction square to it, z their cross.
        static double[] LandmarkFrame(string[] marks, Func<string, int, double> place)
        {
            double Point(string mark, int x)
            {
                var names = mark.Split('+');
                double sum = 0;
                foreach (var name in names)
                    sum += place(name.Trim(), x);
                return sum / names.Length;
            }
            var along = new double[3];
            var across = new double[3];
            for (int x = 0; x < 3; x++)
            {
                along[x] = marks[0] == "@up" ? (x == 1 ? 1 : 0) : Point(marks[1], x) - Point(marks[0], x);
                across[x] = Point(marks[3], x) - Point(marks[2], x);
            }
            Normalize(along);
            var z = Cross(along, across);
            Normalize(z);
            var y = Cross(z, along);
            var m = new double[9];
            for (int r = 0; r < 3; r++)
            {
                m[3 * r] = along[r];
                m[3 * r + 1] = y[r];
                m[3 * r + 2] = z[r];
            }
            return m;
        }

        static double[] Cross(double[] u, double[] v) =>
            new[] { u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0] };

        static void Normalize(double[] v)
        {
            double n = Math.Max(Math.Sqrt(Dot(v, v)), 1e-12);
            for (int x = 0; x < 3; x++)
                v[x] /= n;
        }

        // Planted feet: in each foot (the contacts under one topmost contact bone), the first contact whose flag
        // is on holds its place on the floor, in the world (the travel put back), and the whole foot moves with
        // it. A hold carries over when it passes from heel to ball, and lets go over a few frames when no flag is on.
        void Pin()
        {
            int bones = boneJoint.Length, frames = clip.frames;
            var raw = new double[3 * bones * frames];
            for (int f = 0; f < frames; f++)
            {
                Targets(f);
                Array.Copy(TargetPosition, 0, raw, 3 * bones * f, 3 * bones);
            }
            pin = new double[3 * bones * frames];
            var point = new int[bones * frames];
            for (int i = 0; i < point.Length; i++)
                point[i] = -1;
            int contacts = Math.Min(table.contacts.Length, clip.contactCount);
            var bone = new int[contacts];
            var top = new int[contacts];
            for (int i = 0; i < contacts; i++)
                bone[i] = Bone(table.contacts[i].target);
            for (int i = 0; i < contacts; i++)
            {
                top[i] = bone[i];
                for (int p = boneParent[bone[i]]; p >= 0; p = boneParent[p])
                    if (Array.IndexOf(bone, p) >= 0)
                        top[i] = p;
            }
            var world = new double[3];
            foreach (int foot in new HashSet<int>(top))
            {
                int held = -1, last = -1;
                double hx = 0, hz = 0, dx = 0, dz = 0;
                for (int f = 0; f < frames; f++)
                {
                    int on = -1;
                    for (int i = 0; i < contacts && on < 0; i++)
                        if (top[i] == foot && clip.Contact(f, i))
                            on = i;
                    if (on >= 0)
                        last = bone[on];
                    point[bones * f + foot] = on >= 0 || Math.Abs(dx) + Math.Abs(dz) > 1e-6 ? last : -1;
                    if (on >= 0)
                    {
                        World(f, raw, 3 * (bones * f + bone[on]), world);
                        if (on != held)
                        {
                            hx = world[0] + dx;
                            hz = world[2] + dz;
                        }
                        dx = hx - world[0];
                        dz = hz - world[2];
                    }
                    else
                    {
                        dx *= 0.5;
                        dz *= 0.5;
                    }
                    held = on;
                    // Back from the world into the pose: undo the frame's turn when the travel was taken out.
                    world[0] = dx;
                    world[1] = 0;
                    world[2] = dz;
                    if (clip.inPlace)
                        RigQuaternion.Axis(1, -clip.root[3 * f + 2]).Rotate(world);
                    pin[3 * (bones * f + foot)] = world[0];
                    pin[3 * (bones * f + foot) + 2] = world[2];
                }
            }
            pinPoint = point;
        }

        // A target position in the world: as it is when the travel stays in the body, else turned and moved
        // by the frame's root (scaled, as the targets are).
        void World(int frame, double[] positions, int at, double[] output)
        {
            Array.Copy(positions, at, output, 0, 3);
            if (!clip.inPlace)
                return;
            RigQuaternion.Axis(1, clip.root[3 * frame + 2]).Rotate(output);
            output[0] += travelScale * clip.root[3 * frame];
            output[2] += travelScale * clip.root[3 * frame + 1];
        }

        int RigJoint(string name)
        {
            for (int j = 0; j < rig.JointCount; j++)
            {
                string path = rig.JointPath(j);
                if (path.EndsWith("/" + name, StringComparison.Ordinal))
                    return j;
            }
            throw new ArgumentException($"the rig has no joint {name}");
        }

        /// <summary>The targets for `frame`: TargetRotation and TargetPosition.</summary>
        public void Targets(int frame)
        {
            for (int i = 0; i < boneJoint.Length; i++)
            {
                TargetRotation[i] = (clip.rotations[frame * clip.joints + boneSource[i]] * boneAlign[i] * boneRest[i]).Normalized;
                if (IsGazeBone(i, out double share))
                {
                    // About the level axis across this frame's face (the head's), so only the pitch changes.
                    int head = Bone(table.gaze);
                    var face = (clip.rotations[frame * clip.joints + boneSource[head]] * boneAlign[head]);
                    Array.Copy(gazeForward, b, 3);
                    face.Rotate(b);
                    double n = Math.Sqrt(b[0] * b[0] + b[2] * b[2]);
                    if (n > 1e-9)
                    {
                        double half = share * gazeTurn * Math.PI / 360, s = Math.Sin(half) / n;
                        TargetRotation[i] = (new RigQuaternion(Math.Cos(half), -b[2] * s, 0, b[0] * s) * TargetRotation[i]).Normalized;
                    }
                }
                int p = boneParent[i], foot = feet == "positions" ? footAnkle.IndexOf(i) : -1;
                if (p < 0 || bonePlace[i] >= 0)
                {
                    clip.Position(frame, p < 0 ? boneSource[i] : bonePlace[i], a);
                    Place(frame, a, TargetPosition, 3 * i);
                }
                else if (foot >= 0)
                {
                    // "feet": "positions": the source's own ankle, from its hip socket, scaled to this rig leg's length.
                    int hip = footHip[foot];
                    double leg = legRatio[i];
                    clip.Position(frame, boneSource[i], a);
                    clip.Position(frame, boneSource[hip], c);
                    for (int x = 0; x < 3; x++)
                        TargetPosition[3 * i + x] = TargetPosition[3 * hip + x] + leg * (a[x] - c[x]);
                }
                else
                {
                    Array.Copy(boneOffset, 3 * i, a, 0, 3);
                    TargetRotation[p].Rotate(a);
                    for (int x = 0; x < 3; x++)
                        TargetPosition[3 * i + x] = TargetPosition[3 * p + x] + a[x];
                }
            }
            // The pins move the held bone only (the bones under it are where the unpinned foot put them).
            if (pin != null)
                for (int i = 0; i < boneJoint.Length; i++)
                    for (int x = 0; x < 3; x++)
                        TargetPosition[3 * i + x] += pin[3 * (boneJoint.Length * frame + i) + x];
            if (pin != null && footPin == "roll")
                Roll(frame);
        }

        /// <summary>A source point of `frame` (rig units) in the rig's space: its height by the hip-height scale above
        /// the rig's floor; across the floor, the hips' place by the travel scale and the point's offset from the hips
        /// by the hip-height scale (the body's proportions).</summary>
        void Place(int frame, double[] point, double[] output, int at)
        {
            double hx = 0, hz = 0;
            if (sourceHips >= 0)
            {
                hx = clip.positions[3 * (frame * clip.joints + sourceHips)];
                hz = clip.positions[3 * (frame * clip.joints + sourceHips) + 2];
            }
            double extra = travelScale - scale;
            output[at] = scale * point[0] + extra * hx;
            output[at + 1] = scale * (point[1] - sourceFloor) + rigFloor;
            output[at + 2] = scale * point[2] + extra * hz;
        }

        // "footPin": "roll": a foot held by its ball (or toe) rolls about it instead of sliding whole: the ankle goes
        // where the leg keeps the reach the source's angles give it (the hip to the unpinned ankle), on the sphere about
        // the held point the foot's length makes, and the foot turns to match. A foot held by its heel, and one whose
        // held point is out of reach, moves whole.
        void Roll(int frame)
        {
            int bones = boneJoint.Length;
            var tp = TargetPosition;
            var foot = new double[3];
            var u = new double[3];
            var w = new double[3];
            var moved = new double[3];
            var v = new double[3];
            for (int k = 0; k < footAnkle.Count; k++)
            {
                int ankle = footAnkle[k], hip = footHip[k];
                int point = pinPoint[bones * frame + ankle];
                if (point < 0 || point == ankle)
                    continue;
                int pa = 3 * (bones * frame + ankle);
                // The pin moves the ankle only; the bones under it are where the unpinned ankle put them.
                for (int x = 0; x < 3; x++)
                {
                    a[x] = tp[3 * ankle + x] - pin[pa + x];
                    b[x] = tp[3 * point + x] + pin[pa + x];
                    foot[x] = a[x] - tp[3 * point + x];
                    u[x] = b[x] - tp[3 * hip + x];
                }
                double r = Math.Sqrt((a[0] - tp[3 * hip]) * (a[0] - tp[3 * hip]) + (a[1] - tp[3 * hip + 1]) * (a[1] - tp[3 * hip + 1]) +
                                     (a[2] - tp[3 * hip + 2]) * (a[2] - tp[3 * hip + 2]));
                double lf = Math.Sqrt(Dot(foot, foot)), d = Math.Sqrt(Dot(u, u));
                if (d < 1e-6 || d > r + lf || d < Math.Abs(r - lf))
                    continue;
                for (int x = 0; x < 3; x++)
                    u[x] /= d;
                double along = (d * d + r * r - lf * lf) / (2 * d);
                double rho = Math.Sqrt(Math.Max(0, r * r - along * along));
                for (int x = 0; x < 3; x++)
                {
                    c[x] = tp[3 * hip + x] + along * u[x];
                    w[x] = tp[3 * ankle + x] - c[x];           // nearest the rigidly pinned ankle
                }
                double wu = Dot(w, u);
                for (int x = 0; x < 3; x++)
                    w[x] -= wu * u[x];
                double n = Math.Sqrt(Dot(w, w));
                if (n < 1e-9)
                    continue;
                for (int x = 0; x < 3; x++)
                    moved[x] = c[x] + rho * w[x] / n;
                var turn = RigQuaternion.Between(foot[0], foot[1], foot[2], moved[0] - b[0], moved[1] - b[1], moved[2] - b[2]);
                for (int i = 0; i < bones; i++)
                {
                    if (i != ankle && !bonePaths[i].StartsWith(bonePaths[ankle] + "/", StringComparison.Ordinal))
                        continue;
                    for (int x = 0; x < 3; x++)
                        v[x] = i == ankle ? 0 : tp[3 * i + x] - a[x];
                    turn.Rotate(v);
                    for (int x = 0; x < 3; x++)
                        tp[3 * i + x] = moved[x] + v[x];
                    TargetRotation[i] = (turn * TargetRotation[i]).Normalized;
                }
            }
        }

        /// <summary>Solve the controls for `frame`, starting from where the last frame left them: `sweeps`
        /// passes over the stages, then one execute that fills Rotation and Position. The solved channels
        /// are in Controls[i].channels.</summary>
        public void Solve(int frame, int sweeps)
        {
            Targets(frame);
            for (int sweep = 0; sweep < sweeps; sweep++)
                foreach (int stage in stages)
                {
                    Execute();
                    foreach (var step in steps)
                        if (step.entry.stage == stage)
                            Move(step);
                }
            Execute();
            for (int i = 0; i < boneJoint.Length; i++)
            {
                Rotation[i] = FrameRotation(joints, 16 * boneJoint[i]);
                FramePosition(joints, 16 * boneJoint[i], a);
                Array.Copy(a, 0, Position, 3 * i, 3);
            }
        }

        void Execute()
        {
            foreach (var k in keyed)
                for (int s = 0; s < RigControl.Slots; s++)
                    if (k.input[s] >= 0 && !rig.SetInput(k.input[s], k.channels[s]))
                        throw new InvalidOperationException(rig.LastError);
            foreach (var h in held)
                if (h.input >= 0 && !rig.SetInput(h.input, h.value))
                    throw new InvalidOperationException(rig.LastError);
            if (!rig.Execute())
                throw new InvalidOperationException("execute: " + rig.LastError);
            Executes++;
            rig.JointMatrices(0, joints);
            rig.ControlMatrices(controls);
        }

        void Move(Step step)
        {
            var k = step.keyed;
            var control = k.control;
            int at = 16 * k.frame;
            var world = FrameRotation(controls, at);
            FramePosition(controls, at, c);
            int joint = 16 * boneJoint[step.bone];
            var turn = new RigQuaternion(1, 0, 0, 0);
            var move = new double[3];
            switch (step.entry.mode)
            {
                case "rotate":
                case "frame":
                    turn = (TargetRotation[step.bone] * FrameRotation(joints, joint).Conjugate).Normalized;
                    if (step.entry.mode == "frame")
                    {
                        // The joint where the turn about the control's pivot takes it, then on to its target.
                        FramePosition(joints, joint, a);
                        for (int x = 0; x < 3; x++)
                            a[x] -= c[x];
                        turn.Rotate(a);
                        for (int x = 0; x < 3; x++)
                            move[x] = TargetPosition[3 * step.bone + x] - (c[x] + a[x]);
                    }
                    break;
                case "aim":
                    FramePosition(joints, joint, a);
                    turn = RigQuaternion.Between(a[0] - c[0], a[1] - c[1], a[2] - c[2], TargetPosition[3 * step.bone] - c[0],
                                                 TargetPosition[3 * step.bone + 1] - c[1], TargetPosition[3 * step.bone + 2] - c[2]);
                    break;
                case "pole":
                    Pole(step, b);
                    for (int x = 0; x < 3; x++)
                        move[x] = b[x] - c[x];
                    break;
            }
            var sign = control.rotationSign;
            var local = RigChannels.Rotation(k.axes, sign.x, sign.y, sign.z, k.channels[3], k.channels[4], k.channels[5]);
            if (k.turns && step.entry.mode != "pole")
            {
                var turned = (local * world.Conjugate * turn * world).Normalized;
                Array.Copy(k.channels, 3, angles, 0, 3);
                RigChannels.Angles(turned, k.axes, sign.x, sign.y, sign.z, angles, scratch);
                for (int s = 3; s < 6; s++)
                    if (k.input[s] >= 0)
                        k.channels[s] = control.Clamp(s, angles[s - 3]);
            }
            if (step.entry.mode == "frame" || step.entry.mode == "pole")
            {
                // World to the control's parent space: the space is the frame without the local transform.
                double spaceScale = Length(controls, at) / Math.Max(1e-12, k.channels[6]);
                (local * world.Conjugate).Rotate(move);
                for (int s = 0; s < 3; s++)
                    if (k.input[s] >= 0)
                        k.channels[s] = control.Clamp(s, k.channels[s] + move[s] / spaceScale / control.unitScaleFactor);
            }
        }

        // Where a pole goes: out from the target knee, square to the hip-ankle line, as far as it sits at rest, in the
        // direction the table's "knee" says. "points": the target knee off the hip-ankle line; nearly straight, the knee
        // gives no direction, so the ankle's frame does (the rest direction carried by the target ankle), blended in over
        // the last 2 units. "thigh": the knee's rest direction carried by the thigh's target.
        void Pole(Step step, double[] output)
        {
            int hip = step.pole[0], knee = step.pole[1], ankle = step.pole[2];
            var bend = new double[3];
            if (this.knee == "thigh")
            {
                // The knee's rest direction turned with the thigh's target, square to the hip-ankle line the IK will make:
                // the hinge the source's thigh carries, defined however straight the leg.
                var d = (double[])step.poleThigh.Clone();
                TargetRotation[hip].Rotate(d);
                var line = new double[3];
                for (int x = 0; x < 3; x++)
                    line[x] = TargetPosition[3 * ankle + x] - TargetPosition[3 * hip + x];
                Square(new double[3], line, d, bend);
            }
            else
            {
                Square(Slice(TargetPosition, 3 * hip), Slice(TargetPosition, 3 * ankle), Slice(TargetPosition, 3 * knee), bend);
                double length = Math.Sqrt(Dot(bend, bend));
                var fallback = (double[])step.poleRest.Clone();
                TargetRotation[ankle].Rotate(fallback);
                double weight = Math.Min(1, length / 2.0);
                for (int x = 0; x < 3; x++)
                    bend[x] = weight * (length > 1e-9 ? bend[x] / length : 0) + (1 - weight) * fallback[x];
            }
            double n = Math.Sqrt(Dot(bend, bend));
            for (int x = 0; x < 3; x++)
                output[x] = TargetPosition[3 * knee + x] + step.poleDistance * bend[x] / Math.Max(n, 1e-12);
        }

        /// <summary>The part of (point - hip) square to the line from hip to ankle.</summary>
        static void Square(double[] hip, double[] ankle, double[] point, double[] output)
        {
            var line = new double[3];
            for (int x = 0; x < 3; x++)
            {
                line[x] = ankle[x] - hip[x];
                output[x] = point[x] - hip[x];
            }
            double along = Dot(output, line) / Math.Max(Dot(line, line), 1e-12);
            for (int x = 0; x < 3; x++)
                output[x] -= along * line[x];
        }

        static double[] Slice(double[] values, int at) => new[] { values[at], values[at + 1], values[at + 2] };

        static double Dot(double[] u, double[] v) => u[0] * v[0] + u[1] * v[1] + u[2] * v[2];

        static double Length(double[] f, int at) => Math.Sqrt(f[at] * f[at] + f[at + 1] * f[at + 1] + f[at + 2] * f[at + 2]);

        /// <summary>A frame's rotation (row-major for row vectors: its rows are its axes), scale divided out.</summary>
        public static RigQuaternion FrameRotation(double[] f, int at)
        {
            var m = new double[9];
            for (int axis = 0; axis < 3; axis++)
            {
                double n = Math.Max(Length(f, at + 4 * axis), 1e-12);
                for (int row = 0; row < 3; row++)
                    m[3 * row + axis] = f[at + 4 * axis + row] / n;
            }
            return RigQuaternion.FromMatrix(m);
        }

        public static void FramePosition(double[] f, int at, double[] output)
        {
            output[0] = f[at + 12];
            output[1] = f[at + 13];
            output[2] = f[at + 14];
        }
    }
    /// <summary>A small JSON reader for what JsonUtility cannot say: which keys an object has. Objects are
    /// Dictionary&lt;string, object&gt;, arrays List&lt;object&gt;, then string, double, bool and null.</summary>
    static class RigJson
    {
        public static object Parse(string text)
        {
            int at = 0;
            var value = Value(text, ref at);
            Space(text, ref at);
            if (at != text.Length)
                throw new ArgumentException($"JSON: more after the value at {at}");
            return value;
        }

        static void Space(string s, ref int at)
        {
            while (at < s.Length && char.IsWhiteSpace(s[at]))
                at++;
        }

        static object Value(string s, ref int at)
        {
            Space(s, ref at);
            if (at >= s.Length)
                throw new ArgumentException("JSON: it ends early");
            char c = s[at];
            if (c == '{' || c == '[')
            {
                bool isObject = c == '{';
                var obj = new Dictionary<string, object>();
                var list = new List<object>();
                at++;
                Space(s, ref at);
                if (at < s.Length && s[at] == (isObject ? '}' : ']'))
                {
                    at++;
                    return isObject ? (object)obj : list;
                }
                while (true)
                {
                    if (isObject)
                    {
                        Space(s, ref at);
                        string key = Text(s, ref at);
                        Space(s, ref at);
                        Expect(s, ref at, ':');
                        obj[key] = Value(s, ref at);
                    }
                    else
                        list.Add(Value(s, ref at));
                    Space(s, ref at);
                    if (at < s.Length && s[at] == ',')
                    {
                        at++;
                        continue;
                    }
                    Expect(s, ref at, isObject ? '}' : ']');
                    return isObject ? (object)obj : list;
                }
            }
            if (c == '"')
                return Text(s, ref at);
            foreach (var (word, meant) in new (string, object)[] { ("true", true), ("false", false), ("null", null) })
                if (string.CompareOrdinal(s, at, word, 0, word.Length) == 0)
                {
                    at += word.Length;
                    return meant;
                }
            int start = at;
            while (at < s.Length && "+-0123456789.eE".IndexOf(s[at]) >= 0)
                at++;
            if (at == start)
                throw new ArgumentException($"JSON: no value at {start}");
            return double.Parse(s.Substring(start, at - start), System.Globalization.CultureInfo.InvariantCulture);
        }

        static void Expect(string s, ref int at, char c)
        {
            if (at >= s.Length || s[at] != c)
                throw new ArgumentException($"JSON: {c} expected at {at}");
            at++;
        }

        static string Text(string s, ref int at)
        {
            Expect(s, ref at, '"');
            var built = new System.Text.StringBuilder();
            while (at < s.Length && s[at] != '"')
            {
                char c = s[at++];
                if (c != '\\')
                {
                    built.Append(c);
                    continue;
                }
                if (at >= s.Length)
                    break;
                char e = s[at++];
                switch (e)
                {
                    case 'n': built.Append('\n'); break;
                    case 't': built.Append('\t'); break;
                    case 'r': built.Append('\r'); break;
                    case 'b': built.Append('\b'); break;
                    case 'f': built.Append('\f'); break;
                    case 'u':
                        built.Append((char)Convert.ToInt32(s.Substring(at, 4), 16));
                        at += 4;
                        break;
                    default: built.Append(e); break;
                }
            }
            Expect(s, ref at, '"');
            return built.ToString();
        }
    }
}
