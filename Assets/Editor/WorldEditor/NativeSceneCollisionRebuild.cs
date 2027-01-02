using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FFOne.World;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    // Rebuild from the authored colliders, preserving the winding already used in game.
    // Keep baked native meshes inherited from prefabs. Embed scene geometry locally.
    public static class NativeSceneCollisionRebuild
    {
        public const string ReportRoot = "Logs/NativeSceneCollision";
        sealed class Record
        {
            public string Name, PreviousMesh, GeometrySha256;
            public bool Reversed, Enabled, Trigger, Convex, Inherited, Generated, SharedWithRenderer;
            public float[] Matrix;
            public int Vertices, Indices;
        }
        sealed class Report
        {
            public string Cell, Scene, PreviousSceneSha256;
            public int Placements, Meshes;
            public bool ReloadVerified;
            public Record[] Colliders;
        }
        static Queue<string> pending;
        static int completed, placements;
        public static bool Running => pending != null;
        public static string Status { get; private set; } = "Idle";

        public static void BeginAll()
        {
            if (Running || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play Mode and any active collision rebuild first.");
            pending = new Queue<string>(EnvironmentWorldWorkspace.TileIds());
            completed = placements = 0;
            Directory.CreateDirectory(ReportRoot);
            Status = "Queued " + pending.Count + " cells";
            EditorApplication.update += Tick;
        }

        static void Tick()
        {
            try
            {
                if (pending.Count == 0)
                {
                    Status = $"PASS: {completed} cells, {placements} native MeshColliders saved and reload-verified.";
                    File.WriteAllText(ReportRoot + "/result.txt", Status);
                    pending = null; EditorApplication.update -= Tick; Debug.Log(Status); return;
                }
                placements += RebuildCell(pending.Dequeue());
                completed++;
                Status = $"Verified {completed} cells; remaining {pending.Count}; colliders {placements}";
                File.WriteAllText(ReportRoot + "/progress.txt", Status);
                if (completed % 5 == 0) EditorUtility.UnloadUnusedAssetsImmediate();
            }
            catch (Exception error)
            {
                Status = "FAILED: " + error;
                File.WriteAllText(ReportRoot + "/result.txt", Status);
                pending = null; EditorApplication.update -= Tick; Debug.LogException(error);
            }
        }

        public static int RebuildCell(string tile)
        {
            string scenePath = EnvironmentWorldWorkspace.ScenePath(tile);
            if (!File.Exists(scenePath)) throw new FileNotFoundException("Missing authored cell", scenePath);
            var scene = SceneManager.GetSceneByPath(scenePath);
            if (scene.isLoaded) throw new InvalidOperationException("Close the cell before rebuilding: " + scenePath);
            Directory.CreateDirectory(ReportRoot + "/Before");
            string backup = ReportRoot + "/Before/" + tile + ".unity";
            if (!File.Exists(backup)) File.Copy(scenePath, backup);
            var report = new Report { Cell = tile, Scene = scenePath, PreviousSceneSha256 = Hash(File.ReadAllBytes(backup)) };
            scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            var owned = new List<Mesh>();
            try
            {
                var cell = EnvironmentCellBinding.Validate(scene, tile);
                var colliders = cell.GetComponentsInChildren<MeshCollider>(true);
                var meshes = new Dictionary<(EntityId Source, bool Convex), Mesh>();
                var authored = new HashSet<Mesh>();
                var records = new List<Record>();
                foreach (var collider in colliders)
                {
                    using var collision = new EnvironmentCellBinding.CollisionSource(collider, tile);
                    var source = collision.Mesh;
                    string sourcePath = AssetDatabase.GetAssetPath(source);
                    bool inherited = InheritsNativeMesh(collider, sourcePath);
                    // A scene can deliberately share a pre-baked surface between rendering and physics.
                    bool shared = !collision.Generated && SharesSceneMesh(collider, sourcePath);
                    var key = (source.GetEntityId(), collider.convex);
                    var mesh = source;
                    if (!collision.Generated && !inherited && !shared && !meshes.TryGetValue(key, out mesh))
                    {
                        // Only the position/index streams participate in physics.
                        // Do not copy visual materials, UVs or stale cooking data.
                        mesh = new Mesh { name = "Native collision " + source.name, indexFormat = source.indexFormat };
                        owned.Add(mesh);
                        mesh.vertices = source.vertices;
                        mesh.triangles = source.triangles;
                        mesh.RecalculateBounds();
                        NativeCollisionMeshRefinement.Refine(mesh);
                        mesh.SetPreBakeCollisionMesh(isConvex: collider.convex, preBake: true);
                        meshes.Add(key, mesh);
                    }
                    // Keep authored transforms, material, activation, trigger and
                    // behaviour bindings. Never match geometry by proximity.
                    var matrix = collider.transform.localToWorldMatrix;
                    records.Add(new Record { Name = collider.name,
                        PreviousMesh = sourcePath, Reversed = false, GeometrySha256 = GeometryHash(mesh),
                        Vertices = mesh.vertexCount, Indices = mesh.triangles.Length,
                        Matrix = Enumerable.Range(0, 16).Select(i => matrix[i]).ToArray(),
                        Enabled = collider.enabled, Trigger = collider.isTrigger, Convex = collider.convex,
                        Inherited = inherited, Generated = collision.Generated, SharedWithRenderer = shared });
                    // WaterShape owns the filter and collider together. Embedding a
                    // second mesh here would break the link on the next scene load.
                    if (collision.Generated) continue;
                    authored.Add(mesh);
                    if (inherited || shared) continue;
                    collider.sharedMesh = null;
                    collider.cookingOptions = MeshColliderCookingOptions.CookForFasterSimulation | MeshColliderCookingOptions.EnableMeshCleaning |
                        MeshColliderCookingOptions.WeldColocatedVertices | MeshColliderCookingOptions.UseFastMidphase;
                    collider.sharedMesh = mesh;
                    if (PrefabUtility.IsPartOfPrefabInstance(collider)) PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
                    EditorUtility.SetDirty(collider);
                }
                report.Placements = colliders.Length;
                report.Meshes = authored.Count + records.Count(r => r.Generated);
                report.Colliders = records.ToArray();
                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + scenePath);
            }
            finally { EditorSceneManager.CloseScene(scene, true); foreach (var mesh in owned) if (mesh) UnityEngine.Object.DestroyImmediate(mesh); }

            scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                var colliders = EnvironmentCellBinding.Validate(scene, tile).GetComponentsInChildren<MeshCollider>(true);
                if (colliders.Length != report.Colliders.Length) throw new InvalidDataException("Collider count changed after save: " + scenePath);
                for (int i = 0; i < colliders.Length; i++)
                {
                    var collider = colliders[i]; var expected = report.Colliders[i];
                    using var collision = new EnvironmentCellBinding.CollisionSource(collider, tile);
                    string meshPath = AssetDatabase.GetAssetPath(collision.Mesh);
                    if (collider.name != expected.Name || collision.Generated != expected.Generated ||
                        (expected.Inherited ? meshPath != expected.PreviousMesh || !InheritsNativeMesh(collider, meshPath)
                                            : !string.IsNullOrEmpty(meshPath)) ||
                        expected.SharedWithRenderer && !SharesSceneMesh(collider, meshPath) ||
                        !collision.Mesh.HasPreBakeCollisionMesh(collider.convex) ||
                        GeometryHash(collision.Mesh) != expected.GeometrySha256 ||
                        collider.enabled != expected.Enabled || collider.isTrigger != expected.Trigger || collider.convex != expected.Convex)
                        throw new InvalidDataException("Collider serialization mismatch: " + collider.name);
                    var matrix = collider.transform.localToWorldMatrix;
                    for (int j = 0; j < 16; j++) if (Mathf.Abs(matrix[j] - expected.Matrix[j]) > .0001f)
                        throw new InvalidDataException("Collider transform changed: " + collider.name);
                }
                report.ReloadVerified = true;
                File.WriteAllText(ReportRoot + "/" + tile + ".json", JsonConvert.SerializeObject(report, Formatting.Indented));
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
            return report.Placements;
        }

        static bool SharesSceneMesh(MeshCollider collider, string path) =>
            string.IsNullOrEmpty(path) && collider.TryGetComponent<MeshFilter>(out var filter) &&
            filter.sharedMesh == collider.sharedMesh && collider.sharedMesh.HasPreBakeCollisionMesh(collider.convex);

        static bool InheritsNativeMesh(MeshCollider collider, string path)
        {
            if (string.IsNullOrEmpty(path) || !(path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))) return false;
            var source = PrefabUtility.GetCorrespondingObjectFromSource(collider);
            return source && source.sharedMesh == collider.sharedMesh && collider.sharedMesh.HasPreBakeCollisionMesh(collider.convex);
        }

        public static string GeometryHash(Mesh mesh)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                foreach (var v in mesh.vertices) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); }
                foreach (int index in mesh.triangles) writer.Write(index);
            }
            return Hash(stream.ToArray());
        }
        static string Hash(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
    }
}
