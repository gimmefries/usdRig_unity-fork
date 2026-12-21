// What a person sees about the usdRig behind a character, in the two places they look at one: the
// player component on the character in the scene (its inspector), and the .rigexec asset in the
// Project window (its importer's inspector). Both name the usdRig commit and .rigexec format the
// package's native library plays (RigBuild, asked of the library), and say in words when the
// character's files were made with another usdRig and must be exported again (RigFiles).

using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace RigExec.Editor
{
    [CustomEditor(typeof(RigExecPlayer))]
    public sealed class RigExecPlayerEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var player = (RigExecPlayer)target;
            if (player.Problem != null)
                EditorGUILayout.HelpBox(player.Problem, MessageType.Error);
            EditorGUILayout.LabelField("Plays", RigBuild.Describe(), EditorStyles.miniLabel);
            DrawDefaultInspector();
        }
    }

    [CustomEditor(typeof(RigExecImporter))]
    public sealed class RigExecImporterEditor : ScriptedImporterEditor
    {
        public override void OnInspectorGUI()
        {
            var importer = (RigExecImporter)target;
            string problem = Check(importer.assetPath);
            if (problem != null)
                EditorGUILayout.HelpBox(problem, MessageType.Error);
            EditorGUILayout.LabelField("Package plays", RigBuild.Describe(), EditorStyles.miniLabel);
            ApplyRevertGUI();
        }

        /// <summary>Why the imported character cannot be played, as its import found; null when it can (or when
        /// nothing was imported).</summary>
        static string Check(string assetPath)
        {
            var asset = AssetDatabase.LoadAssetAtPath<RigExecAsset>(assetPath);
            return asset != null ? asset.problem : null;
        }
    }
}
