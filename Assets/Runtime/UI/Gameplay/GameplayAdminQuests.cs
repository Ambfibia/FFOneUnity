using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiCatalog
    {
        internal static (string field, int id) DialogueField(WorldMissionDefinition task, GameplayMissionEdge edge, bool bubble)
        {
            var line = GameplayMissionProgression.Dialogue(task, edge);
            string prefix = edge == GameplayMissionEdge.Start ? "start" :
                edge == GameplayMissionEdge.Failure ? "failure" : "success";
            return bubble ? (prefix + "_bubble", line?.BubbleString ?? 0) : (prefix + "_message", line?.MessageString ?? 0);
        }

        internal string DialogueLine(WorldMissionDefinition task, GameplayMissionEdge edge, bool bubble, string language)
        {
            var (field, id) = DialogueField(task, edge, bubble);
            return MissionEdits.TryGetValue((task.TaskId, field, language), out var edit) ? edit : MissionLine(id, language);
        }
    }

    public sealed partial class GameplayUiController
    {
        readonly Dictionary<int, int> originalAdminWaypoints = new();
        GameplayUiCatalog editedMissionCatalog;

        void ApplyAdminMissionEdit(byte[] payload)
        {
            var edit = JsonUtility.FromJson<AdminMissionEdit>(Encoding.UTF8.GetString(payload));
            var task = WorldMissionCatalog.Load().Find(edit.task);
            if (task == null) return;
            if (edit.field == "waypoint")
            {
                originalAdminWaypoints.TryAdd(task.TaskId, task.WaypointNpc);
                task.WaypointNpc = edit.waypoint;
            }
            else
            {
                editedMissionCatalog = GameplayUiCatalog.Load();
                // Titles belong to a mission even when separate XDT tasks have distinct title strings.
                int key = edit.field == "title" ? -task.MissionId : edit.task;
                editedMissionCatalog.MissionEdits[(key, edit.field, "en")] = edit.en;
                editedMissionCatalog.MissionEdits[(key, edit.field, "ru")] = edit.ru;
            }
            objectiveMissionId = -1;
            mapProjectionDirty = mapContentsDirty = true;
            if (Windows.Current == GameplayWindow.Journal) Windows.Refresh();
        }

        // Catalogs outlive a shard session. Do not leak another world's overrides on reconnect.
        void ClearAdminMissionEdits()
        {
            editedMissionCatalog?.MissionEdits.Clear();
            foreach (var original in originalAdminWaypoints)
            {
                var task = WorldMissionCatalog.Load().Find(original.Key);
                if (task != null) task.WaypointNpc = original.Value;
            }
            originalAdminWaypoints.Clear();
        }

        sealed class AdminQuest
        {
            public int Id;
            public string Name, Search;
            public WorldMissionDefinition[] Tasks;
        }

        Action BindAdminQuests(VisualElement panel, Func<Func<Task<string>>, Task> execute,
            Action<string, bool> status, Action<int> editWaypoint)
        {
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(panel, "ff-admin-" + role);
            const string prefs = "FFOne.Admin.Quest.";
            var list = Find<ListView>("records");
            var editor = Find<VisualElement>("quest-editor");
            var search = Find<TextField>("search");
            var scope = Find<Button>("scope");
            var step = Find<Label>("task");
            var field = Find<Button>("quest-field");
            var texts = Find<VisualElement>("texts");
            var english = Find<TextField>("edit-en");
            var russian = Find<TextField>("edit-ru");
            var goals = Find<VisualElement>("waypoints");
            var target = Find<TextField>("waypoint-id");
            var targetName = Find<Label>("waypoint-name");
            var useCurrent = Find<Button>("waypoint-current");
            var useEnd = Find<Button>("waypoint-end");
            var editPlacement = Find<Button>("waypoint-edit");
            var save = Find<Button>("save");
            var start = Find<Button>("start");
            var prev = Find<Button>("prev");
            var next = Find<Button>("next");
            var fields = new[]
            {
                new[] { "title" },
                new[] { "task_description", "mission_complete_summary" },
                new[] { "offer_description", "completion_description" },
                new[] { "objective" },
                new[] { "waypoint" }
            };
            var dialogueIds = new Dictionary<string, int>();
            var tabs = new[] { "title", "journal", "dialog", "objective", "target" }
                .Select(role => Find<Button>("quest-" + role)).ToArray();
            var labels = new[] { T("Title", "Название"), T("Journal", "Журнал"), T("Dialogue", "Диалог"),
                T("Tasks", "Задачи"), T("Targets", "Цели") };
            int tab = Mathf.Clamp(PlayerPrefs.GetInt(prefs + "Tab", 0), 0, tabs.Length - 1);
            int part = Mathf.Clamp(PlayerPrefs.GetInt(prefs + "Part", 0), 0, 7);
            bool current = PlayerPrefs.GetInt(prefs + "Current", 0) != 0;
            List<AdminQuest> all = null;
            AdminQuest selected = null;
            int stage = 0;
            string Field() => fields[tab][part];
            WorldMissionDefinition Stage() => selected.Tasks[stage];
            for (int i = 0; i < tabs.Length; ++i)
            {
                int index = i;
                tabs[i].text = labels[i];
                tabs[i].clicked += () =>
                {
                    if (index == tab) return;
                    tab = index;
                    part = 0;
                    Show();
                };
            }
            ConfigureEditorList<AdminQuest>(list, row => $"#{row.Id}   {row.Name}", Select);
            search.textEdition.placeholder = T("Name or ID", "Название или ID");
            search.SetValueWithoutNotify(PlayerPrefs.GetString(prefs + "Search", ""));
            search.RegisterValueChangedCallback(e =>
            {
                PlayerPrefs.SetString(prefs + "Search", e.newValue);
                Filter();
            });
            scope.clicked += () =>
            {
                current = !current;
                PlayerPrefs.SetInt(prefs + "Current", current ? 1 : 0);
                Filter();
            };
            prev.clicked += () => ChangeStage(-1);
            next.clicked += () => ChangeStage(1);
            field.clicked += () =>
            {
                part = (part + 1) % fields[tab].Length;
                Show();
            };
            Find<Label>("waypoint-label").text = T("Waypoint NPC type · 0 uses the hand-in NPC",
                "ID типа NPC цели · 0 для получателя задания");
            useCurrent.text = T("Current", "Текущая");
            useEnd.text = T("Hand-in NPC", "Получатель");
            useCurrent.clicked += () => target.value = Stage().WaypointNpc.ToString();
            useEnd.clicked += () => target.value = Stage().EndNpc.ToString();
            target.RegisterValueChangedCallback(_ => ShowTarget());
            editPlacement.text = T("Edit waypoint coordinates", "Изменить координаты цели");
            editPlacement.clicked += () =>
            {
                if (Target() > 0) editWaypoint(Target());
            };
            save.text = T("Save", "Сохранить");
            save.clicked += () => _ = execute(Save);
            start.text = T("Start quest", "Начать квест");
            start.clicked += () => _ = execute(async () =>
            {
                var reply = await EditWorld(new AdminRequest { action = "start", mission = selected.Id });
                if (reply.warped) return null;
                if (!disposed && panel.panel != null) Filter();
                return T("Quest active. No giver found in the overworld.", "Квест активен. В открытом мире нет квестодателя.");
            });

            return () =>
            {
                all ??= WorldMissionCatalog.Load().Tasks.Where(task => task.MissionId > 0)
                    .GroupBy(task => task.MissionId).Select(group =>
                    {
                        var quest = new AdminQuest { Id = group.Key, Tasks = group.OrderByDescending(t => t.IsFirst).ToArray() };
                        Rename(quest);
                        return quest;
                    }).ToList();
                Filter();
            };

            void Rename(AdminQuest quest)
            {
                int task = quest.Tasks[0].TaskId;
                string en = GameplayUiCatalog.Load().Mission(task, "en")?.Title;
                string ru = GameplayUiCatalog.Load().Mission(task, "ru")?.Title;
                quest.Name = language == "ru" ? ru : en;
                quest.Search = en + "\n" + ru;
            }

            void Filter()
            {
                if (all == null) return;
                scope.text = current ? T("Current", "Нынешние") : T("All", "Все");
                string query = search.value?.Trim().TrimStart('#') ?? "";
                var active = session.Snapshot.RunningQuests.Select(q => q.TaskId).ToHashSet();
                var rows = all.Where(q => (!current || q.Tasks.Any(t => active.Contains(t.TaskId))) &&
                        (q.Id.ToString() == query || q.Search.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                    .OrderBy(q => q.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(q => q.Id).ToList();
                int id = selected?.Id ?? PlayerPrefs.GetInt(prefs + "Mission", -1);
                ShowEditorRows(list, rows, rows.FindIndex(q => q.Id == id), Select);
            }

            void Select(AdminQuest quest)
            {
                selected = quest;
                editor.EnableInClassList("ff-admin-hidden", quest == null);
                if (quest == null)
                {
                    status(T("No results", "Ничего не найдено"), false);
                    return;
                }
                PlayerPrefs.SetInt(prefs + "Mission", quest.Id);
                int lastTask = PlayerPrefs.GetInt(prefs + "Task", -1);
                int saved = Array.FindIndex(quest.Tasks, t => t.TaskId == lastTask);
                int active = Array.FindIndex(quest.Tasks, t => session.Snapshot.RunningQuests.Any(q => q.TaskId == t.TaskId));
                stage = current && active >= 0 ? active : saved >= 0 ? saved : Mathf.Max(0, active);
                Show();
            }

            void ChangeStage(int delta)
            {
                stage = (stage + delta + selected.Tasks.Length) % selected.Tasks.Length;
                Show();
            }

            void Show()
            {
                if (selected == null) return;
                var task = Stage();
                dialogueIds.Clear();
                foreach (var edge in new[] { GameplayMissionEdge.Start, GameplayMissionEdge.Success, GameplayMissionEdge.Failure })
                    foreach (bool bubble in new[] { false, true })
                    {
                        var (name, id) = GameplayUiCatalog.DialogueField(task, edge, bubble);
                        if (id > 0) dialogueIds.Add(name, id);
                    }
                fields[2] = new[] { "offer_description", "completion_description" }.Concat(dialogueIds.Keys).ToArray();
                part = Mathf.Clamp(part, 0, fields[tab].Length - 1);
                PlayerPrefs.SetInt(prefs + "Task", task.TaskId);
                PlayerPrefs.SetInt(prefs + "Tab", tab);
                PlayerPrefs.SetInt(prefs + "Part", part);
                step.text = $"{T("Stage", "Этап")} {stage + 1}/{selected.Tasks.Length}   ·   #{task.TaskId}";
                prev.SetEnabled(selected.Tasks.Length > 1);
                next.SetEnabled(selected.Tasks.Length > 1);
                for (int i = 0; i < tabs.Length; ++i)
                    tabs[i].EnableInClassList("ff-admin-current", i == tab);
                field.text = Field() switch
                {
                    "start_bubble" => T("Start · Speech   ›", "Начало · Реплика   ›"),
                    "success_bubble" => T("Success · Speech   ›", "Успех · Реплика   ›"),
                    "failure_bubble" => T("Failure · Speech   ›", "Провал · Реплика   ›"),
                    "start_message" => T("Start · Message   ›", "Начало · Сообщение   ›"),
                    "success_message" => T("Success · Message   ›", "Успех · Сообщение   ›"),
                    "failure_message" => T("Failure · Message   ›", "Провал · Сообщение   ›"),
                    "offer_description" => T("Offer   ›", "Предложение   ›"),
                    "completion_description" => T("Completion   ›", "Завершение   ›"),
                    "task_description" => T("Active stage   ›", "Текущий этап   ›"),
                    "mission_complete_summary" => T("Summary   ›", "Итоги   ›"),
                    _ => labels[tab]
                };
                field.SetEnabled(fields[tab].Length > 1);
                bool waypoint = Field() == "waypoint";
                texts.EnableInClassList("ff-admin-hidden", waypoint);
                goals.EnableInClassList("ff-admin-hidden", !waypoint);
                if (waypoint)
                {
                    target.SetValueWithoutNotify(task.WaypointNpc.ToString());
                    ShowTarget();
                }
                else
                {
                    english.SetValueWithoutNotify(Copy("en"));
                    russian.SetValueWithoutNotify(Copy("ru"));
                }
                status(T("Save updates this stage for all players. Start also takes you to the giver.",
                    "Изменения этапа видны всем игрокам. «Начать квест» переносит к квестодателю."), false);
            }

            string Copy(string locale)
            {
                var catalog = GameplayUiCatalog.Load();
                if (dialogueIds.TryGetValue(Field(), out int line))
                    return catalog.MissionEdits.TryGetValue((Stage().TaskId, Field(), locale), out var edit)
                        ? edit : catalog.MissionLine(line, locale);
                var mission = catalog.Mission(Stage().TaskId, locale);
                return Field() switch
                {
                    "title" => mission?.Title,
                    "objective" => mission?.Objective,
                    "offer_description" => mission?.OfferDescription,
                    "completion_description" => mission?.CompletionDescription,
                    "task_description" => mission?.ActiveDescription,
                    _ => mission?.CompletedSummary
                } ?? "";
            }

            int Target() => int.TryParse(target.value, out int type) ? type == 0 ? Stage().EndNpc : type : -1;
            void ShowTarget()
            {
                int type = Target();
                var npc = WorldNpcCatalog.Load().Find(type);
                editPlacement.SetEnabled(CanSummonNpc && type > 0);
                targetName.text = npc == null ? "—" : $"#{type}  {GameplayWorldAnnotations.NpcName(type, language, npc)}";
            }

            async Task<string> Save()
            {
                var edit = new AdminMissionEdit { task = Stage().TaskId, field = Field() };
                if (edit.field == "waypoint")
                {
                    if (!int.TryParse(target.value, out edit.waypoint) || edit.waypoint < 0)
                        throw new ArgumentException(T("Invalid NPC type.", "Неверный тип NPC."));
                }
                else
                {
                    edit.en = english.value;
                    edit.ru = russian.value;
                }
                await EditWorld(new AdminRequest { action = "mission", edit = edit });
                if (!disposed && panel.panel != null)
                {
                    Rename(selected);
                    list.RefreshItems();
                }
                return T("Quest updated.", "Изменения квеста сохранены.");
            }
        }
    }
}
