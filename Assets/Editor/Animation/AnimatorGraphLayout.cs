using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace FFOne.Editor
{
    // Controllers are authored assets. Their sub-asset IDs are keys in the published overrides.
    internal static class AnimatorGraphLayout
    {
        internal static AnimatorController Load(string path)
        {
            var graph = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (!graph) throw new InvalidDataException($"Missing Animator Controller at {path}. Restore the asset and its .meta file.");
            return graph;
        }

        internal static void RequireLayer(AnimatorController graph, string name, int index = -1)
        {
            var layers = graph.layers;
            int found = Array.FindIndex(layers, layer => layer.name == name);
            if (found < 0 || !layers[found].stateMachine)
                throw new InvalidDataException($"{graph.name} requires Animator layer '{name}'.");
            if (index >= 0 && found != index)
                throw new InvalidDataException($"{graph.name} requires Animator layer '{name}' at index {index}.");
        }

        internal static List<KeyValuePair<AnimationClip, AnimationClip>> RequiredBindings(
            AnimatorOverrideController controller, IEnumerable<string> names)
        {
            // GetOverrides returns one key per distinct clip, even when several layers share it.
            var bindings = new List<KeyValuePair<AnimationClip, AnimationClip>>(controller.overridesCount);
            controller.GetOverrides(bindings);
            var required = new HashSet<string>(names, StringComparer.Ordinal);
            bindings.RemoveAll(pair => !required.Contains(pair.Key.name));
            foreach (var pair in bindings)
                if (!required.Remove(pair.Key.name))
                    throw new InvalidDataException($"Ambiguous motion slot '{pair.Key.name}' in {controller.name}.");
            if (required.Count != 0)
                throw new InvalidDataException($"Missing motion slot '{required.First()}' in {controller.name}.");
            return bindings;
        }

        internal static void RequireParameters(AnimatorController graph, AnimatorControllerParameterType type, params string[] names)
        {
            var parameters = graph.parameters;
            foreach (string name in names)
                if (!parameters.Any(parameter => parameter.name == name && parameter.type == type))
                    throw new InvalidDataException($"{graph.name} requires {type} parameter '{name}'.");
        }

        internal static IEnumerable<(string path, AnimatorState state)> States(AnimatorStateMachine machine, string path)
        {
            foreach (var child in machine.states)
                yield return (path + "." + child.state.name, child.state);
            foreach (var child in machine.stateMachines)
                foreach (var state in States(child.stateMachine, path + "." + child.stateMachine.name))
                    yield return state;
        }
    }
}
