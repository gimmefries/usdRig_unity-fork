// The sample: a scene with an imported character, a light and a camera, and a walk cycle keyed on
// the character's controls the way an animator would key them (Transforms and channel fields), so
// the clip opens in the Animation window and plays through an Animator.
//
//   Tools > RigExec > Make Sample Scene    with a .rigexec selected in the Project window
//
// The walk is written as rig channel values (centimetres, degrees) at key times and turned into
// Transform curves through the controls' own conversion (RigControl.Local), so a key holds exactly
// what the rig would be given.

using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RigExec.Editor
{
    public static class RigExecSample
    {
        public const float Cycle = 1.2f;

        // (control, attribute, values at key times 0, 1/4, 1/2, 3/4, 1 of the cycle)
        static readonly (string control, string attr, float[] values)[] Walk =
        {
            ("L_LegIK", "avars:tz", new[] { 22f, 0f, -22f, 0f, 22f }),
            ("L_LegIK", "avars:ty", new[] { 0f, 0f, 0f, 10f, 0f }),
            ("L_LegIK", "avars:rx", new[] { -12f, 0f, 15f, 0f, -12f }),
            ("R_LegIK", "avars:tz", new[] { -22f, 0f, 22f, 0f, -22f }),
            ("R_LegIK", "avars:ty", new[] { 0f, 10f, 0f, 0f, 0f }),
            ("R_LegIK", "avars:rx", new[] { 15f, 0f, -12f, 0f, 15f }),
            ("M_Body", "avars:ty", new[] { -3f, 0f, -3f, 0f, -3f }),
            ("M_Body", "avars:rz", new[] { 2.5f, 0f, -2.5f, 0f, 2.5f }),
            ("M_Body", "avars:ry", new[] { 6f, 0f, -6f, 0f, 6f }),
            ("M_Torso", "avars:rx", new[] { 6f, 4f, 6f, 4f, 6f }),
            ("M_Chest", "avars:ry", new[] { -8f, 0f, 8f, 0f, -8f }),
            // Arms in FK: ry brings an arm down to the side, rz swings it (negative forward), each
            // opposite its leg; the right side's channels are mirrored by the rig (rotationSign).
            ("L_Arm", "avars:ikfk", new[] { 0f, 0f, 0f, 0f, 0f }),
            ("R_Arm", "avars:ikfk", new[] { 0f, 0f, 0f, 0f, 0f }),
            ("L_UpArm", "avars:ry", new[] { 22f, 22f, 22f, 22f, 22f }),
            ("L_UpArm", "avars:rz", new[] { 25f, 0f, -25f, 0f, 25f }),
            ("L_LoArm", "avars:rz", new[] { -10f, -20f, -35f, -20f, -10f }),
            ("R_UpArm", "avars:ry", new[] { 22f, 22f, 22f, 22f, 22f }),
            ("R_UpArm", "avars:rz", new[] { -25f, 0f, 25f, 0f, -25f }),
            ("R_LoArm", "avars:rz", new[] { -35f, -20f, -10f, -20f, -35f }),
            ("L_UpLid", "avars:ty", new[] { 0f, 0f, -2f, 0f, 0f }),
            ("R_UpLid", "avars:ty", new[] { 0f, 0f, -2f, 0f, 0f }),
            ("M_Jaw", "avars:rx", new[] { 0f, 0f, 0f, 14f, 0f }),
        };

        /// <summary>The walk, keyed on `character`'s controls (an imported .rigexec's instance).</summary>
        public static AnimationClip WalkClip(GameObject character)
        {
            var root = character.transform.Find(RigControls.RootName);
            if (root == null)
                throw new System.ArgumentException($"{character.name} has no {RigControls.RootName}");
            var byName = new Dictionary<string, RigControl>();
            foreach (var control in root.GetComponentsInChildren<RigControl>(true))
                byName[control.name] = control;
            var clip = new AnimationClip { name = "walk", frameRate = 30 };
            var transformKeys = new Dictionary<RigControl, Dictionary<string, float[]>>();
            foreach (var (name, attr, values) in Walk)
            {
                if (!byName.TryGetValue(name, out var control))
                    throw new System.ArgumentException($"no control {name}");
                int slot = System.Array.IndexOf(RigControl.SlotAttrs, attr);
                if (slot < 0)
                {
                    var field = control.transform.Find(attr.Substring(attr.IndexOf(':') + 1));
                    if (field == null)
                        throw new System.ArgumentException($"{name} has no channel {attr}");
                    clip.SetCurve(AnimationUtility.CalculateTransformPath(field, character.transform),
                                  typeof(RigChannelValue), "value", Curve(values, v => v));
                    continue;
                }
                if (!transformKeys.TryGetValue(control, out var keyed))
                    transformKeys[control] = keyed = new Dictionary<string, float[]>();
                keyed[attr] = values;
            }
            var axes = new int[3];
            var channels = new double[RigControl.Slots];
            foreach (var pair in transformKeys)
            {
                var control = pair.Key;
                RigChannels.Order(control.rotationOrder, axes);
                int keys = 5;
                var position = new Vector3[keys];
                var rotation = new Quaternion[keys];
                for (int k = 0; k < keys; k++)
                {
                    System.Array.Copy(control.slotDefaults, channels, RigControl.Slots);
                    foreach (var keyed in pair.Value)
                        channels[System.Array.IndexOf(RigControl.SlotAttrs, keyed.Key)] = keyed.Value[k];
                    control.Local(channels, axes, out position[k], out rotation[k], out _);
                    if (k > 0 && Quaternion.Dot(rotation[k], rotation[k - 1]) < 0)
                        rotation[k] = new Quaternion(-rotation[k].x, -rotation[k].y, -rotation[k].z, -rotation[k].w);
                }
                string path = AnimationUtility.CalculateTransformPath(control.transform, character.transform);
                bool moves = false, turns = false;
                foreach (var attr in pair.Value.Keys)
                {
                    moves |= attr.StartsWith("avars:t");
                    turns |= attr.StartsWith("avars:r");
                }
                if (moves)
                    for (int c = 0; c < 3; c++)
                    {
                        int axis = c;
                        clip.SetCurve(path, typeof(Transform), "localPosition." + "xyz"[c], Curve(position, p => p[axis]));
                    }
                if (turns)
                    for (int c = 0; c < 4; c++)
                    {
                        int axis = c;
                        clip.SetCurve(path, typeof(Transform), "localRotation." + "xyzw"[c], Curve(rotation, q => q[axis]));
                    }
            }
            clip.EnsureQuaternionContinuity();
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return clip;
        }

        static AnimationCurve Curve<T>(T[] values, System.Func<T, float> component)
        {
            var keys = new Keyframe[values.Length];
            for (int k = 0; k < values.Length; k++)
                keys[k] = new Keyframe(Cycle * k / (values.Length - 1), component(values[k]));
            var curve = new AnimationCurve(keys);
            for (int k = 0; k < keys.Length; k++)
                AnimationUtility.SetKeyLeftTangentMode(curve, k, AnimationUtility.TangentMode.ClampedAuto);
            for (int k = 0; k < keys.Length; k++)
                AnimationUtility.SetKeyRightTangentMode(curve, k, AnimationUtility.TangentMode.ClampedAuto);
            return curve;
        }

        [MenuItem("Tools/RigExec/Make Sample Scene")]
        public static void MakeSampleScene()
        {
            string rigexec = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (string.IsNullOrEmpty(rigexec) || !rigexec.EndsWith(".rigexec"))
            {
                EditorUtility.DisplayDialog("RigExec", "Select an imported .rigexec in the Project window first.", "OK");
                return;
            }
            MakeSampleScene(rigexec);
        }

        [MenuItem("Tools/RigExec/Make Sample Scene", true)]
        static bool CanMakeSampleScene() => AssetDatabase.GetAssetPath(Selection.activeObject).EndsWith(".rigexec");

        /// <summary>A scene beside the asset with the character, a light, a camera and the walk on an
        /// Animator. Returns the scene's path.</summary>
        public static string MakeSampleScene(string rigexec)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(rigexec);
            string folder = Path.GetDirectoryName(rigexec).Replace('\\', '/');
            string name = Path.GetFileNameWithoutExtension(rigexec);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var character = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            var light = new GameObject("Key light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            light.shadows = LightShadows.Soft;
            light.transform.rotation = Quaternion.Euler(40, 150, 0);
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.fieldOfView = 35;
            camera.nearClipPlane = 0.05f;
            camera.transform.position = new Vector3(1.6f, 1.15f, 3.0f);
            camera.transform.LookAt(new Vector3(0, 0.92f, 0));
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.45f, 0.47f, 0.5f);
            RenderSettings.ambientEquatorColor = new Color(0.3f, 0.3f, 0.31f);
            RenderSettings.ambientGroundColor = new Color(0.15f, 0.14f, 0.13f);

            string clipPath = $"{folder}/{name}_walk.anim";
            AssetDatabase.DeleteAsset(clipPath);
            AssetDatabase.CreateAsset(WalkClip(character), clipPath);
            string controllerPath = $"{folder}/{name}_walk.controller";
            AssetDatabase.DeleteAsset(controllerPath);
            var controller = AnimatorController.CreateAnimatorControllerAtPathWithClip(
                controllerPath, AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath));
            var animator = character.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            // A clip that travels (a motion clip's root curves) moves the character; the sample walk has none.
            animator.applyRootMotion = true;
            string scenePath = $"{folder}/{name}_sample.unity";
            EditorSceneManager.SaveScene(scene, scenePath);
            AssetDatabase.SaveAssets();
            return scenePath;
        }
    }
}
