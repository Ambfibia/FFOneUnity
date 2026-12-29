using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.Editor.QuestData;

namespace FFOne.Editor
{
    internal sealed class QuestWindow : AuthoringWindow
    {
        static readonly Dictionary<int, string> TaskTypes = new()
        {
            [0] = "Особый", [1] = "Разговор", [2] = "Прибыть на место", [3] = "Использовать предмет",
            [4] = "Доставка", [5] = "Победить", [6] = "Сопровождение", [7] = "Автозавершение"
        };
        static readonly Dictionary<int, string> Guides = new()
        {
            [0] = "Любой", [1] = "Edd", [2] = "Dexter", [3] = "Mojo", [4] = "Ben", [5] = "Computress"
        };
        static readonly List<string> MissionTypes = new() { "Наставник", "Нано", "Мир", "Мировое событие", "Временная", "Секретная", "Техническая" };
        static readonly Dictionary<int, string> MessageTypes = new()
        {
            [0] = "Нет", [2] = "NanoCom", [4] = "Письмо", [6] = "NanoCom и письмо"
        };

        QuestData data;
        QuestLookups names;
        Dictionary<int, string> maps;

        [MenuItem("FFOne/Квесты", false, 6)]
        static void Open() => OpenEditor<QuestWindow>("Квесты");

        internal static void OpenTask(int taskId)
        {
            var window = OpenEditor<QuestWindow>("Квесты");
            window.rootVisualElement.schedule.Execute(() =>
            {
                if (window.data == null) return;
                if (taskId > 0 && window.data.ById.TryGetValue(taskId, out var task)) window.RefreshRows(task);
                else window.Status($"Этап {taskId} не найден.");
            });
        }

        internal static void CreateForNpc(int npcId, int mapId = 0)
        {
            var window = OpenEditor<QuestWindow>("Квесты");
            window.rootVisualElement.schedule.Execute(() =>
            {
                if (window.data == null) return;
                if (npcId <= 0 || !window.names.Npcs.ContainsKey(npcId) || !window.maps.ContainsKey(mapId))
                {
                    window.Status("Сначала сохраните NPC и перечитайте данные квестов.");
                    return;
                }
                if (!window.names.Speakers.Contains(npcId))
                {
                    window.Status("Для выдачи квеста выберите мирного NPC, доступного для разговора.");
                    return;
                }
                window.AddTask(null, npcId, mapId);
            });
        }

        protected override void LoadData()
        {
            var source = Store.Xdt(QuestLookups.Sections.Concat(new[] { "m_pMissionTable", "m_pInstanceTable" }).ToArray());
            names = new QuestLookups(source);
            data = new QuestData(source["m_pMissionTable"]);
            var instances = source["m_pInstanceTable"];
            var strings = (JArray)instances["m_pWarpNameData"];
            maps = new Dictionary<int, string> { [0] = "Без ограничения" };
            foreach (var row in instances["m_pInstanceData"].Skip(1))
            {
                int index = (int)row["m_iInstanceNameID"];
                maps.Add(index, index >= 0 && index < strings.Count ? (string)strings[index]["m_pstrNameString"] : "");
            }
        }

        protected override void ValidateData() => data.Validate(names);
        protected override void BuildToolbar(VisualElement toolbar)
        {
            toolbar.Add(ActionButton("+ Квест", () => AddTask(null)));
            var search = rootVisualElement.Q<TextField>(className: "author-search");
            search.textEdition.placeholder = "Название, этап или NPC";
            search.tooltip = "Например, «миссия 1», «этап 2248» или «нпс 2671».";
        }

        void AddTask(JObject previous, int npcId = 0, int mapId = 0)
        {
            var task = data.AppendTask(previous);
            if (npcId > 0)
            {
                task["m_iHNPCID"] = npcId;
                task["m_iHJournalNPCID"] = npcId;
                task["m_iHTerminatorNPCID"] = npcId;
                task["m_iRequireInstanceID"] = mapId;
            }
            Changed();
            RefreshRows(task);
        }

        string Title(JToken task) => data.Text((int)task["m_iHMissionName"]);
        string Objective(JToken task) => data.Text((int)task["m_iHCurrentObjective"]);
        string Contact(JToken task, string field) =>
            (int)task[field] > 0 && names.Npcs.TryGetValue((int)task[field], out var name) ? name : "";

        protected override IEnumerable<AuthoringRow> Rows()
        {
            foreach (JObject task in data.Tasks)
            {
                if (TaskId(task) == 0) continue;
                yield return new AuthoringRow($"{MissionId(task)} / {TaskId(task)}   {Title(task)}", task,
                    $"{Objective(task)} {Contact(task, "m_iHNPCID")} {Contact(task, "m_iHTerminatorNPCID")}");
            }
        }

        internal static bool MatchesTask(WorldMissionDefinition rule, string caption, string query) =>
            MatchIds(rule.TaskId, rule.MissionId, rule.GiverNpc, rule.EndNpc, query)
            ?? caption.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        protected override bool Matches(AuthoringRow row, string query)
        {
            var task = row.Value;
            return MatchIds(TaskId(task), MissionId(task), (int)task["m_iHNPCID"], (int)task["m_iHTerminatorNPCID"], query)
                ?? base.Matches(row, query);
        }

        static bool? MatchIds(int task, int mission, int giver, int end, string query)
        {
            int space = query.IndexOf(' ');
            if (space <= 0 || !int.TryParse(query.Substring(space + 1), out int id)) return null;
            switch (query.Substring(0, space).ToLowerInvariant())
            {
                case "task": case "этап": return task == id;
                case "mission": case "миссия": return mission == id;
                case "npc": case "нпс": return id > 0 && (giver == id || end == id);
                default: return null;
            }
        }

        protected override void DrawRow(VisualElement body, AuthoringRow row)
        {
            var task = (JObject)row.Value;
            AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/QuestCard.uxml").CloneTree(body);
            var chain = data.Tasks.Where(v => MissionId(v) == MissionId(task)).ToList();
            var stagePicker = new PopupField<JToken>("Этап", chain, task, Caption, Caption);
            string Caption(JToken v) => $"{TaskId(v)}   {TaskTypes[(int)v["m_iHTaskType"]]}   {Objective(v)}";
            stagePicker.RegisterValueChangedCallback(e => RefreshRows(e.newValue));
            body.Q(className: "quest-stage").Add(stagePicker);
            var actors = body.Q(className: "quest-actors");
            Choice(actors, "Тип этапа", task["m_iHTaskType"], TaskTypes);
            Npc(actors, task, "m_iHNPCID", "Выдаёт");
            Npc(actors, task, "m_iHTerminatorNPCID", "Завершает");
            var actions = body.Q(className: "quest-actions");
            if ((int)task["m_iSUOutgoingTask"] == 0)
            {
                var add = ActionButton("+ Этап", () => AddTask(task));
                add.tooltip = "Добавить следующий этап при успехе";
                actions.Add(add);
            }
            AddActorLink(actions, task);
            DrawJournal(body, actions, task);
            var transitions = body.Q<Foldout>(className: "quest-steps");
            var steps = new Dictionary<int, string> { [0] = "Конец" };
            foreach (var stage in chain) steps.Add(TaskId(stage), Objective(stage));
            Choice(transitions, "При успехе", task["m_iSUOutgoingTask"], steps);
            Choice(transitions, "При провале", task["m_iFOutgoingTask"], steps);
            DrawConditions(body.Q<Foldout>(className: "quest-start"), task, chain);
            DrawTargets(body.Q<Foldout>(className: "quest-targets"), task);
            Reward(body.Q<Foldout>(className: "quest-reward"), task);
            Fields(Group(body, "Прочие поля XDT"), task, DrawnFields);
        }

        void AddActorLink(VisualElement actions, JObject task)
        {
            int giver = (int)task["m_iHNPCID"], end = (int)task["m_iHTerminatorNPCID"];
            if (giver == 0 && end == 0) return;
            Button open = null;
            open = ActionButton("Открыть NPC", () =>
            {
                if (giver == 0 || end == 0 || giver == end)
                {
                    NpcWindow.OpenNpc(Math.Max(giver, end));
                    return;
                }
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent($"Выдаёт · {giver}  {names.Npcs[giver]}"), false, () => NpcWindow.OpenNpc(giver));
                menu.AddItem(new GUIContent($"Завершает · {end}  {names.Npcs[end]}"), false, () => NpcWindow.OpenNpc(end));
                menu.DropDown(open.worldBound);
            });
            actions.Add(open);
        }

        void DrawJournal(VisualElement body, VisualElement actions, JObject task)
        {
            var translations = new Dictionary<string, string>();
            var summary = body.Q(className: "quest-summary");
            JournalText(summary, task, "m_iHMissionName", "Название", "title");
            JournalText(summary, task, "m_iHCurrentObjective", "Цель", "objective");
            var details = body.Q<Foldout>(className: "quest-details");
            int index = (int)task["m_iSTJournalIDAdd"];
            if (index > 0 && index < data.Journal.Count)
            {
                var entry = data.Journal[index];
                JournalText(details, entry, "m_iDetaileMissionDesc", "Предложение", "offer_description");
                JournalText(details, entry, "m_iDetailedTaskDesc", "Задание", "task_description");
                JournalText(details, entry, "m_iDetaileMissionCompleteSummary", "Завершение", "completion_description");
                JournalText(details, entry, "m_iMissionCompleteSummary", "Итог", "mission_complete_summary");
            }
            else details.RemoveFromHierarchy();

            var lines = body.Q<Foldout>(className: "quest-lines");
            Dialogue("Получение", "m_iST", "m_iSTMessageTextID");
            Dialogue("Успех", "m_iSU", "m_iSUMessagetextID");
            Dialogue("Провал", "m_iF", "m_iFMessageTextID");
            Button translate = null;
            translate = ActionButton("Перевод EN / RU", () =>
            {
                var menu = new GenericMenu();
                foreach (var pair in translations)
                    menu.AddItem(new GUIContent(pair.Key), false, () => TextWindow.OpenKey(pair.Value));
                menu.DropDown(translate.worldBound);
            });
            actions.Add(translate);

            void JournalText(VisualElement parent, JToken entry, string key, string label, string field, string phase = null)
            {
                int id = (int)entry[key];
                if (id > 0 && id < data.Strings.Count) Field(parent, label + $" [{id}]", data.Strings[id]["m_pstrNameString"]);
                else parent.Add(ActionButton("+ " + label, () =>
                {
                    entry[key] = data.AddText("");
                    Changed();
                    Redraw();
                }));
                if (phase == null) translations[label] = $"content.mission.task.{TaskId(task)}.{field}";
                else if (id != 0) translations[$"{phase} · {label}"] = $"content.tabledata.mission.mission_string.{id}.str_name_string";
            }

            void Dialogue(string phase, string prefix, string message)
            {
                var section = Group(lines, phase);
                var type = task[prefix + "MessageType"];
                var options = new Dictionary<int, string>(MessageTypes);
                if (!options.ContainsKey((int)type)) options[(int)type] = "Специальное значение XDT";
                Choice(section, "Канал", type, options);
                Choice(section, "Отправитель", task[prefix + "MessageSendNPC"], names.Npcs);
                JournalText(section, task, message, "Сообщение", null, phase);
                Choice(section, "Говорит", task[prefix + "DialogBubbleNPCID"], names.Npcs);
                JournalText(section, task, prefix + "DialogBubble", "Реплика над NPC", null, phase);
            }
        }

        void DrawConditions(VisualElement start, JObject task, List<JToken> chain)
        {
            var type = new DropdownField("Тип квеста", MissionTypes, (int)task["m_iHMissionType"] - 1);
            type.RegisterValueChangedCallback(e =>
            {
                foreach (var stage in chain) stage["m_iHMissionType"] = MissionTypes.IndexOf(e.newValue) + 1;
                Changed();
            });
            start.Add(type);
            Choice(start, "Инстанс", task["m_iRequireInstanceID"], maps);
            Field(start, "Мин. уровень", task["m_iCTRReqLvMin"]);
            Field(start, "Макс. уровень", task["m_iCTRReqLvMax"]);
            Choice(start, "Наставник", task["m_iCSTReqGuide"], Guides);
            var required = data.Tasks.GroupBy(MissionId).Where(g => g.Key != MissionId(task))
                .ToDictionary(g => g.Key, g => g.Key == 0 ? "Нет" : Title(g.First()));
            var requirements = Group(start, "Пройденные квесты и нано");
            foreach (var token in task["m_iCSTReqMission"]) Choice(requirements, "Пройден квест", token, required);
            foreach (var token in task["m_iCSTRReqNano"]) Choice(requirements, "Нужен нано", token, names.Nanos);
            Field(start, "Время при выдаче, с", task["m_iSTGrantTimer"]);
            Field(start, "Лимит, с", task["m_iCSUCheckTimer"]);
        }

        void DrawTargets(Foldout targets, JObject task)
        {
            int type = (int)task["m_iHTaskType"];
            if (type == 5) targets.text = "Противники и предметы";
            if (type == 6) targets.text = "Сопровождение и маршрут";
            targets.SetValueWithoutNotify(type is 5 or 6);
            var route = Group(targets, "Маршрут и NPC", type == 6);
            Choice(route, "Сопровождение", task["m_iCSUDEFNPCID"], names.Npcs);
            Choice(route, "Точка маршрута", task["m_iSTGrantWayPoint"], names.Npcs);
            Choice(route, "В журнале", task["m_iHJournalNPCID"], names.Npcs);
            for (int i = 0; i < 3; ++i)
            {
                bool hasItems = (int)task["m_iCSUItemID"][i] > 0 || (int)task["m_iSTItemID"][i] > 0;
                var slot = Group(targets, $"Цель {i + 1}", (i == 0 && type != 6) || (int)task["m_iCSUEnemyID"][i] > 0 || hasItems);
                Choice(slot, "Противник", task["m_iCSUEnemyID"][i], names.Npcs);
                Field(slot, "Победить", task["m_iCSUNumToKill"][i]);
                var items = Group(slot, "Сбор и выдача предметов", hasItems || type is 3 or 4);
                Choice(items, "Собрать", task["m_iCSUItemID"][i], names.Items[8]);
                Field(items, "Количество", task["m_iCSUItemNumNeeded"][i]);
                Choice(items, "Выдать / выбить", task["m_iSTItemID"][i], names.Items[8]);
                Field(items, "Выдать при старте", task["m_iSTItemNumNeeded"][i]);
                Field(items, "Шанс выпадения, %", task["m_iSTItemDropRate"][i]);
            }
        }

        static readonly string[] DrawnFields =
        {
            "m_iHTaskID", "m_iHMissionID", "m_iHMissionType", "m_iHTaskType", "m_iHNPCID", "m_iHTerminatorNPCID",
            "m_iRequireInstanceID", "m_iSUOutgoingTask", "m_iFOutgoingTask", "m_iHMissionName", "m_iHCurrentObjective",
            "m_iCTRReqLvMin", "m_iCTRReqLvMax", "m_iCSTReqGuide", "m_iCSTReqMission", "m_iCSTRReqNano",
            "m_iSTGrantTimer", "m_iCSUCheckTimer", "m_iSTGrantWayPoint", "m_iHJournalNPCID", "m_iCSUDEFNPCID",
            "m_iCSUEnemyID", "m_iCSUNumToKill", "m_iCSUItemID", "m_iCSUItemNumNeeded", "m_iSTItemID",
            "m_iSTItemNumNeeded", "m_iSTItemDropRate", "m_iSUReward", "m_iSTNanoID",
            "m_iSTMessageType", "m_iSTMessageSendNPC", "m_iSTMessageTextID", "m_iSTDialogBubbleNPCID", "m_iSTDialogBubble",
            "m_iSUMessageType", "m_iSUMessageSendNPC", "m_iSUMessagetextID", "m_iSUDialogBubbleNPCID", "m_iSUDialogBubble",
            "m_iFMessageType", "m_iFMessageSendNPC", "m_iFMessageTextID", "m_iFDialogBubbleNPCID", "m_iFDialogBubble"
        };

        void Npc(VisualElement body, JObject task, string key, string label)
        {
            int id = (int)task[key];
            // Existing marker-based stages must retain their current binding.
            bool speaker = key == "m_iHNPCID" || (int)task["m_iHTaskType"] == 1;
            Choice(body, label, task[key], names.Npcs.Where(p => p.Key == 0 || p.Key == id ||
                (speaker ? names.Speakers.Contains(p.Key) : !names.Hostiles.Contains(p.Key))));
        }

        void Reward(VisualElement body, JObject task)
        {
            Choice(body, "Нано", task["m_iSTNanoID"], names.Nanos);
            Choice(body, "Награда", task["m_iSUReward"], data.RewardById.ToDictionary(p => p.Key, p => p.Key == 0
                ? "Нет" : $"{p.Value["m_iCash"]} тарос, {p.Value["m_iFusionMatter"]} FM"));
            int id = (int)task["m_iSUReward"];
            body.Add(ActionButton(id == 0 ? "+ Награда" : "Сделать отдельную копию", () =>
            {
                data.ForkReward(task);
                Changed();
                Redraw();
            }));
            if (id == 0) return;
            int count = data.Tasks.Count(v => (int)v["m_iSUReward"] == id);
            if (count > 1) body.Add(new HelpBox($"Общая награда для {count} этапов. Для отдельной правки создайте копию.", HelpBoxMessageType.Warning));
            var reward = data.RewardById[id];
            Field(body, "Тарос", reward["m_iCash"]);
            Field(body, "FM", reward["m_iFusionMatter"]);
            for (int i = 0; i < 4; ++i)
            {
                var type = reward["m_iMissionRewarItemType"][i];
                var item = reward["m_iMissionRewardItemID"][i];
                var slot = Group(body, $"Предмет {i + 1} · {names.ItemName((int)type, (int)item)}", (int)item > 0);
                Choice(slot, "Тип", type, QuestLookups.ItemTypes);
                Choice(slot, "Предмет", item, names.Items[(int)type]);
            }
        }
    }
}
