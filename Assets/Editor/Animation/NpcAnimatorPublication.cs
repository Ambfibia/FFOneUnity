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
    public static class NpcAnimatorPublication
    {
        const string Folder = "Assets/Characters";
        public const string GraphPath = Folder + "/Animation/Actor.controller";
        static readonly string[] Owners = { Folder + "/NPCs", Folder + "/Mobs", Folder + "/Fusions" };

        public static AnimatorController Graph()
        {
            var saved = AssetDatabase.LoadAssetAtPath<AnimatorController>(GraphPath);
            if (saved) return saved;
            if (!AssetDatabase.IsValidFolder(Folder + "/Animation")) AssetDatabase.CreateFolder(Folder, "Animation");
            var graph = AnimatorController.CreateAnimatorControllerAtPath(GraphPath);
            Build(graph);
            return graph;
        }

        [MenuItem("FFOne/Animation/Rebuild Actor Controller")]
        public static void Rebuild()
        {
            var graph = AssetDatabase.LoadAssetAtPath<AnimatorController>(GraphPath);
            if (graph) Build(graph);
            else Graph();
        }

        static void Build(AnimatorController graph)
        {
            // Reuse the state machines, states and particularly the placeholder clips.
            // The published AnimatorOverrideControllers bind to their local file IDs.
            var slots = AssetDatabase.LoadAllAssetsAtPath(GraphPath).OfType<AnimationClip>()
                .ToDictionary(clip => clip.name, StringComparer.Ordinal);
            graph.parameters = Array.Empty<AnimatorControllerParameter>();
            graph.AddParameter(new AnimatorControllerParameter
            {
                name = NativeNpcAnimator.SpeedParameter, type = AnimatorControllerParameterType.Float, defaultFloat = 1
            });
            graph.AddParameter("Immediate", AnimatorControllerParameterType.Bool);
            graph.AddParameter("ReturnToReady", AnimatorControllerParameterType.Bool);
            foreach (var trigger in NativeNpcAnimator.Requests.Values.Select(request => request.Trigger).Distinct())
                graph.AddParameter(trigger, AnimatorControllerParameterType.Trigger);
            foreach (var selector in NativeNpcAnimator.Requests.Values.Select(request => request.Selector).Distinct())
                if (selector != null) graph.AddParameter(selector, AnimatorControllerParameterType.Int);

            var layers = graph.layers;
            var layer = layers[0];
            layer.name = NativeNpcAnimator.Layer;
            var root = layer.stateMachine;
            root.name = layer.name;
            graph.layers = layers;
            ClearTransitions(root);
            root.entryPosition = new Vector3(430, -60);
            root.anyStatePosition = new Vector3(0, 310);
            root.exitPosition = new Vector3(870, -60);
            var rest = State(root, "Rest", "Motion.Rest", 430, 40);
            var ready = State(root, "ready (Loop)", "Motion.ready (Loop)", 870, 310);
            root.defaultState = rest;
            Route("Rest", rest);
            Route("Ready", ready);
            int row = 0;
            foreach (var motions in NativeNpcAnimator.MotionGroups.GroupBy(item => item.Group))
            {
                string name = motions.Key;
                var group = root.stateMachines.Select(child => child.stateMachine).SingleOrDefault(child => child.name == name);
                if (!group) group = root.AddStateMachine(name);
                var children = root.stateMachines;
                int index = Array.FindIndex(children, item => item.stateMachine == group);
                children[index].position = new Vector3(430, 150 + row++ * 105);
                root.stateMachines = children;
                ClearTransitions(group);
                int middle = (motions.Sum(m => m.States.Length) - 1) * 37;
                group.entryPosition = new Vector3(0, middle);
                group.anyStatePosition = new Vector3(0, -90);
                group.parentStateMachinePosition = new Vector3(815, middle);
                group.exitPosition = new Vector3(815, -90);
                Route("Play" + name, group);
                int y = 0;
                foreach (string stateName in motions.SelectMany(motion => motion.States))
                {
                    string slot = root.name + "." + name + "." + stateName;
                    var state = State(group, stateName, slot, 400, y);
                    var request = NativeNpcAnimator.Requests[slot];
                    if (y == 0 || stateName == "stand1 (Loop)") group.defaultState = state;
                    y += 74;
                    var enter = group.AddEntryTransition(state);
                    enter.name = $"{request.Selector} {request.Value} - {stateName}";
                    if (request.Selector == "Stand") enter.AddCondition(AnimatorConditionMode.Equals, 0, "Gait");
                    enter.AddCondition(AnimatorConditionMode.Equals, request.Value, request.Selector);
                    Persist(enter);
                    if (stateName is "melee1" or "melee2" or "melee3" or "attack1" or "hit" or "wound")
                    {
                        var end = End(state, ready, .15f);
                        end.AddCondition(AnimatorConditionMode.If, 0, "ReturnToReady");
                    }
                }
                if (name == "Locomotion")
                {
                    var walk = group.states.Single(child => child.state.name == "walk (Loop)").state;
                    var run = group.states.Single(child => child.state.name == "run (Loop)").state;
                    Gait(walk, run);
                    Gait(run, walk);
                }
                Persist(group);
            }
            foreach (var (name, states) in NativeNpcAnimator.OverlayGroups) Overlay(name, states);
            Persist(root);
            EditorUtility.SetDirty(graph);
            AssetDatabase.SaveAssetIfDirty(graph);

            void Route(string trigger, Object destination)
            {
                // The group's Entry node selects the bound motion after the cut or blend.
                AddRoute(0);
                if (trigger == "PlayLocomotion")
                {
                    AddRoute(.3f).AddCondition(AnimatorConditionMode.Equals, 0, "Gait");
                    AddRoute(.15f).AddCondition(AnimatorConditionMode.Greater, 0, "Gait");
                }
                else AddRoute(.15f);

                AnimatorStateTransition AddRoute(float duration)
                {
                    var route = destination is AnimatorState state ? root.AddAnyStateTransition(state)
                        : root.AddAnyStateTransition((AnimatorStateMachine)destination);
                    string target = duration == .3f ? "Stand" : destination.name;
                    route.name = (duration == 0 ? "Cut to " : "Blend to ") + target;
                    Configure(route, trigger, duration);
                    route.AddCondition(duration == 0 ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, "Immediate");
                    return route;
                }
            }

            void Gait(AnimatorState source, AnimatorState destination)
            {
                source.tag = "Moving";
                var transition = source.AddTransition(destination);
                transition.name = "Change gait to " + destination.name;
                Configure(transition, null, .15f);
                // A sustained gait value must not restart the blend from its source.
                transition.interruptionSource = TransitionInterruptionSource.Destination;
                transition.AddCondition(AnimatorConditionMode.Equals, NativeNpcAnimator.Requests[destination.motion.name].Value, "Gait");
            }

            void Overlay(string name, string[] actions)
            {
                if (!graph.layers.Any(item => item.name == name)) graph.AddLayer(name);
                var all = graph.layers;
                var overlay = all.Single(item => item.name == name);
                overlay.blendingMode = AnimatorLayerBlendingMode.Additive;
                overlay.defaultWeight = 0;
                graph.layers = all;
                var machine = overlay.stateMachine;
                ClearTransitions(machine);
                foreach (string action in actions)
                {
                    string slot = name + "." + action;
                    var request = NativeNpcAnimator.Requests[slot];
                    bool empty = action == "Empty";
                    var state = State(machine, action, empty ? null : slot, 0, 0);
                    if (empty) machine.defaultState = state;
                    else if (!action.EndsWith(NativeNpcAnimator.LoopSuffix, StringComparison.Ordinal))
                        End(state, machine.defaultState, 0);
                    var transition = machine.AddAnyStateTransition(state);
                    transition.name = $"{name} {request.Value} - {action}";
                    Configure(transition, request.Trigger, 0);
                    transition.AddCondition(AnimatorConditionMode.Equals, request.Value, request.Selector);
                }
                AnimatorGraphLayout.ArrangeOverlay(machine);
                Persist(machine);
            }

            AnimatorState State(AnimatorStateMachine machine, string name, string slot, int x, int y)
            {
                var state = machine.states.Select(child => child.state).SingleOrDefault(child => child.name == name);
                if (!state) state = machine.AddState(name);
                var children = machine.states;
                int index = Array.FindIndex(children, item => item.state == state);
                children[index].position = new Vector3(x, y);
                machine.states = children;
                if (slot != null)
                {
                    if (!slots.TryGetValue(slot, out var clip))
                    {
                        clip = new AnimationClip { name = slot, hideFlags = HideFlags.HideInHierarchy };
                        var playback = AnimationUtility.GetAnimationClipSettings(clip);
                        playback.loopTime = name.EndsWith(NativeNpcAnimator.LoopSuffix, StringComparison.Ordinal);
                        AnimationUtility.SetAnimationClipSettings(clip, playback);
                        Persist(clip);
                    }
                    state.motion = clip;
                }
                state.writeDefaultValues = slot != null && slot.StartsWith("Motion.", StringComparison.Ordinal);
                if (state.writeDefaultValues)
                {
                    state.speedParameter = NativeNpcAnimator.SpeedParameter;
                    state.speedParameterActive = true;
                }
                Persist(state);
                return state;
            }

            void Configure(AnimatorStateTransition transition, string trigger, float seconds)
            {
                transition.hasExitTime = false;
                transition.hasFixedDuration = true;
                transition.canTransitionToSelf = true;
                transition.interruptionSource = TransitionInterruptionSource.SourceThenDestination;
                transition.orderedInterruption = false;
                transition.duration = seconds;
                if (trigger != null) transition.AddCondition(AnimatorConditionMode.If, 0, trigger);
                Persist(transition);
            }

            AnimatorStateTransition End(AnimatorState from, AnimatorState to, float seconds)
            {
                var transition = from.AddTransition(to);
                transition.name = from.name + " to " + to.name;
                transition.hasExitTime = true;
                transition.exitTime = 1;
                transition.hasFixedDuration = true;
                transition.duration = seconds;
                transition.interruptionSource = TransitionInterruptionSource.SourceThenDestination;
                transition.orderedInterruption = false;
                Persist(transition);
                return transition;
            }

            void Persist(Object value)
            {
                if (!AssetDatabase.Contains(value)) AssetDatabase.AddObjectToAsset(value, graph);
                EditorUtility.SetDirty(value);
            }
        }

        static void ClearTransitions(AnimatorStateMachine machine)
        {
            foreach (var transition in machine.anyStateTransitions) machine.RemoveAnyStateTransition(transition);
            foreach (var transition in machine.entryTransitions) machine.RemoveEntryTransition(transition);
            foreach (var child in machine.states)
                foreach (var transition in child.state.transitions) child.state.RemoveTransition(transition);
        }

        internal static AnimationClip[] Bind(AnimatorOverrideController target, IEnumerable<AnimationClip> clips,
            AnimationClip initial, Dictionary<string, AnimationClip> overlays)
        {
            var motions = clips.ToDictionary(NativeNpcAnimator.MotionName, StringComparer.Ordinal);
            var overrides = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            foreach (var slot in target.runtimeAnimatorController.animationClips)
            {
                AnimationClip clip;
                if (slot.name == "Motion.Rest") clip = initial;
                else if (slot.name.StartsWith("Motion.Cinematic.", StringComparison.Ordinal)) continue;
                else if (slot.name.StartsWith("Motion.", StringComparison.Ordinal))
                    motions.Remove(slot.name[(slot.name.LastIndexOf('.') + 1)..], out clip);
                else overlays.TryGetValue(slot.name, out clip);
                overrides.Add(new KeyValuePair<AnimationClip, AnimationClip>(slot, clip));
            }
            target.ApplyOverrides(overrides);
            EditorUtility.SetDirty(target);
            return motions.Values.ToArray();
        }

        [MenuItem("FFOne/Animation/Refresh Selected Actor Overrides")]
        public static void RefreshSelected()
        {
            foreach (var prefab in Selection.GetFiltered<GameObject>(SelectionMode.Assets))
            {
                string path = AssetDatabase.GetAssetPath(prefab);
                if (!path.EndsWith(".prefab", StringComparison.Ordinal)) continue;
                foreach (var owner in prefab.GetComponentsInChildren<NativeNpcAnimator>(true))
                {
                    if (owner.Animator.runtimeAnimatorController is not AnimatorOverrideController target ||
                        target.runtimeAnimatorController != Graph()) continue;
                    var rest = target["Motion.Rest"];
                    string model = AssetDatabase.GetAssetPath(rest);
                    if (!model.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) continue;
                    var clips = AssetDatabase.LoadAllAssetsAtPath(model).OfType<AnimationClip>().Where(c => !c.legacy);
                    var current = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                    target.GetOverrides(current);
                    var overlays = current.Where(p => p.Value && !p.Key.name.StartsWith("Motion.", StringComparison.Ordinal))
                        .ToDictionary(p => p.Key.name, p => p.Value);
                    var extra = Bind(target, clips, rest, overlays);
                    using var serialized = new SerializedObject(owner);
                    var sequence = serialized.FindProperty("sequenceMotions");
                    sequence.arraySize = extra.Length;
                    for (int i = 0; i < extra.Length; i++)
                        sequence.GetArrayElementAtIndex(i).objectReferenceValue = extra[i];
                    if (serialized.ApplyModifiedProperties()) PrefabUtility.SavePrefabAsset(prefab);
                    AssetDatabase.SaveAssetIfDirty(target);
                }
            }
        }

        [MenuItem("FFOne/Animation/Validate NPC Controllers")]
        public static void Verify()
        {
            var graph = AssetDatabase.LoadAssetAtPath<AnimatorController>(GraphPath);
            if (!graph) throw new InvalidDataException("Missing shared actor controller.");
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
                    foreach (var pair in entries.Where(p => p.Value))
                    {
                        if (pair.Value.legacy || pair.Key.name != "Motion.Rest" &&
                            !pair.Key.name.EndsWith("." + NativeNpcAnimator.MotionName(pair.Value), StringComparison.Ordinal))
                            throw new InvalidDataException("Invalid actor slot: " + path + " " + pair.Key.name);
                    }
                }
            }
        }
    }
}
