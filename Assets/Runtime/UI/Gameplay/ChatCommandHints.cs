using System;
using System.Collections.Generic;
using FFOne.Network;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class ChatCommandHints
    {
        readonly VisualElement panel;
        readonly TextField input;
        readonly Func<string, IEnumerable<(int Id, string Name)>> locationChoices;
        readonly List<Button> rows;
        readonly Label title, description, example, keys, count;
        readonly List<(ChatCommand Command, string Caption, string Completion)> matches = new();
        int selected, first;
        char prefix;
        bool russian;
        string nextArgument;

        internal bool Visible => matches.Count > 0;

        internal ChatCommandHints(VisualElement panel, TextField input,
            Func<string, IEnumerable<(int Id, string Name)>> locationChoices = null)
        {
            this.panel = panel;
            this.input = input;
            this.locationChoices = locationChoices;
            title = FFView.RequireClass<Label>(panel, "ff-chat-hints-title");
            description = FFView.RequireClass<Label>(panel, "ff-chat-description");
            example = FFView.RequireClass<Label>(panel, "ff-chat-example");
            keys = FFView.RequireClass<Label>(panel, "ff-chat-hints-keys");
            count = FFView.RequireClass<Label>(panel, "ff-chat-hints-count");
            rows = panel.Query<Button>(className: "ff-chat-choice").ToList();
            for (int i = 0; i < rows.Count; i++)
            {
                int row = i;
                rows[i].clicked += () => Complete(first + row);
                rows[i].RegisterCallback<PointerEnterEvent>(_ => Select(first + row));
            }
            panel.RegisterCallback<WheelEvent>(evt =>
            {
                if (!Visible || evt.delta.y == 0) return;
                Select(Mathf.Clamp(selected + Math.Sign(evt.delta.y), 0, matches.Count - 1));
                evt.StopPropagation();
            });
        }

        internal void Hide()
        {
            matches.Clear();
            panel.parent.RemoveFromClassList("ff-chat-flow--suggesting");
            panel.RemoveFromClassList("ff-chat-hints--open");
        }

        internal void Refresh(string language, int userLevel)
        {
            Hide();
            string draft = input.value.TrimStart();
            if (draft.Length == 0 || draft[0] is not ('/' or '!')) return;
            prefix = draft[0];
            russian = language == "ru";
            title.text = LocalizationCatalog.Lookup("ui.chat_command_hints.commands", russian ? "ru" : "en");
            first = selected = 0;
            nextArgument = null;
            int end = 1;
            while (end < draft.Length && !char.IsWhiteSpace(draft[end])) end++;
            string name = draft.Substring(1, end - 1);
            foreach (var entry in ChatCommandCatalog.For(language))
            {
                var command = ChatCommandCatalog.HintFor(entry, language, userLevel);
                if (!command.Available(prefix, userLevel) || !command.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (end == draft.Length)
                {
                    string completion = prefix + command.Name + (command.Arguments.Length > 0 ? " " : "");
                    matches.Add((command, command.Usage(prefix), completion));
                }
                else if (command.Name.Length == name.Length)
                {
                    MatchArguments(command, draft, language, userLevel);
                    break;
                }
            }
            if (!Visible) return;
            panel.parent.AddToClassList("ff-chat-flow--suggesting");
            panel.AddToClassList("ff-chat-hints--open");
            Paint();
        }

        void MatchArguments(ChatCommand command, string draft, string language, int userLevel)
        {
            string[] words = draft.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            bool newWord = char.IsWhiteSpace(draft[draft.Length - 1]);
            int index = words.Length - (newWord ? 1 : 2);
            string partial = newWord ? "" : words[words.Length - 1];
            string start = draft.Substring(0, draft.Length - partial.Length);
            void Offer(string value, string label = null)
            {
                if (!value.StartsWith(partial, StringComparison.OrdinalIgnoreCase) &&
                    (label == null || !label.StartsWith(partial, StringComparison.OrdinalIgnoreCase))) return;
                string completed = start + value;
                if (completed.Length <= ProtocolChat.MaximumTextUnits)
                    matches.Add((command, label == null ? completed : label.WithPrefix(completed + " — "), completed));
            }

            void Formats()
            {
                Offer("server", LocalizationCatalog.Lookup("ui.chat_command_hints.centimetres_z_up", russian ? "ru" : "en"));
                Offer("unity", LocalizationCatalog.Lookup("ui.chat_command_hints.metres_y_up", russian ? "ru" : "en"));
                Offer("tile", LocalizationCatalog.Lookup("ui.chat_command_hints.tile_for_warp", russian ? "ru" : "en"));
            }

            switch (command.Name, index)
            {
                case ("viewloc" or "viweloc", 0):
                    Offer("npc", LocalizationCatalog.Lookup("ui.chat_command_hints.friendly_npcs", russian ? "ru" : "en"));
                    Offer("mob", LocalizationCatalog.Lookup("ui.chat_command_hints.mobs", russian ? "ru" : "en"));
                    Offer("player", LocalizationCatalog.Lookup("ui.chat_command_hints.all_players", russian ? "ru" : "en"));
                    Offer("all", LocalizationCatalog.Lookup("ui.chat_command_hints.all_groups", russian ? "ru" : "en"));
                    Offer("self", LocalizationCatalog.Lookup("ui.chat_command_hints.my_character", russian ? "ru" : "en"));
                    Offer("pc", LocalizationCatalog.Lookup("ui.chat_command_hints.other_players", russian ? "ru" : "en"));
                    Offer("target", LocalizationCatalog.Lookup("ui.chat_command_hints.current_target", russian ? "ru" : "en"));
                    Offer("camera", LocalizationCatalog.Lookup("ui.chat_command_hints.camera", russian ? "ru" : "en"));
                    Offer("nano", LocalizationCatalog.Lookup("ui.chat_command_hints.my_nano", russian ? "ru" : "en"));
                    Offer("shiny", LocalizationCatalog.Lookup("ui.chat_command_hints.world_pickups", russian ? "ru" : "en"));
                    Offer("transport", LocalizationCatalog.Lookup("ui.chat_command_hints.transport", russian ? "ru" : "en"));
                    Offer("on", LocalizationCatalog.Lookup("ui.chat_command_hints.show_all", russian ? "ru" : "en"));
                    Offer("off", LocalizationCatalog.Lookup("ui.chat_command_hints.hide_all", russian ? "ru" : "en"));
                    Formats();
                    break;
                case ("viewloc" or "viweloc", 1 or 2 or 3):
                    string subject = ChatLocation.Normalize(words[1]);
                    if (!ChatLocation.AcceptsId(subject) && subject is not ("all" or "self" or "camera" or "nano" or "target" or "on")) break;
                    if (index == 1 && subject != "on")
                    {
                        Offer("on", LocalizationCatalog.Lookup("ui.chat_command_hints.show", russian ? "ru" : "en"));
                        Offer("off", LocalizationCatalog.Lookup("ui.chat_command_hints.hide", russian ? "ru" : "en"));
                    }
                    int idIndex = index > 1 && words[2].Equals("on", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                    bool acceptsId = ChatLocation.AcceptsId(subject);
                    if (index == idIndex || acceptsId && index == idIndex + 1 &&
                        int.TryParse(words[idIndex + 1], out int id) && id > 0)
                    {
                        Formats();
                        if (index == idIndex && acceptsId && locationChoices != null)
                            foreach (var choice in locationChoices(subject))
                                Offer(choice.Id.ToString(), choice.Name);
                        nextArgument = index == 1 && subject != "on" ? (LocalizationCatalog.Lookup("ui.chat_command_hints.mode", russian ? "ru" : "en"))
                            : index == idIndex && acceptsId ? (LocalizationCatalog.Lookup("ui.chat_command_hints.id_or_format", russian ? "ru" : "en"))
                            : (LocalizationCatalog.Lookup("ui.chat_command_hints.format", russian ? "ru" : "en"));
                    }
                    break;
                case ("rule", 0):
                    Offer("1", LocalizationCatalog.Lookup("ui.chat_command_hints.vehicles", russian ? "ru" : "en"));
                    Offer("2", LocalizationCatalog.Lookup("ui.chat_command_hints.combining_items", russian ? "ru" : "en"));
                    break;
                case ("viewnetinfo", 0): Offer("history"); break;
                case ("announce" or "bcast", 0):
                    Offer("0", LocalizationCatalog.Lookup("ui.chat_command_hints.area", russian ? "ru" : "en")); Offer("1", LocalizationCatalog.Lookup("ui.chat_command_hints.channel", russian ? "ru" : "en"));
                    Offer("2", LocalizationCatalog.Lookup("ui.chat_command_hints.shard", russian ? "ru" : "en")); Offer("3", LocalizationCatalog.Lookup("ui.chat_command_hints.everyone", russian ? "ru" : "en"));
                    break;
                case ("fly", 0):
                case ("user", 0): Offer("on"); Offer("off"); break;
                case ("perms", 0): Offer(".", LocalizationCatalog.Lookup("ui.chat_command_hints.my_permissions", russian ? "ru" : "en")); break;
                case ("perms", 2) when userLevel < 99: Offer("save"); break;
                case ("changeai", 0): Offer("none"); break;
                case ("changeai", 1): Offer("when_loaded"); Offer("always"); break;
                case ("nano_active" or "nano_unequip", 0):
                case ("nano_equip", 1):
                    if (command.Name == "nano_active") Offer("-1", LocalizationCatalog.Lookup("ui.chat_command_hints.dismiss", russian ? "ru" : "en"));
                    Offer("0"); Offer("1"); Offer("2"); break;
                case ("nanoskill", 1) when int.TryParse(words[1], out int nanoId):
                    foreach (var tune in GameplayUiCatalog.Load().Tunes(nanoId))
                        Offer(tune.Skill.ToString(), GameplayUiCatalog.Load().SkillName(tune.Skill, language));
                    break;
                case ("nano" or "nano_equip" or "nanoskill", 0):
                    foreach (var nano in GameplayUiCatalog.Load().Nanos(language))
                        Offer(nano.ItemId.ToString(), nano.Name);
                    break;
            }
            if (matches.Count == 0)
                matches.Add((command, command.Usage(prefix), null));

            // Keep multi-word placeholders such as <mission ID> together.
            if (command.Kind == ChatCommandKind.Location && index > 0) return;
            string remaining = command.Arguments;
            for (int i = 0; i <= index && remaining.Length > 0; i++)
            {
                int end = remaining.IndexOf(remaining[0] == '[' ? ']' : '>');
                if (end < 0) break;
                if (i == index) nextArgument ??= remaining.Substring(0, end + 1);
                remaining = remaining.Substring(end + 1).TrimStart();
            }
        }

        internal bool HandleKey(KeyCode key)
        {
            if (!Visible) return false;
            switch (key)
            {
                case KeyCode.UpArrow: Select((selected + matches.Count - 1) % matches.Count); break;
                case KeyCode.DownArrow: Select((selected + 1) % matches.Count); break;
                case KeyCode.Tab: Complete(selected); break;
                default: return false;
            }
            return true;
        }

        void Complete(int index)
        {
            if (index < 0 || index >= matches.Count) return;
            string value = matches[index].Completion;
            input.Focus();
            if (value == null) return;
            input.value = value;
            input.SelectRange(value.Length, value.Length);
        }

        void Select(int index)
        {
            if (index == selected || index < 0 || index >= matches.Count) return;
            selected = index;
            first = Mathf.Clamp(first, selected - rows.Count + 1, selected);
            Paint();
        }

        void Paint()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                int index = first + i;
                rows[i].EnableInClassList("ff-chat-choice--visible", index < matches.Count);
                rows[i].EnableInClassList("ff-chat-choice--selected", index == selected);
                rows[i].SetCopy(index < matches.Count ? matches[index].Caption : "");
            }
            var choice = matches[selected];
            description.SetCopy(choice.Command.Description);
            string Text(string id) => LocalizationCatalog.Lookup("ui.chat_command_hints." + id, russian ? "ru" : "en");
            example.SetCopy(Text("example").WithSuffix(prefix + choice.Command.Example));
            count.text = matches.Count > 1 ? $"{selected + 1} / {matches.Count}" : "";
            bool canComplete = choice.Completion != null && choice.Completion != input.value;
            string hint = nextArgument != null ? Text("argument").WithSuffix(nextArgument)
                : matches.Count > 1 ? Text("up_down_select")
                : canComplete ? "" : Text("enter_send");
            if (canComplete) hint = hint.Length == 0 ? Text("tab_complete") : hint.WithSuffix("    •    " + Text("tab_complete"));
            keys.SetCopy(hint);
        }
    }
}
