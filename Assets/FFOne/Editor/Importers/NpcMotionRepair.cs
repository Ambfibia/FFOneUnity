using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    public static class NpcMotionRepair
    {
        public static void PublishCheeseSkills()
        {
            const string model = "Assets/FFOne/Content/Characters/Nanos/Cheese/Models/nano_cheese.glb";
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            VerifyCheeseSkills();
        }

        public static void VerifyCheeseSkills()
        {
            const string prefabPath = "Assets/FFOne/Content/Characters/Nanos/Cheese/Prefabs/Cheese.prefab";
            const string source = "Assets/FFOne/Editor/ActorMotionSources/AcademyCheeseSkills.glb";
            var reference = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath));
            var published = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath));
            var mesh = new Mesh();
            try
            {
                var expectedSkin = reference.GetComponentInChildren<SkinnedMeshRenderer>();
                var actualSkin = published.GetComponentInChildren<SkinnedMeshRenderer>();
                var player = published.GetComponentInChildren<Animation>();
                foreach (var original in AssetDatabase.LoadAllAssetsAtPath(source).OfType<AnimationClip>())
                {
                    var clip = player.GetClip(original.name);
                    if (!clip || !AssetDatabase.IsSubAsset(clip) || clip.length != original.length) throw new InvalidDataException("Missing Cheese ability duration.");
                    Vector3[] earlier = null;
                    float movement = 0, error = 0;
                    foreach (float phase in new[] { 0f, .13f, .39f, .61f, .88f, 1f })
                    {
                        original.SampleAnimation(reference, phase * original.length);
                        clip.SampleAnimation(published, phase * original.length);
                        expectedSkin.BakeMesh(mesh);
                        var expected = mesh.vertices;
                        actualSkin.BakeMesh(mesh);
                        var actual = mesh.vertices;
                        for (int i = 0; i < actual.Length; i++)
                        {
                            error = Mathf.Max(error, Vector3.Distance(expected[i], actual[i]));
                            if (earlier != null) movement = Mathf.Max(movement, Vector3.Distance(actual[i], earlier[i]));
                        }
                        earlier = actual;
                    }
                    if (error > .00001f || movement < .0001f) throw new InvalidDataException("Cheese ability skin differs from its source: " + original.name);
                    Debug.Log($"Cheese {clip.name}: {earlier.Length} vertices, {clip.length:R}s, six poses, largest source difference {error:R}, motion {movement:R}");
                }
            }
            finally { Object.DestroyImmediate(mesh); Object.DestroyImmediate(reference); Object.DestroyImmediate(published); }
        }

        const string Actors = "Assets/FFOne/Content/Characters";
        // Source event tails and non-transform curves identified in the actor audit.
        static readonly HashSet<string> SourceTracks = new(StringComparer.OrdinalIgnoreCase)
        {
            "fusion_belladonna", "fusion_ben",
            "fusion_iceking", "fusion_gunter", "fusion_spidermonkey", "npc_ice_king", "npc_penguin", "mob_drum",
            "Runty", "Belladonna", "Computress", "npc_bubbie", "npc_portal_base", "npc_unstable_nano"
        };

        [MenuItem("FFOne/Animation/Repair Actor Motion")]
        public static void Publish()
        {
            var rows = new List<string> { "prefab\tmaterialTracks\toverlayStates" };
            var failures = new List<Exception>();
            var refreshed = new HashSet<string>(StringComparer.Ordinal);
            string[] groups = { "NPCs", "Mobs", "Fusions", "Nanos" };
            var folders = groups.Select(group => Actors + "/" + group).ToArray();
            var paths = AssetDatabase.FindAssets("t:Prefab", folders).Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => path.Contains("/Prefabs/", StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                try
                {
                    string directory = path[..path.IndexOf("/Prefabs/", StringComparison.Ordinal)];
                    string family = Path.GetFileName(directory);
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    var owner = prefab.GetComponentInChildren<NativeNpcAnimator>(true);
                    int tracks = 0;
                    if (SourceTracks.Contains(family) && refreshed.Add(directory))
                    {
                        foreach (string source in Directory.GetFiles(directory + "/Models", "*.glb"))
                            tracks += RefreshTracks(source);
                    }
                    int actions = owner ? ValidateOverlays(owner) : 0;
                    rows.Add($"{path}\t{tracks}\t{actions}");
                }
                catch (Exception e)
                {
                    rows.Add($"{path}\tFAILED\t{e.Message}");
                    failures.Add(new InvalidDataException(path, e));
                    Debug.LogError($"{path}: {e}");
                }
                if ((i + 1) % 12 == 0)
                {
                    EditorUtility.UnloadUnusedAssetsImmediate(true);
                    if ((i + 1) % 60 == 0) Debug.Log($"Actor motion repair {i + 1}/{paths.Length}");
                }
            }
            NpcAnimatorPublication.Verify();
            const string log = "Logs/Studio/ActorRepair-20261120/animation";
            Directory.CreateDirectory(log);
            File.WriteAllLines(log + "/publication.tsv", rows);
            if (failures.Count != 0) throw new AggregateException("Actor motion publication", failures);
            Debug.Log($"Published actor motions across {paths.Length} prefabs.");
        }

        [MenuItem("FFOne/Animation/Publish Actor Material Tracks")]
        public static void PublishMaterialTracks()
        {
            var rows = new List<string> { "family\tpublishedBindings" };
            foreach (string family in new[] { "npc_bubbie", "npc_portal_base", "npc_unstable_nano" })
            {
                string folder = Actors + "/NPCs/" + family;
                string source = Directory.GetFiles(folder + "/Models", "*.glb").Single();
                rows.Add($"{family}\t{RefreshTracks(source)}");
            }
            const string log = "Logs/Studio/ActorRepair-20261120/animation";
            Directory.CreateDirectory(log);
            File.WriteAllLines(log + "/material-publication.tsv", rows);
            Debug.Log("Published actor material tracks for Bubbie, Fusion Gate and Unstable Nano Capsule.");
        }

        static int RefreshTracks(string source)
        {
            // GLB sub-assets are immutable. The importer reads the authored material
            // curves, events and held poses from the same file as the skeletal motion.
            AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            var clips = AssetDatabase.LoadAllAssetsAtPath(source).OfType<AnimationClip>().ToArray();
            if (clips.Length == 0) throw new InvalidDataException("No imported animation tracks: " + source);
            return clips.Sum(clip => AnimationUtility.GetCurveBindings(clip)
                .Count(binding => binding.propertyName.StartsWith("material.", StringComparison.Ordinal)));
        }

        internal static bool HoldPoseThrough(AnimationClip clip, float seconds)
        {
            if (seconds <= clip.length + .0005f) return false;
            // Extend a position or scale component. Extending only one quaternion component
            // would allow Unity to re-key the other three across a previously held pose.
            var binding = AnimationUtility.GetCurveBindings(clip).First(b => b.type == typeof(Transform)
                && (b.propertyName.StartsWith("m_LocalPosition.", StringComparison.Ordinal)
                    || b.propertyName.StartsWith("m_LocalScale.", StringComparison.Ordinal)));
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            var last = curve.keys[^1];
            last.outTangent = 0;
            curve.MoveKey(curve.length - 1, last);
            curve.AddKey(new Keyframe(seconds, last.value, 0, 0));
            AnimationUtility.SetEditorCurve(clip, binding, curve);
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.stopTime = seconds;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return true;
        }

        static int ValidateOverlays(NativeNpcAnimator owner)
        {
            if (owner.Animator.runtimeAnimatorController is not AnimatorOverrideController controller) return 0;
            var bindings = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            controller.GetOverrides(bindings);
            int count = 0;
            foreach (var pair in bindings)
            {
                if (!pair.Value || pair.Key.name.StartsWith("Motion.", StringComparison.Ordinal)) continue;
                if (!AnimationUtility.GetAnimationClipSettings(pair.Value).additiveReferencePoseClip)
                    throw new InvalidDataException("Missing additive reference on " + controller.name);
                count++;
            }
            return count;
        }
    }
}
