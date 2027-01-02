using System;
using System.Linq;
using GLTFast;
using GLTFast.Addons;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace FFOne.Editor
{
    // glTFast recreates the mesh sub-assets on every import. Set the build
    // flag before Unity serializes them, leaving the source GLB intact.
    public sealed class NativeGltfCollisionImport : AssetPostprocessor
    {
        const string Bake = "FFOne.PreBakeTriangleCollision=";
        const string Refine = "FFOne.RefineTriangleCollision=";
        static readonly CollisionAddon addon = new CollisionAddon();

        [InitializeOnLoadMethod]
        static void Register() => ImportAddonRegistry.RegisterImportAddon(addon);

        internal static Mesh ForCollider(Mesh source)
        {
            if (!source || source.HasPreBakeCollisionMesh(false) || !AssetDatabase.IsSubAsset(source)) return source;
            var path = AssetDatabase.GetAssetPath(source);
            var importer = AssetImporter.GetAtPath(path);
            if (!importer || importer.userData != Refine + source.name) return source;
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>()
                .Single(mesh => mesh.name == CollisionName(source));
        }

        static string CollisionName(Mesh source) => source.name + " (collision)";

        void OnPreprocessAsset()
        {
            if (!assetPath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) return;
            var settings = assetImporter.userData;
            addon.Pending = null;
            if (string.IsNullOrEmpty(settings)) return;
            if (settings.StartsWith(Bake, StringComparison.Ordinal))
                addon.Pending = new CollisionInstance(settings.Substring(Bake.Length), null);
            else if (settings.StartsWith(Refine, StringComparison.Ordinal))
                addon.Pending = new CollisionInstance(settings.Substring(Refine.Length), context);
        }

        // glTFast constructs one GltfImport synchronously after preprocessing.
        // Transfer the selection to that import before it loads dependencies.
        sealed class CollisionAddon : ImportAddon
        {
            public CollisionInstance Pending;

            public override void CreateImportInstance(GltfImportBase gltfImport)
            {
                var instance = Pending;
                Pending = null;
                instance?.Inject(gltfImport);
            }
        }

        sealed class CollisionInstance : ImportAddonInstance
        {
            readonly string meshName;
            readonly AssetImportContext refinedContext;
            GltfImportBase gltf;

            public CollisionInstance(string meshName, AssetImportContext refinedContext)
            {
                this.meshName = meshName;
                this.refinedContext = refinedContext;
            }

            public override void Inject(GltfImportBase gltfImport)
            {
                gltf = gltfImport;
                gltf.AddImportAddonInstance(this);
            }

            public override void Inject(IInstantiator instantiator)
            {
                if (gltf == null) return;
                foreach (var mesh in gltf.Meshes)
                {
                    if (!mesh || mesh.name != meshName) continue;
                    var collision = mesh;
                    if (refinedContext != null)
                    {
                        // Only the physics mesh can be split. The renderer keeps
                        // the original vertex attributes, indices and local ID.
                        collision = new Mesh();
                        try
                        {
                            collision.name = CollisionName(mesh);
                            collision.indexFormat = mesh.indexFormat;
                            collision.vertices = mesh.vertices;
                            collision.triangles = mesh.triangles;
                            NativeCollisionMeshRefinement.Refine(collision);
                            refinedContext.AddObjectToAsset("FFOne/Collision/" + meshName, collision);
                        }
                        catch
                        {
                            UnityEngine.Object.DestroyImmediate(collision);
                            throw;
                        }
                    }
                    collision.SetPreBakeCollisionMesh(isConvex: false, preBake: true);
                    gltf = null;
                    return;
                }
            }

            public override bool SupportsGltfExtension(string extensionName) => false;
            public override void Dispose() => gltf = null;
        }
    }
}
