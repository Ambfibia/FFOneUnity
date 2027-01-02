using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class CharacterResourceLifetimeTests
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [TestCase("skywayModel", "LoadSkywayMount", "item_broom_01", "Missing Monkey Skyway mount or Broomstick socket.")]
        [TestCase("ziplineModel", "LoadZiplineTrolley", "pistol_trolley", "Missing published zipline trolley or attachment socket.")]
        public void MissingTraversalSocketReleasesOnlyTheCurrentRequest(string field, string method,
            string model, string warning)
        {
            string path = $"characters/player/traversal/{model}/{model}";
            using var previous = NativeModelAssets.LoadAsync(path);
            using var current = NativeModelAssets.LoadAsync(path);
            var host = new GameObject("Avatar without traversal sockets");
            try
            {
                var preview = host.AddComponent<NativeAvatarPreview>();
                var pending = typeof(NativeAvatarPreview).GetField(field, PrivateInstance);
                pending.SetValue(preview, current);
                var prefab = current.asset;
                Assert.IsTrue(prefab);
                void Resume(NativeModelAssets.Request request)
                {
                    var load = (IEnumerator)typeof(NativeAvatarPreview).GetMethod(method, PrivateInstance)
                        .Invoke(preview, new object[] { request });
                    Assert.IsTrue(load.MoveNext());
                    Assert.IsFalse(load.MoveNext());
                }

                Resume(previous);
                Assert.AreSame(current, pending.GetValue(preview));
                Assert.AreSame(prefab, current.asset);
                LogAssert.Expect(LogType.Warning, warning);
                Resume(current);
                Assert.IsNull(pending.GetValue(preview));
                Assert.IsNull(current.asset);
                Assert.AreSame(prefab, previous.asset);
                Assert.IsTrue(prefab);
            }
            finally { Object.DestroyImmediate(host); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RemovingPreviewHierarchyReleasesRigOutfitAndVehicleScopes(bool active)
        {
            var host = new GameObject("Cached avatar");
            using var previous = new ContentAssets.Scope();
            using var rig = new ContentAssets.Scope();
            using var outfit = new ContentAssets.Scope();
            using var vehicle = new ContentAssets.Scope();
            using var unrelated = new ContentAssets.Scope();
            try
            {
                host.SetActive(active);
                var preview = host.AddComponent<NativeAvatarPreview>();
                var take = typeof(NativeAvatarPreview).GetMethod("TakeAppearanceAssets", PrivateInstance);
                take.Invoke(preview, new object[] { previous });
                take.Invoke(preview, new object[] { rig });
                Assert.Throws<ObjectDisposedException>(() => previous.Load<GameObject>(string.Empty));
                Assert.AreEqual(1, host.GetComponentsInChildren<GeneratedRenderResources>(true).Length);

                var part = new NativeAvatarPreview.PlayerPart { Assets = outfit };
                typeof(NativeAvatarPreview).GetField("playerParts", PrivateInstance).SetValue(preview, new[] { part });
                typeof(NativeAvatarPreview).GetField("vehicleAssets", PrivateInstance).SetValue(preview, vehicle);
                var owned = new[] { rig, outfit, vehicle };
                foreach (var scope in owned) Assert.IsNull(scope.Load<GameObject>(string.Empty));

                Object.DestroyImmediate(host);
                foreach (var scope in owned)
                    Assert.Throws<ObjectDisposedException>(() => scope.Load<GameObject>(string.Empty));
                Assert.IsNull(unrelated.Load<GameObject>(string.Empty));
            }
            finally { if (host) Object.DestroyImmediate(host); }
        }

        [Test]
        public void TutorialEffectsDropExpiredReplacedAndClearedInstances()
        {
            var host = new GameObject("Tutorial effects");
            var source = new GameObject("Test effect");
            try
            {
                var definition = source.AddComponent<TutorialEffectPlayback>();
                definition.Id = 3;
                var effects = host.AddComponent<TutorialCinematicEffects>();
                var catalog = (Dictionary<int, TutorialEffectAssets>)typeof(TutorialCinematicEffects)
                    .GetField("assets", PrivateInstance).GetValue(effects);
                catalog.Add(definition.Id, TutorialEffectAssets.FromDefinition(definition));
                var instances = (ICollection)typeof(TutorialCinematicEffects).GetField("instances", PrivateInstance).GetValue(effects);

                var expired = effects.Spawn(3, Vector3.zero);
                Object.DestroyImmediate(expired);
                var marker = effects.Spawn(3, Vector3.zero, instanceName: "marker");
                var next = effects.Spawn(3, Vector3.up, instanceName: "marker");
                Assert.False(marker);
                Assert.AreEqual(1, instances.Count);
                var tracked = effects.Spawn(3, Vector3.zero, track: true, instanceName: "temporary");
                effects.ClearTracked();
                Assert.False(tracked);
                Assert.True(next);
                Assert.AreEqual(1, instances.Count);
                effects.DestroyNamed("marker");
                Assert.False(next);
                Assert.AreEqual(0, instances.Count);
                Assert.True(source);
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void FailedRibbonComparisonReleasesItsSetupAndPreservesSourceMaterial()
        {
            var host = new GameObject("Invalid trail");
            var source = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "Test ribbon source" };
            var previous = RenderTexture.active;
            try
            {
                var definition = host.AddComponent<TutorialEffectPlayback>();
                definition.TutorialTrailMaterial = source;
                // Force the reference geometry allocation to fail before the first render.
                definition.TrailLength = -1;
                using var assets = TutorialEffectAssets.FromDefinition(definition);
                Assert.Throws<OverflowException>(() => NativeWoundTrailComparison.Verify(assets));
                Assert.AreSame(previous, RenderTexture.active);
                Assert.True(source);
                Assert.AreSame(source, definition.TutorialTrailMaterial);
                Assert.False(Resources.FindObjectsOfTypeAll<Material>().Any(m => m != source &&
                    m.name.StartsWith(source.name, StringComparison.Ordinal)));
                void Gone<T>(string name) where T : Object =>
                    Assert.False(Resources.FindObjectsOfTypeAll<T>().Any(item => item.name == name), name);
                Gone<GameObject>("Wound trail comparison");
                Gone<GameObject>("Wound trail comparison camera");
                Gone<GameObject>("Former ribbon reference");
                Gone<Mesh>("Wound trail comparison mesh");
                Gone<RenderTexture>("Wound trail comparison target");
                Gone<Texture2D>("Wound trail comparison readback");
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(source);
            }
        }

        [UnityTest]
        public IEnumerator DisablingEquipmentProbeReleasesStageAndRenderTexture()
        {
            yield return new EnterPlayMode();
            int previous = Application.targetFrameRate;
            var host = new GameObject("Equipment probe cleanup");
            try
            {
                var probe = host.AddComponent<NativeEquipmentSmoke>();
                // Disable before Start can launch the command-line acceptance run.
                typeof(NativeEquipmentSmoke).GetMethod("PrepareStage", PrivateInstance).Invoke(probe, null);
                var target = (RenderTexture)typeof(NativeEquipmentSmoke).GetField("image", PrivateInstance).GetValue(probe);
                var view = host.GetComponentInChildren<Camera>();
                var light = host.GetComponentInChildren<Light>();
                var avatar = host.GetComponentInChildren<NativeAvatarPreview>();
                Assert.True(target && view && light && avatar);
                probe.enabled = false;
                Assert.False(target.IsCreated());
                Assert.AreEqual(previous, Application.targetFrameRate);
                yield return null;
                Assert.False(target);
                Assert.False(view);
                Assert.False(light);
                Assert.False(avatar);
                Assert.True(host);
            }
            finally
            {
                Application.targetFrameRate = previous;
                Object.DestroyImmediate(host);
            }
            yield return new ExitPlayMode();
        }
    }
}
