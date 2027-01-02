using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.UI;
using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Reader = FFOne.Content.NativeDataDocument.RowReader;

namespace FFOne.Editor
{
    // Keep keys, not snapshots of translated names. A draft rename immediately affects searches.
    internal sealed class TextContext
    {
        sealed class Group
        {
            public readonly HashSet<string> Names = new(), Keys = new();
            public string Portrait;
            public int BarkerType;
        }

        readonly JObject english, russian;
        readonly Dictionary<int, Group> npcs = new(), missions = new();
        readonly Dictionary<string, (string address, string label, string tooltip)> icons = new();
        readonly Dictionary<string, Texture> textures = new();
        int matchedNpc;

        internal TextContext(JObject english, JObject russian)
        {
            this.english = english;
            this.russian = russian;
            var document = AssetDatabase.LoadAssetAtPath<NativeDataDocument>(AuthoringStore.XdtAsset);
            if (!document || document.Nodes.Length == 0) return;
            var data = new Reader(document);
            ReadNpcs(data);
            ReadMissions(data, WorldMissionCatalog.Read(document), ReadItems(data));
        }

        internal HashSet<string> Search(bool quests, string query, Func<string, bool> matches)
        {
            var groups = quests ? missions : npcs;
            var result = new HashSet<string>();
            matchedNpc = 0;
            if (int.TryParse(query, out int id))
            {
                if (!groups.TryGetValue(id, out var group)) return result;
                result.UnionWith(group.Keys);
                if (!quests) matchedNpc = id;
                return result;
            }

            bool MatchesName(string key) => (english[key] is JValue en && matches((string)en)) ||
                (russian[key] is JValue ru && matches((string)ru));
            bool all = string.IsNullOrWhiteSpace(query);
            foreach (var (number, group) in groups)
            {
                if (!all && !group.Names.Any(MatchesName)) continue;
                result.UnionWith(group.Keys);
                if (!quests) matchedNpc = matchedNpc == 0 ? number : -1;
            }
            return result;
        }

        internal (Texture image, string label, string tooltip) Icon(string key, bool npcMode = false)
        {
            if (!icons.TryGetValue(key, out var icon))
            {
                if (key.EndsWith(".mission_summary", StringComparison.Ordinal) ||
                    key.EndsWith(".mission_complete_summary", StringComparison.Ordinal))
                    return (null, "ГГ", "Главный герой");
                return (null, "", "");
            }
            // A common bark has no single owner until a search narrows it to one speaker.
            if (npcMode && matchedNpc > 0 && npcs[matchedNpc].Keys.Contains(key))
                icon = (npcs[matchedNpc].Portrait, "НПС", $"НПС {matchedNpc}");
            if (icon.address == null) return (null, icon.label, icon.tooltip);
            if (!textures.TryGetValue(icon.address, out var image) || !image)
            {
                // Borrow only recently displayed assets, even when scrolling through the full catalog.
                if (textures.Count >= 128) textures.Clear();
                image = MediaAssets.Resolve(icon.address, typeof(Texture2D)) as Texture;
                textures[icon.address] = image;
            }
            return (image, image ? "" : icon.label, icon.tooltip);
        }

        bool Exists(string key) => english[key] != null || russian[key] != null;

        static int[] Rows(Reader data, int parent, string field)
        {
            int index = data.Child(parent, field);
            return index < 0 ? Array.Empty<int>() : data.Children(index).ToArray();
        }

        static int Number(Reader data, int row, string field)
        {
            int index = data.Child(row, field);
            return index >= 0 && int.TryParse(data.Nodes[index].Value, out int value) ? value : 0;
        }

        static string Address(Reader data, int[] icons, int index)
        {
            if (index <= 0 || index >= icons.Length) return null;
            return GameplayUiCatalog.IconAddress(Number(data, icons[index], "m_iIconType"),
                Number(data, icons[index], "m_iIconNumber"));
        }

        void Speaker(int id, string key, bool name = false)
        {
            if (!npcs.TryGetValue(id, out var npc) || !Exists(key)) return;
            npc.Keys.Add(key);
            if (name) npc.Names.Add(key);
            // A shared greeting can belong to several NPCs, including variants without a portrait.
            if (!icons.TryGetValue(key, out var icon) || icon.address == null && npc.Portrait != null)
                icons[key] = (npc.Portrait, "НПС", $"НПС {id}");
        }

        void ReadNpcs(Reader data)
        {
            int table = data.Child(0, "m_pNpcTable");
            var portraits = Rows(data, table, "m_pNpcIconData");
            var overrides = NpcMediaBinding.Read(data, table).Where(b => b.Cue == NpcMediaBinding.Portrait)
                .ToDictionary(b => b.Npc, b => b.Address("ru"));
            string[] fields = { "str_name", "str_comment", "str_comment1", "str_comment2" };
            foreach (int row in Rows(data, table, "m_pNpcData"))
            {
                int id = Number(data, row, "m_iNpcNumber");
                if (id <= 0) continue;
                npcs[id] = new Group
                {
                    Portrait = overrides.GetValueOrDefault(id) ?? Address(data, portraits, Number(data, row, "m_iIcon1")),
                    BarkerType = Number(data, row, "m_iBarkerType")
                };
                int name = Number(data, row, "m_iNpcName");
                Speaker(id, $"content.npc.{id}.name", true);
                foreach (string field in fields)
                    Speaker(id, $"content.tabledata.npc.npc_string.{name}.{field}", field == "str_name");
                void Barks(int set)
                {
                    if (set <= 0) return;
                    foreach (string field in fields) Speaker(id, $"content.tabledata.npc.npc_barker.{set}.{field}");
                }
                Barks(Number(data, row, "m_iBarkerNumber"));
                foreach (int child in Rows(data, row, "_ffoneBarkerSets"))
                    if (int.TryParse(data.Nodes[child].Value, out int set)) Barks(set);
            }

            ReadGuides(data);
            ReadSubtitles();
        }

        void ReadGuides(Reader data)
        {
            var guides = Rows(data, data.Child(0, "m_pGuideTable"), "m_pGuideData");
            string[] guideFields = { "m_iNameIndex", "m_iSelect", "m_iLevelUp", "m_iLoginMail", "m_iLoginNomail" };
            for (int i = 1; i < guides.Length; ++i)
                foreach (string field in guideFields)
                    Speaker(GameplayUiController.GuideMailNpc(i),
                        $"content.tabledata.guide.guide_string.{Number(data, guides[i], field)}.sz_string", field == "m_iNameIndex");
        }

        // Tutorial subtitles carry the speaker before the colon instead of an XDT ID.
        void ReadSubtitles()
        {
            var speakers = npcs.SelectMany(pair => pair.Value.Names.Select(key => (pair.Key, name: (string)english[key])))
                .Where(e => !string.IsNullOrWhiteSpace(e.name)).ToLookup(e => e.name, e => e.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var line in english.Properties())
            {
                if (!line.Name.StartsWith("content.tutorial.scene.", StringComparison.Ordinal) &&
                    !line.Name.StartsWith("tutorial.chat.", StringComparison.Ordinal)) continue;
                string text = (string)line.Value ?? "";
                int split = text.IndexOf(':');
                if (split <= 0) continue;
                foreach (int id in speakers[text[..split].Trim()]) Speaker(id, line.Name);
            }
        }

        static string NanoAddress(Reader data, int row, int[] meshes, int[] art, int icon)
        {
            int mesh = Number(data, row, "m_iMesh");
            int node = mesh >= 0 && mesh < meshes.Length ? data.Child(meshes[mesh], "m_pstrMMeshModelString") : -1;
            int entry = icon >= 0 && icon < art.Length ? art[icon] : -1;
            return "icons/entities/nanos/nanoicon_" + GameplayUiCatalog.NanoIconSlug(
                node < 0 ? null : data.Nodes[node].Value, Number(data, entry, "m_iIconType"), Number(data, entry, "m_iIconNumber"));
        }

        Dictionary<(int type, int id), List<string>> ReadItems(Reader data)
        {
            var items = new Dictionary<(int, int), List<string>>();
            var tables = QuestLookups.Sections.Take(QuestLookups.ItemTypes.Count)
                .Concat(new[] { "m_pFaceItemTable", "m_pHeadItemTable", "m_pNanoTable" });
            foreach (string section in tables)
            {
                int table = data.Child(0, section);
                bool nano = section == "m_pNanoTable";
                string kind = nano ? "Nano" : "Item";
                int type = nano ? 19 : Array.IndexOf(QuestLookups.Sections, section);
                string category = section.Replace("m_p", "").Replace("ItemTable", "");
                string prefix = nano ? "nano.nano_string" : category.ToLowerInvariant() + "_item.item_string";
                var art = Rows(data, table, $"m_p{kind}IconData");
                var meshes = nano ? Rows(data, table, "m_pNanoMeshData") : Array.Empty<int>();
                foreach (int row in Rows(data, table, $"m_p{kind}Data"))
                {
                    int id = Number(data, row, nano ? "m_iNanoNumber" : "m_iItemNumber");
                    if (id <= 0) continue;
                    int name = Number(data, row, nano ? "m_iNanoName" : "m_iItemName");
                    int icon = Number(data, row, nano ? "m_iIcon1" : "m_iIcon");
                    string address = nano ? NanoAddress(data, row, meshes, art, icon) : Address(data, art, icon);
                    string tooltip = nano ? $"Нано {id}" : $"Предмет {category} {id}";
                    var keys = new List<string>();
                    items[(type, id)] = keys;
                    void Add(string key)
                    {
                        if (!Exists(key)) return;
                        keys.Add(key);
                        icons.TryAdd(key, (address, nano ? "Нано" : "Предм.", tooltip));
                    }
                    // Both item fields use the name row in GameplayUiCatalog. m_iComment can point elsewhere.
                    Add($"content.tabledata.{prefix}.{name}.str_name");
                    Add($"content.tabledata.{prefix}.{name}.str_comment");
                    if (type == 8) Add($"content.quest_item.{id}.name");
                    if (!nano) continue;
                    Add($"content.tabledata.{prefix}.{name}.str_comment1");
                    Add($"content.nano.{id}.name");
                    Add($"content.nano.{id}.description");
                    Add($"content.nano.{id}.acquired_name");
                    Add($"content.nano.{id}.attribute");
                }
            }
            return items;
        }

        void ReadMissions(Reader data, WorldMissionCatalog catalog, Dictionary<(int type, int id), List<string>> items)
        {
            int table = data.Child(0, "m_pMissionTable");
            var journal = Rows(data, table, "m_pJournalData");
            var rewards = Rows(data, table, "m_pRewardData").ToDictionary(row => Number(data, row, "m_iMissionRewardID"));
            var barkers = npcs.Where(n => n.Value.BarkerType > 0).ToLookup(n => n.Value.BarkerType, n => n.Value);
            // Offer and hand-in text are repeated on intermediate stages. Their temporary contacts
            // do not speak these lines, even when the intermediate objective is a conversation.
            var contacts = catalog.Tasks.GroupBy(task => task.MissionId).ToDictionary(group => group.Key, group =>
            {
                var first = group.First(task => task.IsFirst);
                var last = group.First(task => task.IsFinal);
                return (giver: first.GiverNpc > 0 ? first.GiverNpc : first.JournalNpc,
                    receiver: last.TalkNpc > 0 ? last.TalkNpc : last.JournalNpc);
            });
            foreach (int row in Rows(data, table, "m_pMissionData"))
            {
                var task = catalog.Find(Number(data, row, "m_iHTaskID"));
                if (task == null || task.MissionId <= 0) continue;
                if (!missions.TryGetValue(task.MissionId, out var quest)) missions.Add(task.MissionId, quest = new Group());
                string hint = $"Квест {task.MissionId} · Этап {task.TaskId}";
                void Actor(int id)
                {
                    if (npcs.TryGetValue(id, out var npc)) quest.Keys.UnionWith(npc.Names);
                }
                void Add(string key, int npc = 0, bool title = false, bool summary = false)
                {
                    if (!Exists(key)) return;
                    quest.Keys.Add(key);
                    if (title) quest.Names.Add(key);
                    if (npc > 0) Speaker(npc, key);
                    icons.TryAdd(key, (null, summary ? "ГГ" : "КВ", hint));
                }
                void Line(int index, int npc = 0, string field = null, int bark = 0)
                {
                    bool title = field == "title";
                    bool summary = field is "mission_summary" or "mission_complete_summary";
                    if (field != null) Add($"content.mission.task.{task.TaskId}.{field}", npc, title, summary);
                    if (index <= 0) return;
                    string key = $"content.tabledata.mission.mission_string.{index}.str_name_string";
                    Add(key, npc, title, summary);
                    Add($"content.mission.string.{index}", npc, title, summary);
                    // Reactions after a quest are assigned to a speaker category, not a single NPC.
                    if (bark <= 0 || !Exists(key)) return;
                    icons[key] = (null, "НПС", $"{hint} · Общая реплика");
                    foreach (var actor in barkers[bark]) actor.Keys.Add(key);
                }
                void Dialogue(WorldMissionDialogue dialogue)
                {
                    Actor(dialogue.MessageNpc);
                    Actor(dialogue.BubbleNpc);
                    Line(dialogue.MessageString, dialogue.MessageNpc);
                    Line(dialogue.BubbleString, dialogue.BubbleNpc);
                }

                Actor(task.GiverNpc);
                Actor(task.JournalNpc);
                Actor(task.EndNpc);
                Actor(task.EscortNpc);
                Actor(task.WaypointNpc);
                foreach (int id in task.KillTypes) Actor(id);
                Line(task.MissionNameString, field: "title");
                Line(Number(data, row, "m_iHCurrentObjective"), field: "objective");
                int entry = task.JournalRow > 0 && task.JournalRow < journal.Length ? journal[task.JournalRow] : -1;
                var (giver, receiver) = contacts[task.MissionId];
                Line(Number(data, entry, "m_iDetaileMissionDesc"), giver, "offer_description");
                Line(Number(data, entry, "m_iDetailedTaskDesc"), task.JournalNpc, "task_description");
                Line(Number(data, entry, "m_iDetaileMissionCompleteSummary"), receiver, "completion_description");
                Line(Number(data, entry, "m_iMissionSummary"), field: "mission_summary");
                Line(Number(data, entry, "m_iMissionCompleteSummary"), field: "mission_complete_summary");
                Dialogue(task.StartDialogue);
                Dialogue(task.SuccessDialogue);
                Dialogue(task.FailureDialogue);
                for (int i = 0; i < task.BarkerTextIds.Length; ++i) Line(task.BarkerTextIds[i], bark: i + 1);
                for (int i = 0; i < task.MentorEmailIds.Length; ++i)
                {
                    if (task.MentorEmailIds[i] <= 0) continue;
                    int guide = GameplayUiController.GuideMailNpc(i + 1);
                    Actor(guide);
                    Line(task.MentorEmailIds[i], guide);
                }
                LinkItems(quest, task, data, row, rewards.GetValueOrDefault(task.RewardId, -1), items);
            }
        }

        static readonly string[] QuestItems = { "m_iCSTItemID", "m_iCSUItemID", "m_iSTItemID", "m_iSUItem", "m_iFItemID", "m_iDelItemID" };

        void LinkItems(Group quest, WorldMissionDefinition task, Reader data, int row, int reward,
            Dictionary<(int type, int id), List<string>> items)
        {
            void Item(int type, int id)
            {
                if (id > 0 && items.TryGetValue((type, id), out var keys)) quest.Keys.UnionWith(keys);
            }
            Item(19, task.GrantedNanoId);
            foreach (int nano in task.RequiredNanos) Item(19, nano);
            foreach (string field in QuestItems)
                foreach (int node in Rows(data, row, field))
                    if (int.TryParse(data.Nodes[node].Value, out int id)) Item(8, id);

            if (task.RewardId <= 0 || reward < 0) return;
            if (Number(data, reward, "m_iCash") > 0 && Exists("ui.journal_view.taros"))
                quest.Keys.Add("ui.journal_view.taros");
            if (Number(data, reward, "m_iFusionMatter") > 0 && Exists("ui.journal_view.fusion_matter"))
                quest.Keys.Add("ui.journal_view.fusion_matter");
            var types = WorldMissionCatalog.Array(data, reward, "m_iMissionRewarItemType", 4);
            var ids = WorldMissionCatalog.Array(data, reward, "m_iMissionRewardItemID", 4);
            for (int i = 0; i < ids.Length; ++i) Item(types[i], ids[i]);
        }
    }
}
