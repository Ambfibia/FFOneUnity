using System.Collections.Generic;
using System.Linq;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Kind = FFOne.World.WaterShape.Kind;

namespace FFOne.Tests
{
    public sealed class WaterEditingTests
    {
        GameObject root;
        Object previousSelection;

        [SetUp]
        public void SetUp()
        {
            previousSelection = Selection.activeObject;
            root = new GameObject("Water editing test");
            Undo.IncrementCurrentGroup();
        }

        [TearDown]
        public void CleanUp()
        {
            Selection.activeObject = previousSelection;
            if (root) Object.DestroyImmediate(root);
            Undo.IncrementCurrentGroup();
        }

        [Test]
        public void UnderwaterVolumeStartsAtSelectedLevelWithoutBlockingPlayers()
        {
            root.transform.position = new Vector3(15, 20, -12);
            var point = new Vector3(120, 45, 80);
            var volume = WaterWindow.CreateVolume(root.scene, root, point);
            Assert.That(volume.transform.parent, Is.SameAs(root.transform));
            Assert.That(volume.transform.position, Is.EqualTo(point));
            Assert.That(volume.gameObject.scene, Is.EqualTo(root.scene));
            Assert.That(volume.GetComponent<Collider>(), Is.Null);
        }

        [Test]
        public void ReopeningLakeAndRiverRebuildsTheirCollisionFromSavedPoints()
        {
            using var cell = new GroundingTestCell();
            cell.AddRoot(root);
            var lake = WaterShapeEditor.Create(Kind.Polygon, root);
            var river = WaterShapeEditor.Create(Kind.River, root);
            river.Points[1] = new Vector3(3, -1, 8);
            WaterEditing.SetBanks(river, 1, new Vector2(1, 2));
            lake.gameObject.SetActive(false);
            var path = root.scene.path;
            Assert.IsTrue(EditorSceneManager.SaveScene(root.scene));
            Assert.IsTrue(EditorSceneManager.CloseScene(root.scene, true));

            var reopened = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                var shapes = WaterWindow.Shapes(reopened);
                var savedRiver = shapes.Single(s => s.Shape == Kind.River);
                Assert.AreEqual(new Vector3(3, -1, 8), savedRiver.Points[1]);
                Assert.AreEqual(new Vector2(1, 2), savedRiver.GetBanks(1));
                var savedLake = shapes.Single(s => s.Shape == Kind.Polygon);
                Assert.IsFalse(savedLake.gameObject.activeSelf);
                savedLake.gameObject.SetActive(true);
                foreach (var shape in shapes)
                {
                    var mesh = shape.GetComponent<MeshCollider>().sharedMesh;
                    Assert.IsTrue(mesh && mesh.vertexCount > 0, shape.GeometryError);
                    Assert.AreSame(mesh, shape.GetComponent<MeshFilter>().sharedMesh);
                    Assert.IsTrue(mesh.HasPreBakeCollisionMesh(false));
                }
            }
            finally { EditorSceneManager.CloseScene(reopened, true); }
        }

        [Test]
        public void LakeMaterialsShareRipplesAndUseTheFusionCharacterMasks()
        {
            var lake = WaterShapeEditor.Create(Kind.Polygon, root);
            var renderer = lake.GetComponent<MeshRenderer>();
            var water = renderer.sharedMaterial;
            Assert.IsFalse(ShaderUtil.ShaderHasError(water.shader));
            Assert.That(water.GetFloat("_DepthRange"), Is.Positive);
            Assert.That(water.GetFloat("_FoamWidth"), Is.Positive);
            Assert.That(water.GetFloat("_InfectionPulse"), Is.Zero);
            WaterEditing.SetLiquid(lake, true);
            var infected = renderer.sharedMaterial;
            var masks = infected.GetTexture("_FusionMasks");
            Assert.IsTrue(masks);
            Assert.AreEqual("Assets/Characters/Textures/back_fusionmatter.png", AssetDatabase.GetAssetPath(masks));
            Assert.AreSame(water.GetTexture("_BumpMap"), infected.GetTexture("_BumpMap"));
            Assert.That(infected.GetFloat("_InfectionPulse"), Is.Positive);
            Assert.IsFalse(ShaderUtil.ShaderHasError(Shader.Find("FFOne/NativeToon")));
            Assert.IsFalse(ShaderUtil.ShaderHasError(Shader.Find("FFOne/WaterFlow")));
        }

        [Test]
        public void NewLakeKeepsColliderAndChangesLiquidLayerAndMaterialTogether()
        {
            var lake = WaterShapeEditor.Create(Kind.Polygon, root);
            var collider = lake.GetComponent<MeshCollider>();
            var renderer = lake.GetComponent<MeshRenderer>();
            var material = renderer.sharedMaterial;
            Assert.That(collider.sharedMesh, Is.SameAs(lake.GetComponent<MeshFilter>().sharedMesh));
            Assert.That(collider.sharedMesh.triangles.Length, Is.EqualTo(6));
            Assert.That(lake.gameObject.layer, Is.EqualTo(SurfaceInfection.WaterLayer));
            Undo.IncrementCurrentGroup();
            WaterEditing.SetLiquid(lake, true);
            Assert.That(lake.gameObject.layer, Is.EqualTo(SurfaceInfection.FusionMatterLayer));
            Assert.That(renderer.sharedMaterial, Is.Not.SameAs(material));
            Assert.That(lake.GetComponents<MeshCollider>().Length, Is.EqualTo(1));
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(lake.gameObject.layer, Is.EqualTo(SurfaceInfection.WaterLayer));
            Assert.That(renderer.sharedMaterial, Is.SameAs(material));
        }

        [Test]
        public void EditingRiverKeepsBankOffsetsAndBranchesAtSelectedNode()
        {
            var river = WaterShapeEditor.Create(Kind.River, root);
            Assert.That(river.FollowRiver, Is.True);
            WaterEditing.SetLiquid(river, true);
            WaterEditing.SetBanks(river, 0, new Vector2(1, 3));
            WaterEditing.SetBanks(river, 1, new Vector2(3, 5));
            WaterEditing.Insert(river, 1, Vector3.forward * 5);
            Assert.That(river.GetBanks(1), Is.EqualTo(new Vector2(2, 4)));
            Assert.That(river.GetBanks(2), Is.EqualTo(new Vector2(3, 5)));
            river.transform.SetLocalPositionAndRotation(new Vector3(3, 10, 4), Quaternion.Euler(0, 60, 0));
            var branch = WaterEditing.Branch(river, 1, new Vector3(10, -2, 12));
            Assert.That(branch.transform.parent, Is.SameAs(root.transform));
            Assert.That(branch.transform.TransformPoint(branch.Points[0]), Is.EqualTo(river.transform.TransformPoint(river.Points[1])));
            Assert.That(branch.GetBanks(0), Is.EqualTo(river.GetBanks(1)));
            Assert.That(branch.gameObject.layer, Is.EqualTo(river.gameObject.layer));
            Assert.That(branch.GetComponent<MeshRenderer>().sharedMaterial, Is.SameAs(river.GetComponent<MeshRenderer>().sharedMaterial));
            WaterEditing.Remove(river, 1);
            Assert.That(river.GetBanks(1), Is.EqualTo(new Vector2(3, 5)));
        }

        [Test]
        public void MovingWaterfallFootRepositionsLinkedEffectsAndNeverDuplicatesThem()
        {
            var fall = WaterShapeEditor.Create(Kind.Waterfall, root);
            Assert.That(fall.LinkedSplash.Shape, Is.EqualTo(Kind.Splash));
            Assert.That(fall.LinkedFoam.Shape, Is.EqualTo(Kind.Foam));
            fall.Points[1] = new Vector3(0, -30, 12);
            WaterEditing.SetBanks(fall, 1, new Vector2(1, 5));
            WaterEditing.AddEffects(fall);
            Assert.That(fall.transform.childCount, Is.EqualTo(2));
            Assert.That(fall.LinkedSplash.transform.localPosition, Is.EqualTo(new Vector3(2, -29.97f, 12)));
            Assert.That(fall.LinkedSplash.Width, Is.EqualTo(6 * 1.15f).Within(.0001f));
            Assert.That(fall.LinkedFoam.transform.localPosition, Is.EqualTo(fall.LinkedSplash.transform.localPosition));
            Assert.That(fall.GetComponentsInChildren<MeshCollider>(), Is.Empty);
            fall.LinkedFoam.gameObject.SetActive(false);
            Assert.That(WaterWindow.Shapes(root.scene).Where(s => s.transform.IsChildOf(root.transform)),
                Is.EquivalentTo(new[] { fall, fall.LinkedSplash, fall.LinkedFoam }));
        }

        [Test]
        public void BrushAndEraserEditTheSameCellsOnTheFusionMatterCollider()
        {
            var shape = WaterEditing.Create(Kind.Brush, root, true);
            var cells = new HashSet<Vector2Int>();
            var center = new Vector2Int(-3, 4);
            Assert.That(WaterShapeEditor.Stamp(cells, center, 2, false), Is.True);
            Assert.That(WaterShapeEditor.Stamp(cells, center, 2, false), Is.False);
            Assert.That(WaterShapeEditor.Stamp(cells, center, 1, true), Is.True);
            Assert.That(cells.Count, Is.EqualTo(8));
            shape.Cells = cells.ToArray();
            WaterEditing.Changed(shape);
            var collider = shape.GetComponent<MeshCollider>();
            Assert.That(collider.gameObject.layer, Is.EqualTo(SurfaceInfection.FusionMatterLayer));
            Assert.That(collider.sharedMesh.vertexCount, Is.GreaterThan(4));
            var above = shape.transform.TransformPoint(new Vector3(-2.5f, 2, 4.5f));
            Physics.SyncTransforms();
            Assert.That(collider.Raycast(new Ray(above, Vector3.down), out _, 5), Is.False);
            Assert.That(collider.Raycast(new Ray(above + Vector3.right, Vector3.down), out _, 5), Is.True);
        }
    }
}
