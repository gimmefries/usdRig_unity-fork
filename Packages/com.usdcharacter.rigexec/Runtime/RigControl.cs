// One animator control as a Transform. Its parent (named "<control>_space") is the space the rig
// puts the control in, which the player moves after every execute; this Transform's own local
// position, rotation and scale are the control's translate, rotate and scale channels through
// RigSpace, so Unity's move and rotate tools pose it and the Animation window and Timeline key it.
// Its other channels (ikfk, footRock, ...) are RigChannelValue children named after them.
//
// The guide is drawn as usdRig's viewport draws it (RigGuides), as a gizmo from OnDrawGizmos, which the Scene view
// lets you click to select; gizmos are editor-only and the player hides them in Play mode unless
// asked to show them. A control is a selection base, so a click on its guide selects it and not
// the root of the prefab the character is an instance of.

using UnityEngine;

namespace RigExec
{
    [DisallowMultipleComponent, SelectionBase]
    public sealed class RigControl : MonoBehaviour
    {
        /// <summary>The channels a control's Transform carries, in slot order.</summary>
        public static readonly string[] SlotAttrs =
            { "avars:tx", "avars:ty", "avars:tz", "avars:rx", "avars:ry", "avars:rz", "avars:sx", "avars:sy", "avars:sz" };

        public const int Slots = 9;

        [Tooltip("The control's path in the rig")]
        public string path;
        [Tooltip("The baked input each of tx, ty, tz, rx, ry, rz, sx, sy, sz sets; empty where the control offers none")]
        public string[] inputs = new string[Slots];
        [Tooltip("The value a slot the control does not offer stays at")]
        public double[] slotDefaults = new double[Slots];
        public bool[] hasMin = new bool[Slots], hasMax = new bool[Slots];
        public double[] min = new double[Slots], max = new double[Slots];
        public string rotationOrder = "XYZ";
        public Vector3 rotationSign = Vector3.one;
        public double unitScaleFactor = 1;
        public RigGuide guide = new RigGuide();
        [HideInInspector] public float[] guidePoints;
        [HideInInspector] public int[] guideCounts;

        [System.NonSerialized] internal RigExecPlayer player;
        [System.NonSerialized] internal int frameIndex = -1;   // into the player's control frames
        [System.NonSerialized] internal int opacityChannel = -1;

        /// <summary>The guide's opacity as usdRig's viewport computes it: its source channel's value (or one
        /// minus it), no fainter than its minimum; the authored opacity where nothing drives it.</summary>
        public float Opacity
        {
            get
            {
                if (player == null || opacityChannel < 0)
                    return guide.opacity;
                float source = (float)player.GetChannel(opacityChannel);
                return Mathf.Clamp01(Mathf.Max(guide.opacityInvert ? 1 - source : source, guide.opacityMin));
            }
        }

        /// <summary>The rule for an inactive control: a control is inactive when the channel its guide's opacity follows (an IK/FK switch) is at its
        /// inactive end, that is, at or below 0 after the guide's invert, so the control has no effect.
        /// A blend anywhere above 0 keeps it active, drawn at the rig's faded opacity.</summary>
        public static bool IsInactive(RigGuide guide, double source) =>
            !string.IsNullOrEmpty(guide.opacitySource) && (guide.opacityInvert ? 1 - source : source) <= 0;

        /// <summary>Whether this control is inactive now (IsInactive at its source's current value).</summary>
        public bool Inactive => player != null && opacityChannel >= 0 && IsInactive(guide, player.GetChannel(opacityChannel));

        /// <summary>Whether the guide is left undrawn, and so unpickable, while not selected: an inactive
        /// control unless the player shows inactive controls, or a guide whose opacity is 0. Hidden controls
        /// keep their values and keys, and a selected one is still drawn.</summary>
        public bool Hidden =>
            !guide.drawn || player == null || !player.ShowControls || (Inactive && !player.showInactiveControls) || Opacity <= 0;

        /// <summary>This control's place in the player's control frames (-1 until a player binds it).</summary>
        public int FrameIndex => frameIndex;

        public bool Offers(int slot) => !string.IsNullOrEmpty(inputs[slot]);

        public double Clamp(int slot, double value) =>
            hasMin[slot] && value < min[slot] ? min[slot] : hasMax[slot] && value > max[slot] ? max[slot] : value;

        /// <summary>The local position, rotation and scale that channels tx .. sz (rig units) make.</summary>
        public void Local(double[] channels, int[] axes, out Vector3 position, out Quaternion rotation, out Vector3 scale)
        {
            position = RigSpace.TranslationOut(channels[0] * unitScaleFactor, channels[1] * unitScaleFactor,
                                               channels[2] * unitScaleFactor);
            rotation = RigSpace.RotationOut(RigChannels.Rotation(axes, rotationSign.x, rotationSign.y, rotationSign.z,
                                                                 channels[3], channels[4], channels[5]));
            scale = new Vector3((float)channels[6], (float)channels[7], (float)channels[8]);
        }

        // Unity picks what OnDrawGizmos draws, so a guide drawn only while selected cannot be picked.
        void OnDrawGizmos()
        {
#if UNITY_EDITOR
            if (UnityEditor.Selection.Contains(gameObject))
                return;
#endif
            if (!Hidden)
                Draw(false);
        }

        void OnDrawGizmosSelected() => Draw(true);

        void Draw(bool selected)
        {
            if (player == null || frameIndex < 0 || !guide.drawn || !player.ShowControls || player.ControlFrames == null)
                return;
            var color = guide.color != null && guide.color.Length >= 3
                ? new Color(guide.color[0], guide.color[1], guide.color[2]) : Color.yellow;
            color.a = selected ? 1 : Opacity;
            Gizmos.color = selected ? Color.Lerp(color, Color.white, 0.6f) : color;
            Gizmos.matrix = player.transform.localToWorldMatrix;
            RigGuides.Draw(guide, guidePoints, guideCounts, player.ControlFrames, 16 * frameIndex);
            Gizmos.matrix = Matrix4x4.identity;
        }
    }

    /// <summary>Builds the control hierarchy an imported character carries (the importer and the tests use it).</summary>
    public static class RigControls
    {
        public const string RootName = "Controls";

        /// <summary>The space a control sits in so that, with its own local transform (position, rotation,
        /// scale), it lands on the rig's frame frames[at .. at + 16]: frame times the inverse of the local
        /// transform, as a local position, rotation and scale under the character. False for a collapsed frame.</summary>
        public static bool Space(double[] frames, int at, Vector3 position, Quaternion rotation, Vector3 scale,
                                 out Vector3 spacePosition, out Quaternion spaceRotation, out Vector3 spaceScale)
        {
            var space = RigSpace.Frame(frames, at) * Matrix4x4.TRS(position, rotation, scale).inverse;
            Vector3 x = space.GetColumn(0), y = space.GetColumn(1), z = space.GetColumn(2);
            spaceScale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
            if (Vector3.Dot(Vector3.Cross(x, y), z) < 0)
                spaceScale.x = -spaceScale.x;
            spacePosition = space.GetColumn(3);
            spaceRotation = Quaternion.identity;
            if (!(Mathf.Abs(spaceScale.x) > 1e-12f && spaceScale.y > 1e-12f && spaceScale.z > 1e-12f))
                return false;
            spaceRotation = Quaternion.LookRotation(z / spaceScale.z, y / spaceScale.y);
            return true;
        }

        /// <summary>Under `character`, a "Controls" object with, for every animator control that offers a
        /// channel the bake has an input for, "<name>_space/<name>" and a RigChannelValue child per
        /// non-transform channel. Names are the rig's control names, which are unique, so a clip's
        /// paths survive a new export. Returns the "Controls" object.</summary>
        public static Transform Build(Transform character, RigMeshFile sidecar, NativeRig rig)
        {
            var root = new GameObject(RootName).transform;
            root.SetParent(character, false);
            var axes = new int[3];
            var channels = new double[RigControl.Slots];
            var frames = new double[16 * rig.ControlCount];
            rig.ControlMatrices(frames);
            var paths = new string[rig.ControlCount];
            for (int i = 0; i < paths.Length; i++)
                paths[i] = rig.ControlPath(i);
            foreach (var entry in sidecar.controls)
            {
                if (!entry.animator)
                    continue;
                bool any = false;
                foreach (var channel in entry.channels)
                    any |= !channel.driven && rig.FindInput(channel.input) >= 0;
                if (!any)
                    continue;
                var space = new GameObject(entry.name + "_space").transform;
                space.SetParent(root, false);
                var made = new GameObject(entry.name);
                made.transform.SetParent(space, false);
                var control = made.AddComponent<RigControl>();
                control.path = entry.path;
                control.rotationOrder = string.IsNullOrEmpty(entry.rotationOrder) ? "XYZ" : entry.rotationOrder;
                if (entry.rotationSign != null && entry.rotationSign.Length == 3)
                    control.rotationSign = new Vector3((float)entry.rotationSign[0], (float)entry.rotationSign[1],
                                                       (float)entry.rotationSign[2]);
                control.unitScaleFactor = entry.unitScaleFactor > 0 ? entry.unitScaleFactor : 1;
                if (!string.IsNullOrEmpty(entry.guide))
                    control.guide = JsonUtility.FromJson<RigGuide>(entry.guide);
                control.guidePoints = entry.guidePoints;
                control.guideCounts = entry.guideCounts;
                for (int s = 0; s < RigControl.Slots; s++)
                {
                    control.inputs[s] = "";
                    control.slotDefaults[s] = s >= 6 ? 1 : 0;
                }
                foreach (var channel in entry.channels)
                {
                    int slot = System.Array.IndexOf(RigControl.SlotAttrs, channel.attr);
                    int input = channel.driven ? -1 : rig.FindInput(channel.input);
                    if (slot >= 0)
                    {
                        control.slotDefaults[slot] = input >= 0 ? rig.InputDefault(input) : channel.@default;
                        if (input < 0)
                            continue;
                        control.inputs[slot] = channel.input;
                        control.hasMin[slot] = channel.hasMin;
                        control.hasMax[slot] = channel.hasMax;
                        control.min[slot] = channel.min;
                        control.max[slot] = channel.max;
                    }
                    else if (input >= 0)
                    {
                        string attr = channel.attr.StartsWith("avars:") ? channel.attr.Substring(6) : channel.attr;
                        var field = new GameObject(attr).AddComponent<RigChannelValue>();
                        field.transform.SetParent(made.transform, false);
                        field.input = channel.input;
                        field.value = (float)rig.InputDefault(input);
                        field.hasMin = channel.hasMin;
                        field.hasMax = channel.hasMax;
                        field.min = (float)channel.min;
                        field.max = (float)channel.max;
                    }
                }
                RigChannels.Order(control.rotationOrder, axes);
                System.Array.Copy(control.slotDefaults, channels, RigControl.Slots);
                control.Local(channels, axes, out var position, out var rotation, out var scale);
                made.transform.localPosition = position;
                made.transform.localRotation = rotation;
                made.transform.localScale = scale;
                // At rest where the rig puts it, so the prefab looks right before a player has run.
                int frame = System.Array.IndexOf(paths, entry.path);
                if (frame >= 0 && Space(frames, 16 * frame, position, rotation, scale,
                                          out var atPosition, out var atRotation, out var atScale))
                {
                    space.localPosition = atPosition;
                    space.localRotation = atRotation;
                    space.localScale = atScale;
                }
            }
            return root;
        }
    }
}
