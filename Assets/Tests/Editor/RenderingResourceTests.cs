using System;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class RenderingResourceTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void ClosingPreviewSceneReleasesGeneratedObjectsAndPreservesSources(bool active)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var source = new Material(Shader.Find("Hidden/InternalErrorShader"));
            var geometry = new Mesh();
            try
            {
                var model = new GameObject("Model preview");
                model.SetActive(active);
                SceneManager.MoveGameObjectToScene(model, scene);
                Assert.AreEqual(scene, model.scene);
                var resources = GeneratedRenderResources.For(model);
                var material = resources.Own(new Material(source));
                var mesh = resources.Own(Object.Instantiate(geometry));
                model.AddComponent<MeshRenderer>().sharedMaterial = material;
                model.AddComponent<MeshFilter>().sharedMesh = mesh;
                bool detachedBeforeRelease = false;
                resources.Destroyed += () => detachedBeforeRelease = material && mesh;

                Assert.IsTrue(EditorSceneManager.ClosePreviewScene(scene));
                Assert.IsFalse(model);
                Assert.IsTrue(detachedBeforeRelease);
                Assert.IsFalse(material || mesh);
                Assert.IsTrue(source && geometry);
            }
            finally
            {
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(geometry);
            }
        }

        [Test]
        public void InvalidEffectColorDoesNotLeaveAnUnpublishedMesh()
        {
            var data = JObject.Parse(@"{
                'm_Name':'Invalid color resource test',
                'm_Vertices':[{'x':0,'y':0,'z':0},{'x':1,'y':0,'z':0},{'x':0,'y':1,'z':0}],
                'm_Normals':[{'x':0,'y':0,'z':1},{'x':0,'y':0,'z':1},{'x':0,'y':0,'z':1}],
                'm_UV':[], 'm_IndexBuffer':{'base64':'AAABAAIA'}, 'm_Use16BitIndices':1,
                'm_SubMeshes':[{'firstByte':0,'indexCount':3,'isTriStrip':0}],
                'm_Colors':[{'rgba':-1},{'rgba':0},{'rgba':0}]}");
            Assert.Throws<OverflowException>(() => EffectGeometry.Mesh(data));
            Assert.IsFalse(Resources.FindObjectsOfTypeAll<Mesh>().Any(mesh => mesh.name == (string)data["m_Name"]));
        }

        [Test]
        public void InvalidEffectCurveDoesNotLeaveAnUnpublishedClip()
        {
            var data = JObject.Parse(@"{
                'm_Name':'Invalid rotation resource test', 'm_SampleRate':30,
                'm_PositionCurves':[], 'm_RotationCurves':[], 'm_ScaleCurves':[],
                'm_CompressedRotationCurves':[{'m_Times':{'m_Data':{'base64':'!!!!'}}}]}");
            Assert.Throws<FormatException>(() => EffectGeometry.Animation(data));
            Assert.IsFalse(Resources.FindObjectsOfTypeAll<AnimationClip>().Any(clip => clip.name == (string)data["m_Name"]));
        }
    }
}
