// Imports a baked rig (.rigexec) with the sidecar written beside it (.rigmesh) as a prefab: the
// character's root with its player, one material per slot of the model (in the slot's colour,
// roughness and metallic when the sidecar carries them, and its base colour image where the sidecar names one
// beside it), and the animator controls (RigControls.Build). The rig's and the sidecar's bytes are kept in the imported
// asset (RigExecAsset), so the player opens them from memory in the editor and in a built player.
//
// Everything in the prefab is named after the rig (the file's name for the root, control and
// channel names under "Controls"), and the importer adds objects in the rig's own order, so a new
// export of the same rig imports to the same names and paths: clips and scene overrides that point
// into it keep working.
//
// Where a humanoid table sits beside the file (<name>.humanoid.json, which the rig preparation writes
// for rigs that have one), the import also builds the hidden proxy skeleton and its Humanoid
// Avatar (RigHumanoid), the Avatar a sub-asset named "<name>Avatar". It is built here rather than by
// a command because it is a few dozen Transforms and one AvatarBuilder call, and an Avatar that comes
// with the character is one nobody has to remember to make again after a new export.

using System.Collections.Generic;
using System.IO;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;

namespace RigExec.Editor
{
    [ScriptedImporter(5, "rigexec")]
    public sealed class RigExecImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            string sidecarPath = Path.ChangeExtension(ctx.assetPath, ".rigmesh");
            ctx.DependsOnSourceAsset(sidecarPath);
            if (!File.Exists(sidecarPath))
            {
                ctx.LogImportError($"{ctx.assetPath}: no sidecar {sidecarPath} beside it (the rig preparation writes both)");
                return;
            }
            string name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            var asset = ScriptableObject.CreateInstance<RigExecAsset>();
            asset.name = name;
            asset.rigexec = File.ReadAllBytes(ctx.assetPath);
            asset.sidecar = File.ReadAllBytes(sidecarPath);
            ctx.AddObjectToAsset("rig", asset);

            var root = new GameObject(name);
            var player = root.AddComponent<RigExecPlayer>();
            player.asset = asset;
            RigMeshFile sidecar;
            try
            {
                sidecar = asset.ReadSidecar();
            }
            catch (RigFilesException refused)
            {
                Refused(ctx, asset, root, refused.Message);
                return;
            }
            var slots = new List<Material>();
            var shader = DefaultShader();
            var first = sidecar.meshes.Length > 0 ? sidecar.meshes[0] : null;
            string[] names = first != null ? first.materials : new string[0];
            for (int s = 0; s < names.Length; s++)
            {
                var material = new Material(shader) { name = names[s] };
                Surface(material, first, s);
                Texture(ctx, material, first, s);
                ctx.AddObjectToAsset("material/" + names[s], material);
                slots.Add(material);
            }
            player.materials = slots.ToArray();
            string humanoidPath = Path.ChangeExtension(ctx.assetPath, null) + ".humanoid.json";
            // Files made with another usdRig import as the character without its controls: the player then says
            // why in its inspector, and the import says it once here (a warning, so the asset still imports).
            string problem = RigFiles.SidecarProblem(sidecar, name);
            NativeRig rig = null;
            if (problem == null)
            {
                try
                {
                    rig = new NativeRig(asset.rigexec, ctx.assetPath);
                }
                catch (RigFilesException refused)
                {
                    problem = refused.Message;
                }
            }
            if (problem != null)
            {
                Refused(ctx, asset, root, problem);
                return;
            }
            using (rig)
            {
                RigControls.Build(root.transform, sidecar, rig);
                if (File.Exists(humanoidPath))
                {
                    ctx.DependsOnSourceAsset(humanoidPath);
                    try
                    {
                        var avatar = RigHumanoid.Build(root.transform, rig, RigHumanoidTable.FromJson(File.ReadAllText(humanoidPath)), out _);
                        ctx.AddObjectToAsset("avatar", avatar);
                    }
                    catch (System.Exception error)
                    {
                        ctx.LogImportWarning($"{ctx.assetPath}: no Humanoid Avatar: {error.Message}");
                        var proxy = root.transform.Find(RigHumanoid.ProxyName);
                        if (proxy != null)
                            Object.DestroyImmediate(proxy.gameObject);
                    }
                }
                else
                    Debug.Log($"{ctx.assetPath}: no humanoid table {humanoidPath} beside it, so no Humanoid Avatar");
            }
            ctx.AddObjectToAsset("character", root);
            ctx.SetMainObject(root);
        }

        // The character without its controls, and why, said once.
        static void Refused(AssetImportContext ctx, RigExecAsset asset, GameObject root, string problem)
        {
            asset.problem = problem;
            ctx.LogImportWarning($"{ctx.assetPath}: {problem}");
            ctx.AddObjectToAsset("character", root);
            ctx.SetMainObject(root);
        }

        /// <summary>Slot `s`'s colour, roughness and metallic from the sidecar, where it carries them, on the
        /// properties URP's Lit and the built-in Standard shader share by name.</summary>
        static void Surface(Material material, RigMeshEntry entry, int s)
        {
            if (entry == null || entry.materialColors == null || entry.materialColors.Length < 4 * (s + 1))
                return;
            var c = entry.materialColors;
            material.color = new Color(c[4 * s], c[4 * s + 1], c[4 * s + 2], 1f);
            if (entry.materialRoughness != null && s < entry.materialRoughness.Length)
            {
                float smoothness = 1f - entry.materialRoughness[s];
                if (material.HasProperty("_Smoothness"))
                    material.SetFloat("_Smoothness", smoothness);
                if (material.HasProperty("_Glossiness"))
                    material.SetFloat("_Glossiness", smoothness);
            }
            if (entry.materialMetallic != null && s < entry.materialMetallic.Length && material.HasProperty("_Metallic"))
                material.SetFloat("_Metallic", entry.materialMetallic[s]);
        }

        /// <summary>Slot `s`'s base colour image, where the sidecar names one: a texture beside the .rigexec, imported by
        /// Unity, set as the material's main texture (URP Lit's base map, the built-in Standard shader's albedo).</summary>
        static void Texture(AssetImportContext ctx, Material material, RigMeshEntry entry, int s)
        {
            if (entry == null || entry.materialTextures == null || s >= entry.materialTextures.Length ||
                string.IsNullOrEmpty(entry.materialTextures[s]))
                return;
            string path = Path.GetDirectoryName(ctx.assetPath).Replace('\\', '/') + "/" + entry.materialTextures[s];
            ctx.DependsOnArtifact(path);
            var texture = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (texture == null)
            {
                ctx.LogImportWarning($"{ctx.assetPath}: no texture {path} for the material {material.name}; copy it in beside the .rigexec");
                return;
            }
            material.mainTexture = texture;
        }

        static Shader DefaultShader()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            if (pipeline != null && pipeline.defaultMaterial != null)
                return pipeline.defaultMaterial.shader;
            return Shader.Find("Standard");
        }
    }
}
