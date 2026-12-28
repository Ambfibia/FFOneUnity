#if UNITY_EDITOR || DEBUG
using System;
using System.Collections;
using System.Linq;
using FFOne.World;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace FFOne.Content
{
    /// <summary>Opt-in player validation of real bundles, without connecting to a server.</summary>
    public sealed class ContentLayoutSmoke : MonoBehaviour
    {
        bool checkCatalog;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Run()
        {
            if (!Debug.isDebugBuild) return;
            var args = Environment.GetCommandLineArgs();
            bool full = args.Contains("--content-layout-smoke");
            if (!full && !args.Contains("--world-cell-unload-smoke")) return;
            new GameObject("Content layout smoke").AddComponent<ContentLayoutSmoke>().checkCatalog = full;
        }

        IEnumerator Start()
        {
            yield return null;
            WorldTileReference reference;
            AsyncOperationHandle<UnityEngine.ResourceManagement.ResourceProviders.SceneInstance> lease;
            try
            {
                if (checkCatalog) ValidateCatalog();
                var catalog = ContentAssets.Load<WorldCatalog>("World/Catalog");
                Require(catalog, "world definition");
                reference = catalog.Tiles.First(t => t.Visuals > 0 && t.Colliders > 0);
                lease = Addressables.LoadSceneAsync(reference.SceneAddress, LoadSceneMode.Additive);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                Application.Quit(1);
                yield break;
            }

            yield return lease;
            if (lease.Status != AsyncOperationStatus.Succeeded)
            {
                Debug.LogError($"Cannot load cell {reference.Id}: {lease.OperationException}");
                Addressables.Release(lease);
                Application.Quit(1);
                yield break;
            }

            bool passed = false;
            Mesh[] embedded = Array.Empty<Mesh>();
            try
            {
                var cell = lease.Result.Scene.GetRootGameObjects().Single().GetComponent<EnvironmentCellBehaviour>();
                Require(cell, reference.Id);
                Require(cell.Definition, "cell definition");
                if (cell.TileId != reference.Id || cell.Definition.SceneAddress != reference.SceneAddress ||
                    cell.Bindings.Count(b => b.Visual) != reference.Visuals ||
                    cell.Bindings.Count(b => !b.Visual) != reference.Colliders)
                    throw new InvalidOperationException("Cell does not match the catalog: " + reference.Id);
                var terrain = cell.GetComponentInChildren<FFOne.Runtime.World.WorldTerrainParameters>(true);
                Require(terrain, "terrain");
                Require(terrain.GetComponent<MeshCollider>(), "terrain collider");
                foreach (var binding in cell.Bindings)
                {
                    Require(binding.Target, binding.LegacyId);
                    if (!binding.Visual) Require(binding.Target.GetComponent<Collider>(), binding.LegacyId);
                }
                var colliders = cell.GetComponentsInChildren<MeshCollider>(true);
                foreach (var collider in colliders)
                    Require(collider.sharedMesh, collider.name);
                // Terrain and prefab meshes can be shared. Only scene-embedded
                // geometry must disappear without an unused-asset sweep.
                embedded = colliders.Select(c => c.sharedMesh).Distinct()
                    .Where(mesh => mesh.name.StartsWith("Native collision ", StringComparison.Ordinal)).ToArray();
                if (embedded.Length == 0)
                    throw new InvalidOperationException("The selected cell has no embedded collision mesh to test.");
                foreach (var renderer in cell.GetComponentsInChildren<Renderer>(true))
                    foreach (var material in renderer.sharedMaterials) Require(material, renderer.name);
                passed = true;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
            }
            yield return WorldStreamer.UnloadCellScene(lease);
            int retained = embedded.Count(mesh => mesh);
            if (retained > 0)
            {
                Debug.LogError($"Unloading {reference.Id} retained {retained} of {embedded.Length} embedded collision meshes.");
                passed = false;
            }
            if (passed)
                Debug.Log($"WORLD CELL UNLOAD SMOKE PASSED: released {embedded.Length} embedded collision meshes from {reference.Id}.");
            if (passed && checkCatalog)
                Debug.Log("CONTENT LAYOUT PLAYER SMOKE PASSED: catalogs, UI, audio, character, world terrain, placements and collision dependencies.");
            Application.Quit(passed ? 0 : 1);
        }

        static void ValidateCatalog()
        {
            Debug.Log("CONTENT LAYOUT PLAYER SMOKE STARTED");
            Require(ContentAssets.Load<NativeContentCatalog>("NativeContent"),"native catalog");
            Require(ContentAssets.Load<VisualTreeAsset>("ui/views/Login"),"login view");
            Require(ContentAssets.Load<AudioClip>("audio/music/00_main_theme"),"music");
            RequireSharedAsset<AudioClip>("audio/voice/ru/ben/ben_tut09", "audio/voice/ru/ben/tut09");
            RequireSharedAsset<Texture2D>("ui/en/user-equip/colthback", "ui/en/user-equip/clothes-panel");
            const string fusions = "NativeEditable/characters/fusions/";
            RequireSharedAsset<Mesh>(fusions + "fusion_belladonnaphase1/fusion_butterdonnaPhase1/mesh_3248731750086532041",
                fusions + "fusion_belladonna/fusion_butterdonna/mesh_3248731750086532041");
            var model=NativeModelAssets.Load("characters/mobs/mob_almonster/mob_almonster");
            Require(model,"published mob");
            if(model.GetComponentsInChildren<Renderer>(true).Length==0)throw new InvalidOperationException("Published mob has no renderers");
            var models=ContentAssets.Load<NativeModelCatalog>("NativeEditable/Index");
            Require(models,"model catalog");
            var nanos=models.Bindings.Where(b=>b.OriginalResource.StartsWith("characters/nanos/",StringComparison.Ordinal) || b.OriginalResource.StartsWith("characters/nano/",StringComparison.Ordinal)).ToArray();
            if(nanos.Length!=69)throw new InvalidOperationException("Expected 69 accepted Nano model identities");
            foreach(var nano in nanos)
            {
                var prefab=NativeModelAssets.Load(nano.OriginalResource);Require(prefab,nano.OriginalResource);
                var renderers=prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if(renderers.Length==0 || renderers.Any(r=>!r.sharedMesh || r.sharedMaterials.Any(m=>!m)))
                    throw new InvalidOperationException("Missing Nano render dependency: "+nano.OriginalResource);
            }
            Debug.Log("CONTENT NANO MODELS PASSED: "+nanos.Length+" stable identities");
        }

        static void Require(UnityEngine.Object asset,string label)
        {
            if(!asset)throw new InvalidOperationException("Missing content: "+label);
        }
        static void RequireSharedAsset<T>(string alias, string primary) where T : UnityEngine.Object
        {
            var shared = ContentAssets.Load<T>(primary);
            Require(shared, primary);
            if (ContentAssets.Load<T>(alias) != shared)
                throw new InvalidOperationException("Shared asset alias does not load its primary asset: " + alias);
        }
    }
}
#endif
