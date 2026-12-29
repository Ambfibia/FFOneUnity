using System.Collections;
using System.IO;
using System.Linq;
using FFOne.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class NpcPreviewTests
    {
        [UnityTest]
        public IEnumerator DockPreviewShowsFramesAndReleasesTextureOnSelectionChange()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("The live preview needs a graphics device.");
            if (!File.Exists(Path.Combine(FFOne.Editor.Integration.DevelopmentSettings.ServerDirectory, "tabledata", "xdt.json")))
                Assert.Ignore("The authoring workspace requires RustyFusion/tabledata.");
            var window = ScriptableObject.CreateInstance<NpcWindow>();
            try
            {
                window.ShowUtility();
                // ShowUtility restores the last floating window's bounds on Windows.
                window.position = new Rect(50, 50, 380, 715);
                var root = window.rootVisualElement;
                var search = root.Q<TextField>(className: "author-search");
                search.value = "Fusion Eduardo";
                var image = root.Q<Image>(className: "npc-model");
                Assert.NotNull(image, root.Q<Label>(className: "author-status").text);
                double limit = EditorApplication.timeSinceStartup + 20;
                while (!image.image && EditorApplication.timeSinceStartup < limit) yield return null;
                Assert.IsTrue(image.image, root.Q<Label>(className: "npc-message").text);
                var panes = root.Q<TwoPaneSplitView>();
                Assert.That(root.contentRect.width, Is.InRange(310f, 450f), window.position.ToString());
                Assert.AreEqual(TwoPaneSplitViewOrientation.Vertical, panes.orientation, root.contentRect.ToString());
                var motion = root.Q<DropdownField>(className: "npc-motion");
                Assert.That(motion.choices.Count, Is.GreaterThan(1));
                motion.index = 1;
                var time = root.Q<Slider>(className: "npc-time");
                time.value = time.highValue * .5f;
                Assert.AreEqual("Старт", root.Q<Button>(className: "npc-play").text);
                window.position = new Rect(50, 50, 850, 715);
                limit = EditorApplication.timeSinceStartup + 5;
                while (panes.orientation != TwoPaneSplitViewOrientation.Horizontal && EditorApplication.timeSinceStartup < limit)
                    yield return null;
                Assert.AreEqual(TwoPaneSplitViewOrientation.Horizontal, panes.orientation, root.contentRect.ToString());
                Assert.AreEqual(1, motion.index);
                search.value = "no-preview-7c501fa6";
                Assert.IsNull(image.image);
                Assert.IsFalse(window.hasUnsavedChanges);
            }
            finally { window.Close(); }
        }

        [Test]
        public void MobUsesPublishedMotionClipsAndScrubsOnlyItsPreviewRig()
        {
            const string path = "Assets/Characters/Fusions/fusion_eduardo/Prefabs/fusion_eduardo.prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var original = prefab.GetComponentsInChildren<Transform>().Select(t => t.localRotation).ToArray();
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = new GameObject("Preview test") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(root, scene);
                var model = Object.Instantiate(prefab, root.transform, false);
                var animator = model.GetComponentInChildren<Animator>();
                animator.enabled = false;
                var clips = NpcPreview.Motions(animator);
                Assert.That(clips.Length, Is.GreaterThan(1));
                Assert.That(clips[0].name, Does.StartWith("stand1"));
                Assert.That(clips.Any(c => c.name.StartsWith("Motion.")), Is.False);
                Assert.That(clips.Distinct().Count(), Is.EqualTo(clips.Length));
                var clip = clips.First(c => c.name.StartsWith("melee"));
                var bones = animator.GetComponentsInChildren<Transform>();
                clip.SampleAnimation(animator.gameObject, 0);
                var start = bones.Select(b => b.localRotation).ToArray();
                clip.SampleAnimation(animator.gameObject, clip.length * .4f);
                Assert.That(bones.Where((bone, i) => Quaternion.Angle(bone.localRotation, start[i]) > 1).Count(), Is.GreaterThan(1));
                CollectionAssert.AreEqual(original, prefab.GetComponentsInChildren<Transform>().Select(t => t.localRotation));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }
}
