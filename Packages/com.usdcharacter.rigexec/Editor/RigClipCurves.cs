// The curves a motion clip on a character's controls is made of, for both ways a clip gets there: baked
// here from another skeleton (RigMotionBake) and imported already solved (Control, Hold, Root). One key a
// frame, straight lines between keys; a control's translate and rotate channels as its Transform's local
// position and rotation through the control's own conversion (RigControl.Local), its other channels and
// held channels as RigChannelValue curves; the travel as the generic root motion curves an Animator
// applies to the character when it applies root motion (MotionT, MotionQ).

using UnityEditor;
using UnityEngine;

namespace RigExec.Editor
{
    public static class RigClipCurves
    {
        /// <summary>One key per value, `rate` keys a second, straight lines between them.</summary>
        public static AnimationCurve Linear(float[] values, float rate)
        {
            var keys = new Keyframe[values.Length];
            for (int k = 0; k < keys.Length; k++)
            {
                float before = k > 0 ? (values[k] - values[k - 1]) * rate : 0;
                float after = k < keys.Length - 1 ? (values[k + 1] - values[k]) * rate : before;
                keys[k] = new Keyframe(k / rate, values[k], k > 0 ? before : after, after);
            }
            var curve = new AnimationCurve(keys);
            for (int k = 0; k < keys.Length; k++)
            {
                AnimationUtility.SetKeyBroken(curve, k, true);
                AnimationUtility.SetKeyLeftTangentMode(curve, k, AnimationUtility.TangentMode.Linear);
                AnimationUtility.SetKeyRightTangentMode(curve, k, AnimationUtility.TangentMode.Linear);
            }
            return curve;
        }

        /// <summary>A control's transform channels over the clip: `channels(f)` gives frame f's nine (tx .. sz, rig
        /// units). Writes local position curves when `moves`, local rotation curves when `turns`, local scale curves when
        /// `scales`, the rotation kept on one side of the quaternion sphere from frame to frame.</summary>
        public static void Control(AnimationClip clip, string path, RigControl control, int frames, float rate,
                                   System.Func<int, double[]> channels, bool moves, bool turns, bool scales = false)
        {
            var axes = new int[3];
            RigChannels.Order(control.rotationOrder, axes);
            var position = new float[3][];
            var rotation = new float[4][];
            var size = new float[3][];
            for (int c = 0; c < 4; c++)
            {
                rotation[c] = new float[frames];
                if (c < 3)
                {
                    position[c] = new float[frames];
                    size[c] = new float[frames];
                }
            }
            var previous = Quaternion.identity;
            for (int f = 0; f < frames; f++)
            {
                control.Local(channels(f), axes, out var p, out var q, out var s);
                if (f > 0 && Quaternion.Dot(q, previous) < 0)
                    q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                previous = q;
                for (int c = 0; c < 3; c++)
                {
                    position[c][f] = p[c];
                    size[c][f] = s[c];
                }
                for (int c = 0; c < 4; c++)
                    rotation[c][f] = q[c];
            }
            if (moves)
                for (int c = 0; c < 3; c++)
                    clip.SetCurve(path, typeof(Transform), "localPosition." + "xyz"[c], Linear(position[c], rate));
            if (turns)
                for (int c = 0; c < 4; c++)
                    clip.SetCurve(path, typeof(Transform), "localRotation." + "xyzw"[c], Linear(rotation[c], rate));
            if (scales)
                for (int c = 0; c < 3; c++)
                    clip.SetCurve(path, typeof(Transform), "localScale." + "xyz"[c], Linear(size[c], rate));
        }

        /// <summary>A channel field (RigChannelValue at `path`) keyed once a frame.</summary>
        public static void Field(AnimationClip clip, string path, float[] values, float rate) =>
            clip.SetCurve(path, typeof(RigChannelValue), "value", Linear(values, rate));

        /// <summary>A channel field held at `value` for the whole clip: two keys, at its start and its end.</summary>
        public static void Hold(AnimationClip clip, string path, double value, int frames, float rate)
        {
            float held = (float)value;
            clip.SetCurve(path, typeof(RigChannelValue), "value",
                          Linear(new[] { held, held }, frames > 1 ? rate / (frames - 1) : rate));
        }

        /// <summary>The travel as root motion: per frame the root's place on the floor (x, z, rig units, from the first
        /// frame) and its turn about the vertical (degrees), as the MotionT and MotionQ curves an Animator applies to the
        /// character when it applies root motion.</summary>
        public static void Root(AnimationClip clip, double[] x, double[] z, double[] turn, float rate)
        {
            int frames = x.Length;
            var t = new float[3][];
            var q = new float[4][];
            for (int c = 0; c < 4; c++)
            {
                q[c] = new float[frames];
                if (c < 3)
                    t[c] = new float[frames];
            }
            for (int f = 0; f < frames; f++)
            {
                var moved = RigSpace.TranslationOut(x[f], 0, z[f]);
                var turned = RigSpace.RotationOut(RigQuaternion.Axis(1, turn[f]));
                for (int c = 0; c < 3; c++)
                    t[c][f] = moved[c];
                for (int c = 0; c < 4; c++)
                    q[c][f] = turned[c];
            }
            for (int c = 0; c < 3; c++)
                clip.SetCurve("", typeof(Animator), "MotionT." + "xyz"[c], Linear(t[c], rate));
            for (int c = 0; c < 4; c++)
                clip.SetCurve("", typeof(Animator), "MotionQ." + "xyzw"[c], Linear(q[c], rate));
        }
    }
}
