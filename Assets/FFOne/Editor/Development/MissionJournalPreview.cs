using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.UI;
using FFOne.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Editor.Integration
{
    public sealed class MissionJournalPreview : EditorWindow
    {
        const string Layout = "Assets/FFOne/Editor/Development/MissionJournalPreview.uxml";
        enum Mode { Offer, Active, TurnIn, Archive }

        static readonly string[] Modes = { "Предложение", "Текущие задания", "Сдача задания", "Архив" };
        static readonly (int type, string role, int capacity)[] Categories = { (2, "nano", 1), (1, "guide", 1), (3, "world", 4) };

        [SerializeField] Mode mode;
        [SerializeField] string language = "ru";
        [SerializeField] bool initialized;
        [SerializeField] int shownTask;
        [SerializeField] int trackedTask;
        [SerializeField] List<int> activeTasks = new();
        [SerializeField] List<int> archivedTasks = new();

        readonly List<int> filtered = new();
        readonly Dictionary<int, string> titles = new();
        Dictionary<int, WorldMissionDefinition> rules;
        GameplayUiCatalog catalog;
        Dictionary<int, CharacterLocations.Location> contactDistricts;
        ListView picker;
        TextField search;
        Label selection;
        Button add, remove, deselect;
        VisualElement canvas;
        DropdownField modeField;
        bool Archive => mode == Mode.Archive;
        bool Offer => mode == Mode.Offer;
        List<int> Tasks => Archive ? archivedTasks : activeTasks;

        [MenuItem("FFOne/Development/Mission Journal Preview", false, 5)]
        public static void Open() => GetWindow<MissionJournalPreview>("Журнал заданий");

        void CreateGUI()
        {
            minSize = new Vector2(850, 580);
            rootVisualElement.Clear();
            var layout = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Layout);
            if (layout == null)
            {
                rootVisualElement.Add(new Label("Не удалось загрузить шаблон предпросмотра журнала."));
                return;
            }
            layout.CloneTree(rootVisualElement);
            rules = WorldMissionCatalog.Load().Tasks.ToDictionary(rule => rule.TaskId);
            catalog = GameplayUiCatalog.Load();
            if (!initialized)
            {
                shownTask = rules.ContainsKey(36) ? 36 : rules.Keys.OrderBy(id => id).FirstOrDefault();
                if (rules.ContainsKey(2249))
                {
                    activeTasks.Add(2249);
                    trackedTask = 2249;
                }
                initialized = true;
            }
            activeTasks.RemoveAll(id => !rules.ContainsKey(id));
            archivedTasks.RemoveAll(id => !rules.ContainsKey(id));
            if (!rules.ContainsKey(shownTask)) shownTask = 0;
            if (!activeTasks.Contains(trackedTask)) trackedTask = 0;

            canvas = Control<VisualElement>("canvas");
            search = Control<TextField>("search");
            search.label = "Поиск";
            search.tooltip = "Название или ID этапа. Точный поиск по связям — mission 533, npc 967, task 657";
            picker = Control<ListView>("catalog");
            selection = Control<Label>("selection");
            add = Control<Button>("add");
            remove = Control<Button>("remove");
            deselect = Control<Button>("deselect");
            picker.itemsSource = filtered;
            picker.makeItem = () =>
            {
                var row = new Label();
                row.AddToClassList("mission-preview-catalog-label");
                return row;
            };
            picker.bindItem = (element, index) =>
            {
                var row = (Label)element;
                row.text = Caption(filtered[index]);
                row.tooltip = DescribeTask(filtered[index]);
            };
            picker.selectionChanged += items =>
            {
                if (items.FirstOrDefault() is int task) SelectTask(task);
            };
            search.RegisterValueChangedCallback(_ => Refilter());
            modeField = Control<DropdownField>("mode");
            modeField.choices = Modes.ToList();
            modeField.SetValueWithoutNotify(Modes[(int)mode]);
            modeField.RegisterValueChangedCallback(evt => ChangeMode((Mode)Array.IndexOf(Modes, evt.newValue)));
            var languageField = Control<DropdownField>("language");
            languageField.choices = new List<string> { "RU", "EN" };
            languageField.SetValueWithoutNotify(language.ToUpperInvariant());
            languageField.RegisterValueChangedCallback(evt =>
            {
                language = evt.newValue.ToLowerInvariant();
                LoadTitles();
                Refilter();
                Render();
            });
            add.clicked += () => { AddTask(shownTask, Tasks); Render(true); };
            remove.clicked += () => { RemoveTask(shownTask); Render(true); };
            deselect.clicked += () => SelectTask(0);
            Control<Button>("empty").clicked += ClearList;
            Control<Button>("full").clicked += FillList;
            LoadTitles();
            Refilter();
            Render();
        }

        void OnDisable() => canvas?.Clear();

        T Control<T>(string role) where T : VisualElement =>
            FFView.RequireClass<T>(rootVisualElement, "mission-preview-" + role);

        void LoadTitles()
        {
            titles.Clear();
            foreach (int id in rules.Keys)
                titles[id] = catalog.Mission(id, language)?.Title ?? "";
        }

        string Caption(int id) => string.IsNullOrWhiteSpace(titles[id]) ? id.ToString() : $"{id}  {titles[id]}";

        string DescribeTask(int id)
        {
            var rule = rules[id];
            string contact = rule.GiverNpc > 0 ? $"Выдаёт NPC {rule.GiverNpc}" : "Без NPC выдачи";
            string target = rule.EndNpc > 0 ? $"Сдать NPC {rule.EndNpc}" : "Без NPC сдачи";
            string reward = rule.RewardId > 0 ? $"Награда {rule.RewardId}" : "Без награды за этап";
            string next = rule.NextTask > 0 ? $"Следующий этап {rule.NextTask}" : "Конец цепочки";
            if (rule.FailureTask > 0) next += $"\nПри провале — этап {rule.FailureTask}";
            return $"{Caption(id)}\nМиссия {rule.MissionId}\n{contact}\n{target}\n{reward}\n{next}";
        }

        internal static bool MatchesTask(WorldMissionDefinition rule, string caption, string query)
        {
            int space = query.IndexOf(' ');
            if (space > 0 && int.TryParse(query.Substring(space + 1), out int id))
            {
                switch (query.Substring(0, space).ToLowerInvariant())
                {
                    case "task": case "этап": return rule.TaskId == id;
                    case "mission": case "миссия": return rule.MissionId == id;
                    case "npc": case "нпс": return id > 0 && (rule.GiverNpc == id || rule.EndNpc == id);
                }
            }
            return caption.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void Refilter()
        {
            string query = search.value?.Trim() ?? "";
            filtered.Clear();
            foreach (int id in rules.Keys.OrderBy(id => id))
                if (MatchesTask(rules[id], Caption(id), query))
                    filtered.Add(id);
            picker.RefreshItems();
            SyncPicker();
        }

        void SyncPicker()
        {
            int index = filtered.IndexOf(shownTask);
            picker.SetSelectionWithoutNotify(index < 0 ? Array.Empty<int>() : new[] { index });
        }

        void SelectTask(int task)
        {
            shownTask = task;
            SyncPicker();
            Render(true);
        }

        void ChangeMode(Mode value)
        {
            mode = value;
            modeField.SetValueWithoutNotify(Modes[(int)mode]);
            Render();
        }

        static int Category(WorldMissionDefinition rule) => rule.MissionType is 1 or 2 ? rule.MissionType : 3;
        static int MissionKey(WorldMissionDefinition rule) => rule.MissionId > 0 ? rule.MissionId : -rule.TaskId;

        bool CanAdd(int task, List<int> list)
        {
            if (!rules.TryGetValue(task, out var rule)) return false;
            if (list == archivedTasks) return true;
            int category = Category(rule);
            int mission = MissionKey(rule);
            return list.Count(id => Category(rules[id]) == category && MissionKey(rules[id]) != mission)
                < Categories.First(group => group.type == category).capacity;
        }

        void AddTask(int task, List<int> list)
        {
            if (!CanAdd(task, list)) return;
            int key = MissionKey(rules[task]);
            int index = list.FindIndex(id => MissionKey(rules[id]) == key);
            if (index < 0) list.Add(task);
            else
            {
                if (list == activeTasks && trackedTask == list[index]) trackedTask = task;
                list[index] = task;
            }
        }

        void RemoveTask(int task)
        {
            Tasks.Remove(task);
            if (!Archive && task == trackedTask) trackedTask = 0;
        }

        void ClearList()
        {
            Tasks.Clear();
            if (!Archive) trackedTask = 0;
            if (mode is Mode.Active or Mode.Archive) SelectTask(0);
            else Render();
        }

        void FillList()
        {
            var list = Tasks;
            list.Clear();
            if (!Archive) trackedTask = 0;
            if (!Offer && shownTask > 0) AddTask(shownTask, list);
            foreach (var group in Categories)
            {
                foreach (var rule in rules.Values.Where(rule => Category(rule) == group.type)
                    .OrderByDescending(rule => !string.IsNullOrWhiteSpace(titles[rule.TaskId]))
                    .ThenByDescending(rule => Archive ? rule.IsFinal : rule.IsFirst).ThenBy(rule => rule.TaskId))
                {
                    if (list.Count(id => Category(rules[id]) == group.type) >= group.capacity) break;
                    if (Offer && rules.TryGetValue(shownTask, out var offer) && MissionKey(offer) == MissionKey(rule)) continue;
                    if (list.Any(id => MissionKey(rules[id]) == MissionKey(rule))) continue;
                    list.Add(rule.TaskId);
                }
            }
            if (!Archive) trackedTask = list.Contains(shownTask) ? shownTask : list.LastOrDefault();
            if (shownTask == 0) shownTask = list.FirstOrDefault();
            SyncPicker();
            Render();
        }

        void Render(bool retainScroll = false)
        {
            Vector2 scroll = retainScroll && canvas.Q<ScrollView>(className: "ff-journal-list") is { } prior
                ? prior.scrollOffset : Vector2.zero;
            canvas.Clear();
            var view = FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "ff-journal-root");
            view.AddToClassList("ff-journal-root--tutorial");
            GameplayJournalView.Localize(view, language);
            GameplayJournalView.SetArchive(view, Archive);
            FFView.RequireClass<Button>(view, "ff-journal-action-close").clicked += Close;
            FFView.RequireClass<Button>(view, "ff-journal-action-help").SetEnabled(false);
            FFView.RequireClass<Button>(view, "ff-tab-active").clicked += () => ChangeMode(Mode.Active);
            FFView.RequireClass<Button>(view, "ff-tab-completed").clicked += () => ChangeMode(Mode.Archive);
            BindRows(view);
            if (rules.TryGetValue(shownTask, out var rule)) BindDetails(view, rule);
            canvas.Add(view);
            if (scroll != Vector2.zero)
            {
                var list = FFView.RequireClass<ScrollView>(view, "ff-journal-list");
                list.schedule.Execute(() => list.scrollOffset = scroll);
            }

            bool listed = Tasks.Contains(shownTask);
            selection.text = shownTask > 0 ? Caption(shownTask) : "Задание не выбрано";
            selection.tooltip = shownTask > 0 ? DescribeTask(shownTask) : selection.text;
            add.SetEnabled(!listed && CanAdd(shownTask, Tasks));
            remove.SetEnabled(listed);
            deselect.SetEnabled(shownTask > 0);
        }

        void BindRows(VisualElement view)
        {
            foreach (var (type, role, capacity) in Categories)
            {
                var group = FFView.RequireClass<VisualElement>(view, "ff-tutorial-mission-category--" + role);
                var rows = FFView.RequireClass<VisualElement>(group, "ff-tutorial-mission-category-rows");
                var tasks = Tasks.Where(id => Category(rules[id]) == type).ToArray();
                FFView.RequireClass<Label>(group, "ff-tutorial-mission-category-title").text =
                    LocalizationCatalog.Lookup("ui.mission.journal.category." + role, language);
                FFView.RequireClass<Label>(group, "ff-tutorial-mission-category-count").text =
                    Archive ? tasks.Length.ToString() : $"{tasks.Length}/{capacity}";
                foreach (int id in tasks)
                {
                    var content = catalog.Mission(id, language);
                    Action select = Offer ? null : () => SelectTask(id);
                    Action track = Archive ? null : () =>
                    {
                        trackedTask = trackedTask == id ? 0 : id;
                        Render(true);
                    };
                    var row = GameplayJournalView.AddRow(view, Title(id), Archive ? content?.CompletedSummary ?? "" : content?.Objective ?? "",
                        select, track, !Archive && trackedTask == id, rules[id], rows, language);
                    if (!Offer && id == shownTask) GameplayJournalView.SelectRow(view, row);
                }
                if (Archive) continue;
                for (int i = tasks.Length; i < capacity; i++)
                {
                    var slot = new VisualElement { pickingMode = PickingMode.Ignore };
                    slot.AddToClassList("ff-tutorial-mission-slot");
                    rows.Add(slot);
                }
            }
        }

        string Title(int id) => string.IsNullOrWhiteSpace(titles[id]) ? id.ToString() : titles[id];

        string ContactDistrict(int npc)
        {
            if (npc <= 0) return "";
            if (contactDistricts == null)
            {
                contactDistricts = new Dictionary<int, CharacterLocations.Location>();
                foreach (var row in NativeData.Object("data/missions/client-npc-waypoints")["rows"])
                {
                    int type = (int)row["npcType"];
                    if (contactDistricts.ContainsKey(type)) continue;
                    var position = row["clientPosition"];
                    var place = CharacterLocations.ResolveWorld(new Vector3((float)position[0], (float)position[1], (float)position[2]));
                    if (place != null) contactDistricts.Add(type, place);
                }
            }
            return contactDistricts.TryGetValue(npc, out var district) ? CharacterLocations.District(district, language) : "";
        }

        void BindDetails(VisualElement view, WorldMissionDefinition rule)
        {
            var content = catalog.Mission(rule.TaskId, language);
            bool turnIn = mode == Mode.TurnIn;
            string copy = mode switch
            {
                Mode.Offer => content?.OfferDescription,
                Mode.TurnIn => content?.CompletionDescription,
                Mode.Archive => content?.CompletedSummary,
                _ => content?.ActiveDescription
            };
            string objective = content?.Objective ?? "";
            if (string.IsNullOrWhiteSpace(copy)) copy = objective;
            else if (mode == Mode.Active && objective.Length > 0 && objective != copy) copy = objective + "\n\n" + copy;
            GameplayJournalView.ShowDetails(view, rule, Title(rule.TaskId), copy, language, Offer, turnIn || Archive,
                content?.Rewards, Archive);
            GameplayJournalView.BindContact(view, rule.JournalNpc, ContactDistrict(rule.JournalNpc), language);

            bool ru = language == "ru";
            if (Offer)
            {
                var decline = FFView.RequireClass<Button>(view, "ff-tutorial-mission-decline");
                decline.text = ru ? "ОТКЛОНИТЬ" : "DECLINE";
                decline.clicked += () => { shownTask = activeTasks.FirstOrDefault(); SyncPicker(); ChangeMode(Mode.Active); };
                GameplayJournalView.PrimaryAction(view, ru ? "ПРИНЯТЬ ЗАДАНИЕ" : "ACCEPT MISSION", () =>
                {
                    AddTask(rule.TaskId, activeTasks);
                    trackedTask = rule.TaskId;
                    ChangeMode(Mode.Active);
                }).SetEnabled(CanAdd(rule.TaskId, activeTasks));
            }
            else if (turnIn)
            {
                GameplayJournalView.PrimaryAction(view, GameplayJournalView.CompletionCaption(language), () =>
                {
                    RemoveTask(activeTasks.Find(id => MissionKey(rules[id]) == MissionKey(rule)));
                    AddTask(rule.TaskId, archivedTasks);
                    ChangeMode(Mode.Archive);
                }, completion: true);
            }
            if (!Offer && !Archive && rule.MissionType != 2 && activeTasks.Contains(rule.TaskId))
            {
                var abandon = FFView.RequireClass<Button>(view, "ff-mission-abandon");
                abandon.text = LocalizationCatalog.Lookup("ui.mission.journal.delete", language);
                abandon.style.display = DisplayStyle.Flex;
                abandon.clicked += () =>
                {
                    if (!EditorUtility.DisplayDialog(ru ? "Удалить задание?" : "Delete mission?",
                        Title(rule.TaskId), ru ? "Удалить" : "Delete", ru ? "Отмена" : "Cancel")) return;
                    RemoveTask(rule.TaskId);
                    SelectTask(0);
                };
            }
        }
    }
}
