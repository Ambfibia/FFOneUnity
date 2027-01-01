using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace FFOne.Editor
{
    public static class NpcAnimatorPublication
    {
        const string Folder = "Assets/Characters";
        public const string GraphPath = Folder + "/Animation/Actor.controller";
        static readonly string[] Owners = { Folder + "/NPCs", Folder + "/Mobs", Folder + "/Fusions" };

        public static AnimatorController Graph() => AnimatorGraphLayout.Load(GraphPath);

        // Keep the batch entry point without recreating the clips referenced by every actor.
        public static void Rebuild() => ValidateGraph(Graph());

        internal static void ValidateGraph(AnimatorController graph)
        {
            AnimatorGraphLayout.RequireLayer(graph, NativeNpcAnimator.Layer, 0);
            AnimatorGraphLayout.RequireParameters(graph, AnimatorControllerParameterType.Float, NativeNpcAnimator.SpeedParameter);
            AnimatorGraphLayout.RequireParameters(graph, AnimatorControllerParameterType.Bool, "Immediate", "ReturnToReady");
            var requests = NativeNpcAnimator.Requests;
            AnimatorGraphLayout.RequireParameters(graph, AnimatorControllerParameterType.Trigger,
                requests.Values.Select(request => request.Trigger).Distinct().ToArray());
            AnimatorGraphLayout.RequireParameters(graph, AnimatorControllerParameterType.Int,
                requests.Values.Select(request => request.Selector).Where(name => name != null).Distinct().ToArray());

            // Play addresses states by their full path. Additional states and transitions are free to change.
            var states = graph.layers.Where(layer => layer.stateMachine)
                .SelectMany(layer => AnimatorGraphLayout.States(layer.stateMachine, layer.name))
                .Where(item => requests.ContainsKey(item.path))
                .ToDictionary(item => item.path, item => item.state);
            foreach (string path in requests.Keys)
            {
                if (!states.TryGetValue(path, out var state))
                    throw new InvalidDataException($"Missing state in {GraphPath}: {path}");
                if (!path.EndsWith(".Empty", StringComparison.Ordinal) &&
                    (state.motion is not AnimationClip slot || slot.name != path))
                    throw new InvalidDataException($"Invalid motion slot in {GraphPath}: {path}");
            }
        }

        internal static AnimationClip[] Bind(AnimatorOverrideController target, IEnumerable<AnimationClip> clips, AnimationClip initial)
        {
            var motions = clips.ToDictionary(NativeNpcAnimator.MotionName, StringComparer.Ordinal);
            // Cinematic slots belong to the live actor. Additive overlays are authored separately.
            var slots = NativeNpcAnimator.Requests.Keys.Where(name => name.StartsWith("Motion.", StringComparison.Ordinal) &&
                !name.StartsWith("Motion.Cinematic.", StringComparison.Ordinal));
            string path = AssetDatabase.GetAssetPath(target);
            var missing = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            foreach (var pair in AnimatorGraphLayout.RequiredBindings(target, slots))
            {
                string slot = pair.Key.name;
                ValidateOverride(pair, path);
                AnimationClip clip;
                if (slot == "Motion.Rest") clip = initial;
                else motions.Remove(slot[(slot.LastIndexOf('.') + 1)..], out clip);
                if (!pair.Value && clip) missing.Add(new KeyValuePair<AnimationClip, AnimationClip>(pair.Key, clip));
            }
            if (missing.Count != 0)
            {
                target.ApplyOverrides(missing);
                EditorUtility.SetDirty(target);
            }
            return motions.Values.ToArray();
        }

        static void ValidateOverride(KeyValuePair<AnimationClip, AnimationClip> pair, string path)
        {
            if (!pair.Value || !NativeNpcAnimator.Requests.ContainsKey(pair.Key.name)) return;
            if (pair.Value.legacy || pair.Key.name != "Motion.Rest" &&
                !pair.Key.name.EndsWith("." + NativeNpcAnimator.MotionName(pair.Value), StringComparison.Ordinal))
                throw new InvalidDataException("Invalid actor slot: " + path + " " + pair.Key.name);
        }

        public static void RefreshSelected()
        {
            var graph = Graph();
            ValidateGraph(graph);
            foreach (var prefab in Selection.GetFiltered<GameObject>(SelectionMode.Assets))
            {
                string path = AssetDatabase.GetAssetPath(prefab);
                if (!path.EndsWith(".prefab", StringComparison.Ordinal)) continue;
                foreach (var owner in prefab.GetComponentsInChildren<NativeNpcAnimator>(true))
                {
                    if (owner.Animator.runtimeAnimatorController is not AnimatorOverrideController target ||
                        target.runtimeAnimatorController != graph) continue;
                    var rest = target["Motion.Rest"];
                    string model = AssetDatabase.GetAssetPath(rest);
                    if (!model.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) continue;
                    using var serialized = new SerializedObject(owner);
                    var sequence = serialized.FindProperty("sequenceMotions");
                    var existing = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < sequence.arraySize; i++)
                        if (sequence.GetArrayElementAtIndex(i).objectReferenceValue is AnimationClip clip)
                            existing.Add(NativeNpcAnimator.MotionName(clip));
                    var clips = AssetDatabase.LoadAllAssetsAtPath(model).OfType<AnimationClip>()
                        .Where(c => !c.legacy && !existing.Contains(NativeNpcAnimator.MotionName(c)));
                    Undo.RecordObject(target, "Fill missing actor overrides");
                    foreach (var extra in Bind(target, clips, rest))
                    {
                        sequence.arraySize++;
                        sequence.GetArrayElementAtIndex(sequence.arraySize - 1).objectReferenceValue = extra;
                    }
                    if (serialized.ApplyModifiedProperties()) PrefabUtility.SavePrefabAsset(prefab);
                    AssetDatabase.SaveAssetIfDirty(target);
                }
            }
        }

        public static void Verify()
        {
            var graph = Graph();
            ValidateGraph(graph);
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", Owners))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".prefab", StringComparison.Ordinal)) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                foreach (var actor in prefab.GetComponentsInChildren<NativeNpcAnimator>(true))
                {
                    if (!actor.Animator || actor.Animator.applyRootMotion ||
                        actor.Animator.runtimeAnimatorController is not AnimatorOverrideController overrides ||
                        overrides.runtimeAnimatorController != graph || !overrides["Motion.Rest"])
                        throw new InvalidDataException("Invalid actor controller: " + path);
                    var entries = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                    overrides.GetOverrides(entries);
                    foreach (var pair in entries) ValidateOverride(pair, path);
                }
            }
        }
    }
}
