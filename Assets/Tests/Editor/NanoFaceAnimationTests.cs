using System.Collections;
using System.Linq;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class NanoFaceAnimationTests
    {
        [TestCase("Bubbles")]
        [TestCase("Buttercup")]
        public void EveryClipStartsWithAResetAndAllExpressionsAreLocal(string nano)
        {
            string folder = $"Assets/Characters/Nanos/{nano}";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Prefabs/{nano}.prefab");
            var player = prefab.GetComponentInChildren<Animation>();
            Assert.IsNotNull(player.GetComponent<NativeNanoFaceTrack>());
            // Read the clips without creating live AnimationState handles on the prefab asset.
            var clips = AnimationUtility.GetAnimationClips(player.gameObject);
            Assert.IsNotEmpty(clips);
            Assert.AreEqual(player.GetClipCount(), clips.Length);
            foreach (var motion in clips)
            {
                var events = motion.events.Where(e => e.functionName == nameof(NativeNanoFaceTrack.SetNanoFace)).ToArray();
                Assert.IsNotEmpty(events, motion.name);
                Assert.That(events[0].time, Is.Zero, motion.name);
                Assert.IsNull(events[0].objectReferenceParameter, motion.name);
                Assert.That(events.Select(e => e.time), Is.Ordered.And.Unique, motion.name);
                foreach (var cue in events.Where(e => e.objectReferenceParameter))
                    Assert.That(AssetDatabase.GetAssetPath(cue.objectReferenceParameter), Does.StartWith(folder + "/Textures/"));
            }
        }

        [UnityTest]
        public IEnumerator ExpressionsFollowClipsAndCrossFadesWithoutChangingTheBody()
        {
            // Animation.Sample evaluates the pose but never dispatches legacy events.
            yield return new EnterPlayMode();
            float previousDelta = Time.captureDeltaTime;
            try
            {
                Time.captureDeltaTime = 1f / 60;
                yield return CheckPlayback("Bubbles", "sad", .1f, .8f);
                yield return CheckPlayback("Buttercup", "tired", .2f, .87f);
            }
            finally { Time.captureDeltaTime = previousDelta; }
            yield return new ExitPlayMode();
        }

        static IEnumerator CheckPlayback(string nano, string exhausted, float happyStart, float happyEnd)
        {
            string folder = $"Assets/Characters/Nanos/{nano}";
            string textures = $"{folder}/Textures/nano_{nano.ToLowerInvariant()}";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Prefabs/{nano}.prefab");
            var model = Object.Instantiate(prefab);
            try
            {
                var player = model.GetComponentInChildren<Animation>();
                player.cullingType = AnimationCullingType.AlwaysAnimate;
                var skins = model.GetComponentsInChildren<SkinnedMeshRenderer>();
                var block = new MaterialPropertyBlock();
                var face = skins.Single(skin => TexturePath(skin) == textures + "_face.png");
                var body = skins.Single(skin => skin != face);

                Assert.That(TexturePath(face), Is.EqualTo(textures + "_face.png"));
                yield return Check("call", .03f);
                yield return Check("happy", happyStart - .04f);
                yield return Check("happy", .5f, "happy");
                yield return Check("happy", happyEnd - .04f, "happy");
                yield return Check("happy", happyEnd + .04f);
                yield return Check("discharge", .04f);
                yield return Check("discharge", 1f, exhausted);
                // Discharge has no face-off event. The next clip must reset it immediately.
                yield return Check("stand1", .04f);
                if (nano == "Bubbles")
                {
                    // These clips turn the face off and on at the same instant, in that order.
                    yield return Check("skill1", .14f, "happy");
                    yield return Check("skill2", .14f, "happy");
                    yield return Check("skill3", .14f, "angry");
                    yield return Check("skill3", 1.8f);
                }
                yield return Check("sad", .5f, "sad");
                model.SetActive(false);
                Assert.That(TexturePath(face), Is.EqualTo(textures + "_face.png"));

                IEnumerator Check(string clip, float time, string expression = null)
                {
                    var state = player[clip];
                    if (!player.IsPlaying(clip))
                    {
                        state.wrapMode = WrapMode.Once;
                        state.time = 0;
                        player.CrossFade(clip, .3f);
                    }
                    for (int i = 0; i < 180 && state.time < time; i++) yield return null;
                    string context = $"{nano} {clip} at {state.time:R}s";
                    Assert.That(state.time, Is.GreaterThanOrEqualTo(time), context);
                    string suffix = expression == null ? "" : "_" + expression;
                    Assert.That(TexturePath(face), Is.EqualTo(textures + "_face" + suffix + ".png"), context);
                    Assert.That(TexturePath(body), Is.EqualTo(textures + ".png"), context);
                }

                string TexturePath(Renderer renderer)
                {
                    renderer.GetPropertyBlock(block, 0);
                    var texture = block.GetTexture("_MainTex");
                    if (!texture) texture = renderer.sharedMaterial.GetTexture("_MainTex");
                    return AssetDatabase.GetAssetPath(texture);
                }
            }
            finally { Object.Destroy(model); }
        }
    }
}
