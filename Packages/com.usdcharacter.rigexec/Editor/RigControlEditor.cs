// A control's Inspector: its channels that are not a transform (ikfk, footRoll, space, ...) as
// fields on the control itself, so they need not be found as children in the Hierarchy. Each is the
// "value" of the RigChannelValue child named after it, edited as that property, so the Animation
// window records it and a prefab instance shows it as an override. The rig's own data about the
// control (path, inputs, limits) is folded away below.

using UnityEditor;
using UnityEngine;

namespace RigExec.Editor
{
    [CustomEditor(typeof(RigControl))]
    sealed class RigControlEditor : UnityEditor.Editor
    {
        bool showData;

        public override void OnInspectorGUI()
        {
            var control = (RigControl)target;
            if (control.Inactive)
                EditorGUILayout.HelpBox("This control has no effect now: its IK/FK switch is on the other side.", MessageType.Info);
            int shown = 0;
            foreach (Transform child in control.transform)
            {
                var channel = child.GetComponent<RigChannelValue>();
                if (channel == null)
                    continue;
                if (shown++ == 0)
                    EditorGUILayout.LabelField("Channels", EditorStyles.boldLabel);
                var serialized = new SerializedObject(channel);
                var value = serialized.FindProperty("value");
                var label = new GUIContent(child.name, channel.input);
                if (channel.hasMin && channel.hasMax && channel.max > channel.min)
                    EditorGUILayout.Slider(value, channel.min, channel.max, label);
                else
                    EditorGUILayout.PropertyField(value, label);
                serialized.ApplyModifiedProperties();
            }
            if (shown == 0)
                EditorGUILayout.LabelField("No channels beyond position, rotation and scale.", EditorStyles.miniLabel);
            EditorGUILayout.Space();
            showData = EditorGUILayout.Foldout(showData, "Rig data", true);
            if (showData)
                using (new EditorGUI.DisabledScope(true))
                    DrawDefaultInspector();
        }
    }
}
