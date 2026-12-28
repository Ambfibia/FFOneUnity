using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    internal static class ForgeAnimations
    {
        internal static void Configure(GameObject instance, string modelPath, string owner, List<string> created)
        {
            var clips = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<AnimationClip>()
                .OrderBy(clip => clip.name, StringComparer.Ordinal).ToArray();
            if (clips.Length == 0) return;

            var legacy = instance.GetComponentInChildren<Animation>(true);
            var animator = instance.GetComponentInChildren<Animator>(true);
            var root = legacy ? legacy.gameObject : animator ? animator.gameObject : instance;
            string first = legacy && legacy.clip ? legacy.clip.name : "stand1";
            string path = owner + "/Animation/" + Path.GetFileNameWithoutExtension(modelPath);
            bool actor = owner.Contains("/Characters/NPCs/", StringComparison.Ordinal) ||
                owner.Contains("/Characters/Mobs/", StringComparison.Ordinal) ||
                owner.Contains("/Characters/Fusions/", StringComparison.Ordinal);
            if (actor)
            {
                if (legacy) Object.DestroyImmediate(legacy);
                ConfigureActor(root, path + ".overrideController", clips, first, created);
                return;
            }

            var controller = StandaloneController(path + ".controller", clips, first, created);
            // Nano and effect consumers drive Animation by name. Leave their original
            // player in charge and keep the editable Mecanim graph for authoring.
            if (legacy) return;
            if (!animator) animator = root.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
        }

        static void ConfigureActor(GameObject root, string path, AnimationClip[] clips, string first,
            List<string> created)
        {
            var graph = AssetDatabase.LoadAssetAtPath<AnimatorController>(NpcAnimatorPublication.GraphPath);
            if (!graph) throw new InvalidDataException("Missing actor graph: " + NpcAnimatorPublication.GraphPath);
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorOverrideController>(path);
            AnimationClip[] extra;
            if (!controller)
            {
                EnsureAvailable(path);
                controller = new AnimatorOverrideController(graph);
                AssetDatabase.CreateAsset(controller, path);
                created.Add(path);
                var motions = Motions(clips, controller, true);
                var rest = motions.FirstOrDefault(c => NativeNpcAnimator.MotionName(c) == first + NativeNpcAnimator.LoopSuffix)
                    ?? motions.FirstOrDefault(c => NativeNpcAnimator.MotionName(c) == first)
                    ?? motions.FirstOrDefault(c => c.isLooping) ?? motions[0];
                // Absolute GLB attacks belong to the full-body layer. Only an
                // authored additive delta may be assigned to an overlay slot.
                extra = NpcAnimatorPublication.Bind(controller, motions, rest, new Dictionary<string, AnimationClip>());
                AssetDatabase.SaveAssetIfDirty(controller);
            }
            else
            {
                if (controller.runtimeAnimatorController != graph || !controller["Motion.Rest"])
                    throw new InvalidDataException("Incompatible actor overrides: " + path);
                var bindings = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                controller.GetOverrides(bindings);
                var bound = bindings.Where(p => p.Value && p.Key.name.StartsWith("Motion.", StringComparison.Ordinal))
                    .Select(p => NativeNpcAnimator.MotionName(p.Value)).ToHashSet(StringComparer.Ordinal);
                extra = clips.Where(c => !c.legacy && !bound.Contains(NativeNpcAnimator.MotionName(c))).ToArray();
            }

            var actor = root.GetComponent<NativeNpcAnimator>();
            if (!actor) actor = root.AddComponent<NativeNpcAnimator>();
            var animator = actor.Animator;
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.keepAnimatorStateOnDisable = true;
            using var serialized = new SerializedObject(actor);
            serialized.FindProperty("animator").objectReferenceValue = animator;
            var sequence = serialized.FindProperty("sequenceMotions");
            sequence.arraySize = extra.Length;
            for (int i = 0; i < extra.Length; i++)
                sequence.GetArrayElementAtIndex(i).objectReferenceValue = extra[i];
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        static AnimatorController StandaloneController(string path, AnimationClip[] clips, string first, List<string> created)
        {
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (controller) return controller;
            EnsureAvailable(path);
            controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            if (!controller) throw new IOException("Unable to create animation controller: " + path);
            created.Add(path);
            var machine = controller.layers[0].stateMachine;
            var motions = Motions(clips, controller, false);
            for (int i = 0; i < motions.Length; i++)
            {
                var clip = motions[i];
                var state = machine.AddState(clip.name, new Vector3(300 + i / 8 * 260, i % 8 * 80));
                state.motion = clip;
                if (clip.name == first) machine.defaultState = state;
                EditorUtility.SetDirty(state);
            }
            EditorUtility.SetDirty(machine);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            return controller;
        }

        static AnimationClip[] Motions(AnimationClip[] clips, RuntimeAnimatorController controller, bool actor)
        {
            // NativeGltfAnimationImport supplies non-legacy sub-assets for Forge
            // actors. Plain GLBs can have only the legacy clips from the preset.
            var imported = clips.Where(clip => !clip.legacy).ToArray();
            if (imported.Length != 0) return imported;
            var motions = new List<AnimationClip>();
            foreach (var source in clips)
            {
                bool loop = actor
                    ? source.name is "stand1" or "stand2" or "stand3" or "stand4" or "stand" or
                        "walk" or "run" or "ready" or "idle" or "nif-default" or "sleep" or "stun"
                    : source.isLooping || source.wrapMode == WrapMode.Loop;
                var motion = Object.Instantiate(source);
                motion.name = source.name + (actor && loop ? NativeNpcAnimator.LoopSuffix : "");
                motion.hideFlags = HideFlags.None;
                motion.legacy = false;
                motion.wrapMode = loop ? WrapMode.Loop : WrapMode.ClampForever;
                var settings = AnimationUtility.GetAnimationClipSettings(motion);
                settings.loopTime = loop;
                if (!loop) settings.loopBlend = false;
                AnimationUtility.SetAnimationClipSettings(motion, settings);
                AssetDatabase.AddObjectToAsset(motion, controller);
                motions.Add(motion);
            }
            return motions.ToArray();
        }

        static void EnsureAvailable(string path)
        {
            if (File.Exists(path) || AssetDatabase.LoadMainAssetAtPath(path))
                throw new IOException("Conflicting animation asset: " + path);
        }
    }
}
