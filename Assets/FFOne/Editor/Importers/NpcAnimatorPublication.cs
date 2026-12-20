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
        const string Folder = "Assets/FFOne/Content/Characters";
        public const string GraphPath = Folder + "/Animation/Actor.controller";
        static readonly string[] Owners = { Folder + "/NPCs", Folder + "/Mobs", Folder + "/Fusions" };

        // Slot names double as trigger names. Only the shared graph knows the
        // transition durations and the automatic returns on the additive layers.
        public static AnimatorController Graph()
        {
            var saved = AssetDatabase.LoadAssetAtPath<AnimatorController>(GraphPath);
            if (saved) return saved;
            if (!AssetDatabase.IsValidFolder(Folder + "/Animation")) AssetDatabase.CreateFolder(Folder, "Animation");
            var graph = AnimatorController.CreateAnimatorControllerAtPath(GraphPath);
            graph.AddParameter(new AnimatorControllerParameter
            {
                name = NativeNpcAnimator.SpeedParameter, type = AnimatorControllerParameterType.Float, defaultFloat = 1
            });
            graph.AddParameter("Immediate", AnimatorControllerParameterType.Bool);
            var layer = graph.layers[0];
            layer.name = NativeNpcAnimator.Layer;
            var root = layer.stateMachine;
            root.name = layer.name;
            root.entryPosition = new Vector3(30, 70);
            root.anyStatePosition = new Vector3(30, 320);
            root.exitPosition = new Vector3(1070, 70);
            root.defaultState = Add(root, root, "Rest", 310, 70);
            Add(root, root, "ready (Loop)", 640, 70);
            Group("Locomotion", 170, "stand1 (Loop)", "stand2 (Loop)", "stand3 (Loop)", "stand4 (Loop)",
                "walk (Loop)", "run (Loop)", "nif-default (Loop)", "idle (Loop)", "stand (Loop)");
            Group("Conditions", 270, "death", "die", "stun (Loop)", "sleep (Loop)", "hit", "wound", "dodge");
            Group("Actions", 370, "melee1", "melee2", "melee3", "attack1", "woundupper", "melee1upper", "melee2upper", "dodgeupper");
            Group("Skills", 470, "skill0", "skill1", "skill2", "skill3", "corruptak", "readyspell", "megatak_readyspell",
                "corruptak_readyspell", "readyspell (Loop)", "corruptak_readyspell (Loop)", "megatak_readyspell (Loop)");
            Group("Cinematic", 570, "A", "B");
            graph.layers = new[] { layer };
            Overlay(NativeNpcAnimator.AttackLayer, "melee1", "melee2", "melee3");
            Overlay(NativeNpcAnimator.WoundLayer, "wound");
            EditorUtility.SetDirty(root);
            EditorUtility.SetDirty(graph);
            AssetDatabase.SaveAssetIfDirty(graph);
            return graph;

            void Group(string name, int y, params string[] names)
            {
                var group = root.AddStateMachine(name, new Vector3(420, y));
                Persist(group);
                group.entryPosition = new Vector3(-120, 10);
                group.exitPosition = new Vector3(-120, 160);
                group.anyStatePosition = new Vector3(-120, 85);
                group.parentStateMachinePosition = new Vector3(-120, 235);
                for (int i = 0; i < names.Length; i++)
                    Add(root, group, names[i], 130 + i % 3 * 270, 10 + i / 3 * 90);
            }

            void Overlay(string name, params string[] actions)
            {
                graph.AddLayer(name);
                var layers = graph.layers;
                layers[^1].blendingMode = AnimatorLayerBlendingMode.Additive;
                layers[^1].defaultWeight = 0;
                graph.layers = layers;
                var machine = layers[^1].stateMachine;
                machine.entryPosition = new Vector3(0, 50);
                machine.anyStatePosition = new Vector3(0, 220);
                machine.exitPosition = new Vector3(1000, 50);
                var empty = machine.AddState("Empty", new Vector3(710, 50));
                empty.writeDefaultValues = false;
                Persist(empty);
                machine.defaultState = empty;
                Request(machine, empty, name + ".Empty", 0);
                int index = 0;
                foreach (string action in actions)
                {
                    var state = Add(machine, machine, action, 340, 160 + index * 90);
                    var end = state.AddTransition(empty);
                    end.hasExitTime = true;
                    end.exitTime = 1;
                    end.duration = 0;
                    Persist(end);
                    Add(machine, machine, action + NativeNpcAnimator.LoopSuffix, 710, 160 + index++ * 90);
                }
                EditorUtility.SetDirty(machine);
            }

            AnimatorState Add(AnimatorStateMachine machine, AnimatorStateMachine parent, string name, int x, int y)
            {
                var state = parent.AddState(name, new Vector3(x, y));
                string slot = machine.name + "." + (parent == machine ? "" : parent.name + ".") + name;
                state.motion = new AnimationClip { name = slot, hideFlags = HideFlags.HideInHierarchy };
                var placeholder = (AnimationClip)state.motion;
                var playback = AnimationUtility.GetAnimationClipSettings(placeholder);
                playback.loopTime = name.EndsWith(NativeNpcAnimator.LoopSuffix, StringComparison.Ordinal);
                AnimationUtility.SetAnimationClipSettings(placeholder, playback);
                Persist(placeholder);
                state.writeDefaultValues = machine == root;
                if (machine == root)
                {
                    state.speedParameter = NativeNpcAnimator.SpeedParameter;
                    state.speedParameterActive = true;
                    Request(machine, state, slot, 0, AnimatorConditionMode.If);
                    Request(machine, state, slot, name.StartsWith("stand", StringComparison.Ordinal) ? .3f : .15f,
                        AnimatorConditionMode.IfNot);
                }
                else Request(machine, state, slot, 0);
                Persist(state);
                return state;
            }

            void Request(AnimatorStateMachine machine, AnimatorState state, string trigger, float seconds,
                AnimatorConditionMode? immediate = null)
            {
                if (immediate != AnimatorConditionMode.IfNot) graph.AddParameter(trigger, AnimatorControllerParameterType.Trigger);
                var transition = machine.AddAnyStateTransition(state);
                transition.hasExitTime = false;
                transition.hasFixedDuration = true;
                transition.canTransitionToSelf = true;
                transition.interruptionSource = TransitionInterruptionSource.SourceThenDestination;
                transition.orderedInterruption = false;
                transition.duration = seconds;
                transition.AddCondition(AnimatorConditionMode.If, 0, trigger);
                if (immediate.HasValue) transition.AddCondition(immediate.Value, 0, "Immediate");
                Persist(transition);
            }

            void Persist(Object value)
            {
                if (!AssetDatabase.Contains(value)) AssetDatabase.AddObjectToAsset(value, graph);
                EditorUtility.SetDirty(value);
            }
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
