using System.Linq;
using FFOne.Content;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.VFX;

namespace FFOne.Editor
{
    // Painting a previously clean tile only dirties TerrainData. Add the scene's
    // emitter on that first stroke, even if the scene itself was still clean.
    [InitializeOnLoad]
    static class WorldSporeAuthoring
    {
        static WorldSporeAuthoring()
        {
            TerrainCallbacks.textureChanged += Painted;
            EditorSceneManager.sceneSaving += Saving;
        }

        static bool IsTile(Scene scene) =>
            !EditorApplication.isPlayingOrWillChangePlaymode && scene.isLoaded &&
            !EditorSceneManager.IsPreviewScene(scene) && WorldTileReference.TryParse(scene.name, out _) &&
            scene.path == EnvironmentWorldWorkspace.ScenePath(scene.name);

        static void Painted(Terrain terrain, string texture, RectInt region, bool synced)
        {
            if (texture != TerrainData.AlphamapTextureName || !terrain || !IsTile(terrain.gameObject.scene)) return;
            if (HasPoisonLayer(terrain)) EnsureEmitter(terrain.gameObject.scene, terrain.transform.position);
        }

        static bool HasPoisonLayer(Terrain terrain)
        {
            var poison = ContentAssets.Load<Texture2D>(SurfaceInfection.PoisonTexture);
            return poison && terrain.terrainData &&
                terrain.terrainData.terrainLayers.Any(layer => layer && layer.diffuseTexture == poison);
        }

        static void Saving(Scene scene, string path)
        {
            if (!IsTile(scene)) return;
            var terrain = scene.GetComponentInChildren<Terrain>(true);
            if (!terrain) return;
            if (HasPoisonLayer(terrain) || scene.GetComponentsInChildren<MeshCollider>(true)
                .Any(mesh => mesh.gameObject.layer == SurfaceInfection.FusionMatterLayer))
                EnsureEmitter(scene, terrain.transform.position);
        }

        static void EnsureEmitter(Scene scene, Vector3 position)
        {
            var graph = AssetDatabase.LoadAssetAtPath<VisualEffectAsset>("Assets/Rendering/Effects/InfectedSpores.vfx");
            if (!graph || scene.GetComponentsInChildren<VisualEffect>(true).Any(effect => effect.visualEffectAsset == graph))
                return;
            var root = ObjectFactory.CreateGameObject(scene, HideFlags.None, graph.name);
            root.transform.position = position;
            var effect = root.AddComponent<VisualEffect>();
            effect.enabled = false;
            effect.visualEffectAsset = graph;
            var emitter = root.AddComponent<WorldAmbientEffect>();
            using var serialized = new SerializedObject(emitter);
            serialized.FindProperty("requireInfection").boolValue = true;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Undo.RegisterCreatedObjectUndo(root, "Add infected spores");
            EditorSceneManager.MarkSceneDirty(scene);
        }
    }
}
