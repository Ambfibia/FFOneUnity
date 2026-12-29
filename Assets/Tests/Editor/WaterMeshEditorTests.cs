using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WaterMeshEditorTests
    {
        [TestCase(0f)]
        [TestCase(8f)]
        public void RefinedColliderFollowsTheVisibleTriangleAcrossDragsAndUndo(float radius)
        {
            var root = new GameObject("Pool");
            var body = new GameObject("Collision");
            body.transform.SetParent(root.transform, false);
            body.transform.localPosition = Vector3.right;
            var surface = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.forward * 16, Vector3.right * 16 },
                triangles = new[] { 0, 1, 2 }
            };
            // 3 splits edge 0–2, 4 lies inside the top triangle, 5–7 are on a lower floor.
            var physical = new Mesh
            {
                vertices = new[]
                {
                    Vector3.left, new Vector3(-1, 0, 16), Vector3.right * 15, Vector3.right * 7,
                    new Vector3(3, 0, 4), new Vector3(3, -16, 4), new Vector3(3, -16, 5), new Vector3(4, -16, 4)
                },
                triangles = new[] { 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4, 5, 6, 7 }
            };
            Mesh rendered = null, collision = null;
            try
            {
                var filter = root.AddComponent<MeshFilter>();
                filter.sharedMesh = surface;
                var collider = body.AddComponent<MeshCollider>();
                collider.sharedMesh = physical;
                var shape = root.AddComponent<WaterShape>();
                shape.Shape = WaterShape.Kind.Authored;
                shape.SurfaceCollider = collider;
                var editor = new WaterMeshEditor();
                Undo.IncrementCurrentGroup();
                editor.Move(shape, Vector3.zero, Vector3.up, radius);
                rendered = filter.sharedMesh;
                collision = collider.sharedMesh;
                Assert.That(collision.vertices[3].y, Is.EqualTo(.5f).Within(.0001f));
                Assert.That(collision.vertices[4].y, Is.EqualTo(.5f).Within(.0001f));
                Assert.That(collision.vertices[5].y, Is.EqualTo(-16));
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                editor.Move(shape, Vector3.up, Vector3.up, radius);
                Assert.That(collision.vertices[3].y, Is.EqualTo(1).Within(.0001f));
                Assert.That(collision.vertices[4].y, Is.EqualTo(1).Within(.0001f));
                Assert.That(collision.triangles, Is.EqualTo(physical.triangles));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(rendered.vertices[0].y, Is.EqualTo(1));
                Assert.That(collision.vertices[3].y, Is.EqualTo(.5f).Within(.0001f));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(rendered);
                Object.DestroyImmediate(collision);
                Object.DestroyImmediate(surface);
                Object.DestroyImmediate(physical);
            }
        }

        [Test]
        public void ReopenedPrefabReusesOnlyItsSavedCopiesAndAPlacedInstanceDetaches()
        {
            string directory = "Assets/__WaterCopy_" + System.Guid.NewGuid().ToString("N");
            EnvironmentWorldWorkspace.EnsureFolder(directory);
            string prefab = directory + "/Pool.prefab";
            string path = directory + "/Water.asset";
            string physicsPath = directory + "/Water Collision.asset";
            GameObject contents = null;
            try
            {
                var source = new Mesh
                {
                    vertices = new[] { Vector3.zero, Vector3.forward, Vector3.right },
                    triangles = new[] { 0, 1, 2 }
                };
                AssetDatabase.CreateAsset(source, directory + "/Original.asset");
                var root = new GameObject("Pool");
                try
                {
                    root.AddComponent<MeshFilter>().sharedMesh = source;
                    var collider = root.AddComponent<MeshCollider>();
                    collider.sharedMesh = source;
                    var water = root.AddComponent<WaterShape>();
                    water.Shape = WaterShape.Kind.Authored;
                    water.SurfaceCollider = collider;
                    PrefabUtility.SaveAsPrefabAsset(root, prefab);
                }
                finally { Object.DestroyImmediate(root); }

                contents = PrefabUtility.LoadPrefabContents(prefab);
                var shape = contents.GetComponent<WaterShape>();
                var editor = new WaterMeshEditor();
                Assert.IsFalse(editor.PreparePrefab(shape));
                Assert.IsTrue(editor.PreparePrefab(shape, path));
                PrefabUtility.SaveAsPrefabAsset(contents, prefab);
                PrefabUtility.UnloadPrefabContents(contents);
                contents = PrefabUtility.LoadPrefabContents(prefab);
                shape = contents.GetComponent<WaterShape>();
                editor = new WaterMeshEditor();
                Assert.IsTrue(editor.PreparePrefab(shape));
                editor.Move(shape, Vector3.zero, Vector3.up, 0);
                var visual = shape.GetComponent<MeshFilter>().sharedMesh;
                var physics = shape.SurfaceCollider.sharedMesh;
                Assert.AreEqual(path, AssetDatabase.GetAssetPath(visual));
                Assert.AreEqual(physicsPath, AssetDatabase.GetAssetPath(physics));
                AssetDatabase.SaveAssetIfDirty(visual);
                AssetDatabase.SaveAssetIfDirty(physics);
                PrefabUtility.UnloadPrefabContents(contents);
                contents = null;
                Assert.That(source.vertices[0], Is.EqualTo(Vector3.zero));
                Assert.That(physics.HasPreBakeCollisionMesh(false), Is.True);

                using var cell = new GroundingTestCell();
                var placed = cell.PlacePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefab));
                shape = placed.GetComponent<WaterShape>();
                Assert.AreSame(visual, shape.GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(physics, shape.SurfaceCollider.sharedMesh);
                string scenePath = placed.scene.path;
                editor = new WaterMeshEditor();
                editor.Move(shape, Vector3.up, Vector3.up, 0);
                Undo.FlushUndoRecordObjects();
                Assert.IsTrue(EditorSceneManager.SaveScene(placed.scene));
                editor.Move(shape, Vector3.up * 2, Vector3.up, 0);
                Assert.That(placed.scene.isDirty, Is.True);
                Undo.FlushUndoRecordObjects();
                Assert.IsTrue(EditorSceneManager.SaveScene(placed.scene));
                Assert.IsTrue(EditorSceneManager.CloseScene(placed.scene, true));

                var reopened = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                try
                {
                    var saved = reopened.GetComponentInChildren<WaterShape>(true);
                    Assert.That(saved.GetComponent<MeshFilter>().sharedMesh.vertices[0], Is.EqualTo(Vector3.up * 3));
                    Assert.That(saved.SurfaceCollider.sharedMesh.vertices[0], Is.EqualTo(Vector3.up * 3));
                    Assert.That(saved.SurfaceCollider.sharedMesh.HasPreBakeCollisionMesh(false), Is.True);
                    Assert.That(visual.vertices[0], Is.EqualTo(Vector3.up));
                    Assert.That(physics.vertices[0], Is.EqualTo(Vector3.up));
                }
                finally { EditorSceneManager.CloseScene(reopened, true); }
            }
            finally
            {
                if (contents) PrefabUtility.UnloadPrefabContents(contents);
                AssetDatabase.DeleteAsset(directory);
            }
        }

        [Test]
        public void EditingALocalCopyKeepsTheOriginalAndPairedColliderIntactOnUndo()
        {
            const string path = "Assets/Environment/Water/Surfaces/Water/Prefabs/Water_Part76.prefab";
            var root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            var body = new GameObject("Separate collision");
            Mesh original = null, rendered = null, collision = null;
            try
            {
                var shape = root.GetComponentInChildren<WaterShape>(true);
                Assert.That(shape.Shape, Is.EqualTo(WaterShape.Kind.Authored));
                var filter = shape.GetComponent<MeshFilter>();
                original = filter.sharedMesh;
                var collider = body.AddComponent<MeshCollider>();
                body.transform.SetPositionAndRotation(filter.transform.position, filter.transform.rotation);
                collider.sharedMesh = original;
                shape.SurfaceCollider = collider;
                var first = original.vertices[0];
                Undo.IncrementCurrentGroup();
                var editor = new WaterMeshEditor();
                editor.Move(shape, filter.transform.TransformPoint(first), Vector3.up, 2);
                rendered = filter.sharedMesh;
                collision = collider.sharedMesh;
                Assert.AreNotSame(original, rendered);
                Assert.AreNotSame(original, collision);
                Assert.That(original.vertices[0], Is.EqualTo(first));
                Assert.That(rendered.vertices[0], Is.EqualTo(first + Vector3.up));
                Assert.That(collision.vertices[0], Is.EqualTo(rendered.vertices[0]));
                Assert.That(rendered.uv, Is.EqualTo(original.uv));
                Assert.That(collision.HasPreBakeCollisionMesh(false), Is.True);
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.AreSame(original, filter.sharedMesh);
                Assert.AreSame(original, collider.sharedMesh);
            }
            finally
            {
                Object.DestroyImmediate(body);
                Object.DestroyImmediate(root);
                if (rendered && rendered != original) Object.DestroyImmediate(rendered);
                if (collision && collision != original) Object.DestroyImmediate(collision);
            }
        }
    }
}
