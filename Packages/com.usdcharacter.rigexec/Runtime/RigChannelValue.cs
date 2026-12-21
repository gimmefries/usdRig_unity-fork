// A control channel that is not a transform (ikfk, footRock, stretch, ...): an animatable field on a
// child of its control named after it. Values outside the rig's hard range are held at its ends.

using UnityEngine;

namespace RigExec
{
    [DisallowMultipleComponent]
    public sealed class RigChannelValue : MonoBehaviour
    {
        [Tooltip("The channel's value, in the rig's own units")]
        public float value;
        [Tooltip("The baked input it sets")]
        public string input;
        public bool hasMin, hasMax;
        public float min, max;

        public float Clamp(float v) => hasMin && v < min ? min : hasMax && v > max ? max : v;

        void OnValidate() => value = Clamp(value);
    }
}
