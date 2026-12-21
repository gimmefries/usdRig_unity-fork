// The example project's one setup step: the Universal Render Pipeline's settings (made once, kept in
// Assets/Settings) and the sample scene, Assets/Biped/Biped_sample.unity: the Biped, a floor, a light,
// a camera and a walk cycle keyed on its controls (RigExecSample in the package).
//
//   Tools > RigExec > Rebuild Example Scene        after prepare_biped.bat has written new rig data
//   Unity.exe -batchmode -projectPath <this> -executeMethod RigExecBipedSetup.Run -quit
//
// The project opens on the sample scene the first time it is opened in an editor session with nothing else open.

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[InitializeOnLoad]
public static class RigExecBipedSetup
{
    const string Rig = "Assets/Biped/Biped.rigexec";
    const string Scene = "Assets/Biped/Biped_sample.unity";
    const string Settings = "Assets/Settings";

    static RigExecBipedSetup()
    {
        if (Application.isBatchMode || SessionState.GetBool("RigExecBipedOpened", false))
            return;
        SessionState.SetBool("RigExecBipedOpened", true);
        EditorApplication.delayCall += () =>
        {
            if (string.IsNullOrEmpty(EditorSceneManager.GetActiveScene().path) && AssetDatabase.LoadMainAssetAtPath(Scene) != null)
                EditorSceneManager.OpenScene(Scene);
        };
    }

    [MenuItem("Tools/RigExec/Rebuild Example Scene")]
    public static void Rebuild()
    {
        Pipeline();
        // Imported before the pipeline was set, the materials would be the built-in pipeline's.
        AssetDatabase.ImportAsset(Rig, ImportAssetOptions.ForceUpdate);
        string scene = RigExec.Editor.RigExecSample.MakeSampleScene(Rig);
        var opened = EditorSceneManager.OpenScene(scene);
        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "Floor";
        floor.transform.localScale = new Vector3(0.6f, 1f, 0.6f);
        EditorSceneManager.SaveScene(opened);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(scene, true) };
        AssetDatabase.SaveAssets();
    }

    /// <summary>For batch mode: the pipeline and the scene, then exit with 0, or 1 on any error.</summary>
    public static void Run()
    {
        try
        {
            Rebuild();
            Debug.Log("RigExecBiped: set up " + Scene);
            EditorApplication.Exit(0);
        }
        catch (System.Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>The Universal Render Pipeline asset and its renderer, made once, used by every quality level.</summary>
    static void Pipeline()
    {
        string path = Settings + "/URP.asset";
        var asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(path);
        if (asset == null)
        {
            AssetDatabase.CreateFolder("Assets", "Settings");
            var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(renderer, Settings + "/URP_Renderer.asset");
            asset = UniversalRenderPipelineAsset.Create(renderer);
            AssetDatabase.CreateAsset(asset, path);
        }
        GraphicsSettings.defaultRenderPipeline = asset;
        for (int level = 0; level < QualitySettings.names.Length; level++)
        {
            QualitySettings.SetQualityLevel(level, false);
            QualitySettings.renderPipeline = asset;
        }
        AssetDatabase.SaveAssets();
    }
}
