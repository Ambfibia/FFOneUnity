using FFOne.Content;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace FFOne.Editor
{
    internal static class AnimatorGraphLayout
    {
        // Leave a clear horizontal path between Any State and the empty overlay.
        internal static void ArrangeOverlay(AnimatorStateMachine machine)
        {
            var children = machine.states;
            int middle = (children.Length - 2) * 45;
            machine.entryPosition = new Vector3(900, middle - 165);
            machine.anyStatePosition = new Vector3(0, middle);
            machine.exitPosition = new Vector3(900, middle + 165);
            int row = 0;
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i].state == machine.defaultState)
                    children[i].position = new Vector3(880, middle);
                else
                {
                    int y = row++ * 90;
                    children[i].position = new Vector3(440, y + (y < middle ? -45 : 45));
                }
            }
            machine.states = children;
        }

        internal static void ArrangeActions(AnimatorStateMachine group)
        {
            var children = group.states;
            int middle = (children.Length - 1) * 36;
            group.entryPosition = new Vector3(0, middle);
            group.exitPosition = new Vector3(850, -90);
            group.parentStateMachinePosition = new Vector3(850, middle);
            for (int i = 0; i < children.Length; i++) children[i].position = new Vector3(410, i * 72);
            group.states = children;
        }

        internal static void ArrangePlayerLayers(AnimatorController controller)
        {
            foreach (var layer in controller.layers)
            {
                var machine = layer.stateMachine;
                if (layer.name == NativePlayerAnimator.BaseLayer)
                {
                    var children = machine.stateMachines;
                    int row = 0;
                    for (int i = 0; i < children.Length; i++)
                    {
                        if (children[i].stateMachine.name == "Locomotion") continue;
                        children[i].position = new Vector3(440, row * 90 + (row < 4 ? -45 : 45));
                        row++;
                    }
                    machine.stateMachines = children;
                    machine.entryPosition = new Vector3(900, 0);
                    machine.anyStatePosition = new Vector3(0, 360);
                    machine.exitPosition = new Vector3(900, 720);
                }
                else if (layer.name is NativePlayerAnimator.UpperLayer or NativePlayerAnimator.DamageLayer)
                    ArrangeOverlay(machine);
                else
                {
                    ArrangeActions(machine);
                    machine.entryPosition = new Vector3(410, -90);
                    machine.anyStatePosition = new Vector3(0, (machine.states.Length - 1) * 36);
                }
                EditorUtility.SetDirty(machine);
            }
        }
    }
}
