using System.Collections.Generic;
using System;
using FFOne.World;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // The journal contact and the NanoCom caller can be different on the same task.
    internal sealed class GameplayJournalNotice
    {
        // The server can branch to a different task than the next one in the table.
        readonly Dictionary<int, int> previousTasks = new();
        readonly List<(WorldMissionDefinition task, int previous)> entries = new();
        readonly GameplayMissionCard card = new();
        bool displayedNewTextOnly;

        internal bool NewTextOnly { get; set; } = true;
        internal bool Pending => entries.Count > 0;

        internal void OnMissionEdge(WorldMissionDefinition task, GameplayMissionEdge edge)
        {
            if (task == null || task.IsTechnical) return;
            int mission = task.MissionId;
            if (edge == GameplayMissionEdge.Start)
            {
                if (previousTasks.Remove(mission, out int previous) && !task.IsFirst && task.JournalRow > 0)
                    entries.Add((task, previous));
                return;
            }

            // A fast turn-in can finish a stage while its NanoCom call is still playing.
            if (Pending && entries[0].task.MissionId == mission) card.Clear();
            entries.RemoveAll(entry => entry.task.MissionId == mission);
            if (edge == GameplayMissionEdge.Complete) previousTasks.Remove(mission);
            else previousTasks[mission] = task.TaskId;
        }

        internal bool DismissPressed(bool editingText = false)
        {
            if (!card.Visible) return false;
            if (GameplayInput.ActivePad?.dpad.left.wasPressedThisFrame != true &&
                (editingText || Keyboard.current?.rKey.wasPressedThisFrame != true)) return false;
            Dismiss();
            return true;
        }

        internal void SetVisible(bool visible) => card.SetVisible(visible);

        internal void Tick(VisualElement parent, string language, float delta, bool visible,
            VisualElement above, VisualElement below)
        {
            if (!Pending) return;
            SetVisible(visible);
            if (!visible) return;
            while ((!card.Bound(language) || displayedNewTextOnly != NewTextOnly) && !Show(parent, language))
            {
                Dismiss();
                if (!Pending) return;
            }
            if (card.Tick(delta, above, below)) Dismiss();
        }

        internal static string UpdateText(string current, string previous, bool newTextOnly)
        {
            string text = current?.Trim();
            string before = previous?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length <= 1 || text == before) return null;
            // Some journals append dialogue to the entire transcript of the previous stage.
            if (newTextOnly && before?.Length > 1 && text.StartsWith(before, StringComparison.Ordinal)
                && char.IsWhiteSpace(text[before.Length]))
                return text.Substring(before.Length).TrimStart();
            return current;
        }

        bool Show(VisualElement parent, string language)
        {
            var (task, previous) = entries[0];
            var catalog = GameplayUiCatalog.Load();
            string text = UpdateText(catalog.Mission(task.TaskId, language)?.ActiveDescription,
                catalog.Mission(previous, language)?.ActiveDescription, NewTextOnly);
            if (text == null) return false;
            displayedNewTextOnly = NewTextOnly;
            var portrait = FFWidgets.Texture(catalog.NpcPortrait(task.JournalNpc, language));
            card.Bind(parent, language, GameplayWorldAnnotations.NpcName(task.JournalNpc, language), text,
                portrait ? portrait : GameplayJournalView.MissionIcon(task));
            return true;
        }

        void Dismiss()
        {
            entries.RemoveAt(0);
            card.Clear();
        }

        internal void Clear()
        {
            entries.Clear();
            previousTasks.Clear();
            card.Clear();
        }
    }
}
