// What an imported motion clip file (.rigmotion) says about its clip, kept beside the clip in the import:
// the record (what it was made with: RigMotionRecord), the character it was imported for, and whether
// the clip carries its travel as root motion. RigMotionBake.ReadRecord reads it, and the importer's
// Inspector shows it.

using UnityEngine;

namespace RigExec
{
    public sealed class RigMotionInfo : ScriptableObject
    {
        public RigMotionRecord record = new RigMotionRecord();
        [Tooltip("The character's .rigexec the clip's curves were made for")]
        public string character;
        [Tooltip("The clip carries its travel as root motion (MotionT, MotionQ)")]
        public bool rootMotion;
        [Tooltip("The travel's length (rig units) and mean speed (rig units a second), as the file gives them")]
        public double travelDistance, travelSpeed;
        [Tooltip("How many of the file's controls and held channels became curves")]
        public int controls, holds;
    }
}
