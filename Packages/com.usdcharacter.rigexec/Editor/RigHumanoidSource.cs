// A Unity Humanoid clip as a motion source for the bake (RigMotionBake).
//
// The clip is played, in the editor, on a copy of the character's proxy skeleton (RigHumanoid) with the
// character's Avatar, through a playable graph stepped by hand: Unity retargets the clip's muscles onto
// the proxy as it would at run time, and moves the copy's root by the clip's root motion. The proxy's
// joints are the rig's own deform joints, resting where the rig's do with no rotation, so each joint's
// world rotation is already rest-relative and its world place is where the rig's joint should go: the
// source for the same bake any other skeleton's motion goes through (MotionTables/humanoid_proxy.json for
// the Biped).
// The root (its place on the floor and its turn) is the copy's, which is how Unity applies root motion;
// planted frames come from the feet (RigMotionClip.FindContacts), as Humanoid clips carry no flags.

using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace RigExec.Editor
{
    public static class RigHumanoidSource
    {
        /// <summary>The character's Humanoid Avatar: the sub-asset its importer made.</summary>
        public static Avatar AvatarOf(GameObject character)
        {
            var player = character.GetComponent<RigExecPlayer>();
            string path = player != null && player.asset != null ? AssetDatabase.GetAssetPath(player.asset) : null;
            var avatar = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAllAssetsAtPath(path).OfType<Avatar>().FirstOrDefault();
            if (avatar == null || !avatar.isHuman)
                throw new ArgumentException($"{character.name} has no Humanoid Avatar (its importer makes one when a humanoid table is beside it)");
            return avatar;
        }

        /// <summary>Play `clip` on the character's proxy and read it as a RigMotionClip for `table` (the proxy table),
        /// at the clip's own frame rate.</summary>
        public static RigMotionClip Read(GameObject character, AnimationClip clip, RigMotionTable table, RigRootMotion rootMotion)
        {
            if (!clip.humanMotion)
                throw new ArgumentException($"{clip.name} is not a Humanoid clip");
            if (table.format != "unity-humanoid")
                throw new ArgumentException($"the table reads {table.format} clips; a Humanoid clip needs a unity-humanoid table");
            var avatar = AvatarOf(character);
            var proxy = character.transform.Find(RigHumanoid.ProxyName);
            if (proxy == null)
                throw new ArgumentException($"{character.name} has no {RigHumanoid.ProxyName}");

            // A copy to play on, named as the Avatar's skeleton names its root, so the character is left alone.
            var holder = new GameObject(avatar.humanDescription.skeleton[0].name) { hideFlags = HideFlags.HideAndDontSave };
            var graph = PlayableGraph.Create("RigHumanoidSource");
            try
            {
                var copy = UnityEngine.Object.Instantiate(proxy.gameObject, holder.transform, false);
                copy.name = RigHumanoid.ProxyName;
                var bones = new Transform[table.joints.Length];
                for (int j = 0; j < bones.Length; j++)
                {
                    bones[j] = copy.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == table.joints[j]);
                    if (bones[j] == null)
                        throw new ArgumentException($"the proxy has no joint {table.joints[j]}");
                    int p = table.parents[j];
                    if (p >= 0 && bones[j].parent != bones[p])
                        throw new ArgumentException($"the table puts {table.joints[j]} under {table.joints[p]}; the proxy does not");
                }
                var animator = holder.AddComponent<Animator>();
                animator.avatar = avatar;
                animator.applyRootMotion = true;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var output = AnimationPlayableOutput.Create(graph, "clip", animator);
                var play = AnimationClipPlayable.Create(graph, clip);
                play.SetApplyFootIK(false);
                output.SetSourcePlayable(play);
                graph.Play();

                double rate = clip.frameRate > 0 ? clip.frameRate : table.frameRate;
                int frames = Math.Max(1, (int)Math.Round(clip.length * rate) + 1), joints = bones.Length;
                var rotations = new RigQuaternion[frames * joints];
                var positions = new double[3 * frames * joints];
                var root = new double[3 * frames];
                double yaw0 = 0;
                for (int f = 0; f < frames; f++)
                {
                    graph.Evaluate(f == 0 ? 0 : (float)(1 / rate));
                    for (int j = 0; j < joints; j++)
                    {
                        var q = bones[j].rotation;
                        rotations[f * joints + j] = new RigQuaternion(q.w, q.x, -q.y, -q.z);
                        var at = bones[j].position;
                        positions[3 * (f * joints + j)] = -at.x * 100;
                        positions[3 * (f * joints + j) + 1] = at.y * 100;
                        positions[3 * (f * joints + j) + 2] = at.z * 100;
                    }
                    double yaw = -holder.transform.eulerAngles.y;
                    if (f == 0)
                        yaw0 = yaw;
                    double turn = yaw - yaw0;
                    root[3 * f] = -holder.transform.position.x * 100;
                    root[3 * f + 1] = holder.transform.position.z * 100;
                    root[3 * f + 2] = turn - 360 * Math.Round(turn / 360);
                }
                var contacts = RigMotionClip.FindContacts(table, positions, rate);
                return RigMotionClip.FromFrames(table, rate, rotations, positions, contacts, root, rootMotion);
            }
            finally
            {
                graph.Destroy();
                UnityEngine.Object.DestroyImmediate(holder);
            }
        }
    }
}
