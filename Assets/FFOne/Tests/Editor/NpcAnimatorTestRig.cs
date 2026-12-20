using System;
using FFOne.Content;
using UnityEditor;
using FFOne.Editor;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.Tests
{
    sealed class NpcAnimatorTestRig : IDisposable
    {
        readonly string path;
        public NativeNpcAnimator Animation { get; }
        public Animator Animator => Animation.Animator;

        public NpcAnimatorTestRig(GameObject root, params (string Name, bool Loop, float End)[] motions)
        {
            path = AssetDatabase.GenerateUniqueAssetPath("Assets/FFOne/Tests/Editor/NpcAnimatorFixture.overrideController");
            var controller = new AnimatorOverrideController(NpcAnimatorPublication.Graph());
            AssetDatabase.CreateAsset(controller, path);
            var clips = new List<AnimationClip>();
            foreach (var motion in motions)
            {
                string name = motion.Name + (motion.Loop ? NativeNpcAnimator.LoopSuffix : "");
                var clip = new AnimationClip { name = name };
                clip.SetCurve("", typeof(Transform), "localScale.x", AnimationCurve.Constant(0, 1, 1));
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = motion.Loop;
                AnimationUtility.SetAnimationClipSettings(clip, settings);
                if (motion.End > 0) AnimationUtility.SetAnimationEvents(clip,
                    new[] { new AnimationEvent { time = motion.End, functionName = "FFOneAnimationEnd" } });
                AssetDatabase.AddObjectToAsset(clip, controller);
                clips.Add(clip);
            }
            var extra = NpcAnimatorPublication.Bind(controller, clips, clips[0], new Dictionary<string, AnimationClip>());
            AssetDatabase.SaveAssetIfDirty(controller);
            Animation = root.AddComponent<NativeNpcAnimator>();
            using var serialized = new SerializedObject(Animation);
            var sequence = serialized.FindProperty("sequenceMotions");
            sequence.arraySize = extra.Length;
            for (int i = 0; i < extra.Length; i++) sequence.GetArrayElementAtIndex(i).objectReferenceValue = extra[i];
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Animator.runtimeAnimatorController = controller;
            Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            Animator.Rebind();
            Animator.Update(0);
        }

        public void Advance(float duration)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt(duration * 60));
            for (int i = 0; i < steps; i++) Animator.Update(duration / steps);
        }

        public void Dispose()
        {
            if (Animation) Animator.runtimeAnimatorController = null;
            AssetDatabase.DeleteAsset(path);
        }
    }
}
