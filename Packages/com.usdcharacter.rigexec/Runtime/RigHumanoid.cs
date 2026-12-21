// A Humanoid Avatar for a fitted character, so Unity's humanoid clips can drive it.
//
// Unity's humanoid needs a bone hierarchy and a T-posed description of it. The rig has neither as
// such: its deform joints are many (five spine joints, four neck joints, finger cups) and it rests
// in an A-pose. So a proxy skeleton is built beside the controls ("HumanoidProxy", hidden): one
// Transform per joint the table names (RigHumanoidTable; MotionTables/unity_humanoid.json for the Biped),
// each parented to the nearest named joint above it, placed at the rig's rest joint in Unity space
// (RigSpace) with no rotation. That is our A-pose. The Avatar's description is the same skeleton
// with the arms turned level and the legs straight down: the T-pose Unity measures muscles from. Its
// hands are flat and open (each finger straight and in the palm's plane, the thumb straight), as Unity
// expects, so a clip's finger muscles are not read against the rig's curled rest.
// The proxy has the character's proportions, so a humanoid pose on it is a pose for our joints.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace RigExec
{
    [Serializable]
    public class RigHumanoidBone
    {
        public string human;        // a HumanBodyBones name
        public string joint;        // the rig joint (the last element of its path)
    }

    [Serializable]
    public class RigHumanoidTable
    {
        public string about;
        public string source;
        public RigHumanoidBone[] bones;

        public static RigHumanoidTable FromJson(string json)
        {
            var table = JsonUtility.FromJson<RigHumanoidTable>(json);
            if (table.bones == null || table.bones.Length == 0)
                throw new ArgumentException("a humanoid table needs bones");
            return table;
        }
    }

    public static class RigHumanoid
    {
        /// <summary>The proxy skeleton's root, a child of the character's root.</summary>
        public const string ProxyName = "HumanoidProxy";

        /// <summary>Build the proxy under `root` (the character's root, at the origin) from the rig's rest joints
        /// and make its Avatar. Throws if a joint is missing or Unity finds the Avatar not human.</summary>
        public static Avatar Build(Transform root, NativeRig rig, RigHumanoidTable table, out Transform proxy)
        {
            var rest = new double[16 * rig.JointCount];
            rig.JointMatrices(1, rest);
            var pathOf = new Dictionary<string, string>();
            var restOf = new Dictionary<string, Vector3>();
            for (int j = 0; j < rig.JointCount; j++)
            {
                string path = rig.JointPath(j);
                string name = path.Substring(path.LastIndexOf('/') + 1);
                pathOf[name] = path;
                restOf[name] = RigSpace.Point((float)rest[16 * j + 12], (float)rest[16 * j + 13], (float)rest[16 * j + 14]);
            }
            var bones = new List<RigHumanoidBone>();
            foreach (var bone in table.bones)
            {
                if (!pathOf.ContainsKey(bone.joint))
                    throw new ArgumentException($"the rig has no joint {bone.joint} (for {bone.human})");
                if (!Enum.TryParse(bone.human, out HumanBodyBones _))
                    throw new ArgumentException($"{bone.human} is not one of Unity's HumanBodyBones");
                bones.Add(bone);
            }
            // Parents first: by depth in the rig's hierarchy; each bone's parent is the nearest named joint above it.
            bones.Sort((a, b) => Depth(pathOf[a.joint]).CompareTo(Depth(pathOf[b.joint])));
            var parent = new Dictionary<string, string>();
            foreach (var bone in bones)
            {
                string best = null;
                foreach (var other in bones)
                    if (other != bone && pathOf[bone.joint].StartsWith(pathOf[other.joint] + "/", StringComparison.Ordinal) &&
                        (best == null || pathOf[other.joint].Length > pathOf[best].Length))
                        best = other.joint;
                parent[bone.joint] = best;
            }

            proxy = new GameObject(ProxyName).transform;
            proxy.SetParent(root, false);
            proxy.gameObject.hideFlags = HideFlags.HideInHierarchy;
            var made = new Dictionary<string, Transform>();
            foreach (var bone in bones)
            {
                var t = new GameObject(bone.joint).transform;
                string up = parent[bone.joint];
                t.SetParent(up == null ? proxy : made[up], false);
                t.localPosition = restOf[bone.joint] - (up == null ? Vector3.zero : restOf[up]);
                t.localRotation = Quaternion.identity;
                made[bone.joint] = t;
            }

            // The T-pose: world rotations and places, the arms then the legs straightened in turn.
            var jointOf = new Dictionary<string, string>();
            foreach (var bone in bones)
                jointOf[bone.human] = bone.joint;
            var turn = new Dictionary<string, Quaternion>();
            var place = new Dictionary<string, Vector3>();
            foreach (var bone in bones)
            {
                turn[bone.joint] = Quaternion.identity;
                place[bone.joint] = restOf[bone.joint];
            }
            Vector3 At(string human) => jointOf.TryGetValue(human, out string j) ? place[j] : Vector3.zero;
            void Straighten(string from, string to, Vector3 direction)
            {
                if (!jointOf.TryGetValue(from, out string a) || !jointOf.TryGetValue(to, out string b) || direction == Vector3.zero)
                    return;
                var r = Quaternion.FromToRotation(place[b] - place[a], direction);
                foreach (var bone in bones)
                    if (bone.joint == a || pathOf[bone.joint].StartsWith(pathOf[a] + "/", StringComparison.Ordinal))
                    {
                        turn[bone.joint] = r * turn[bone.joint];
                        place[bone.joint] = place[a] + r * (place[bone.joint] - place[a]);
                    }
            }
            foreach (var (side, outward) in new[] { ("Left", Vector3.left), ("Right", Vector3.right) })
            {
                Straighten(side + "UpperArm", side + "LowerArm", outward);
                Straighten(side + "LowerArm", side + "Hand", outward);
                Straighten(side + "Hand", side + "MiddleProximal", outward);
                // The hand flat and open: each finger's first bone laid in the palm (keeping its spread), the
                // bones after it straight on from it.
                var palm = Vector3.Cross(At(side + "IndexProximal") - At(side + "LittleProximal"),
                                         At(side + "MiddleProximal") - At(side + "Hand")).normalized;
                foreach (var finger in new[] { "Index", "Middle", "Ring", "Little" })
                {
                    Straighten(side + finger + "Proximal", side + finger + "Intermediate",
                               Vector3.ProjectOnPlane(At(side + finger + "Intermediate") - At(side + finger + "Proximal"), palm));
                    Straighten(side + finger + "Intermediate", side + finger + "Distal",
                               At(side + finger + "Intermediate") - At(side + finger + "Proximal"));
                }
                Straighten(side + "ThumbIntermediate", side + "ThumbDistal", At(side + "ThumbIntermediate") - At(side + "ThumbProximal"));
                Straighten(side + "UpperLeg", side + "LowerLeg", Vector3.down);
                Straighten(side + "LowerLeg", side + "Foot", Vector3.down);
            }

            var skeleton = new List<SkeletonBone>
            {
                new SkeletonBone { name = root.name, position = Vector3.zero, rotation = Quaternion.identity, scale = Vector3.one },
                new SkeletonBone { name = ProxyName, position = Vector3.zero, rotation = Quaternion.identity, scale = Vector3.one },
            };
            var human = new List<HumanBone>();
            foreach (var bone in bones)
            {
                string up = parent[bone.joint];
                skeleton.Add(new SkeletonBone
                {
                    name = bone.joint, position = made[bone.joint].localPosition, scale = Vector3.one,
                    rotation = up == null ? turn[bone.joint] : Quaternion.Inverse(turn[up]) * turn[bone.joint],
                });
                var limit = new HumanLimit { useDefaultValues = true };
                // The Avatar names human bones as HumanTrait does ("Left Thumb Proximal"), in HumanBodyBones' order.
                string humanName = HumanTrait.BoneName[(int)Enum.Parse<HumanBodyBones>(bone.human)];
                human.Add(new HumanBone { boneName = bone.joint, humanName = humanName, limit = limit });
            }
            var description = new HumanDescription
            {
                human = human.ToArray(), skeleton = skeleton.ToArray(), upperArmTwist = 0.5f, lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f, lowerLegTwist = 0.5f, armStretch = 0.05f, legStretch = 0.05f, feetSpacing = 0f,
                hasTranslationDoF = false,
            };
            var avatar = AvatarBuilder.BuildHumanAvatar(root.gameObject, description);
            avatar.name = root.name + "Avatar";
            if (!avatar.isValid || !avatar.isHuman)
                throw new InvalidOperationException($"Unity did not take {root.name}'s proxy skeleton as a human");
            return avatar;
        }

        static int Depth(string path) => path.Split('/').Length;
    }
}
