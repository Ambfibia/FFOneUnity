using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed class NpcWindow : AuthoringWindow
    {
        static readonly string[] ProfileFields = { "m_iNpcNumber", "m_iNpcName", "m_iNpcType", "m_iNpcLevel",
            "m_iTeam", "m_iHP", "m_iHNpc", "m_iHNpcNum", "m_iMesh", "m_iIcon1", "m_iComment", "m_fScale",
            "m_iHeight", "m_iRadius", "m_iWalkSpeed", "m_iRunSpeed", "m_iBarkerNumber" };

        JObject table;
        JArray npcs, names, meshes, tasks, questTexts;
        Dictionary<int, string> roles, models, humanModels;
        IReadOnlyDictionary<string, string> routes;
        HashSet<(int id, int mesh)> missingModels;
        readonly Dictionary<int, string> team = new() { [0] = "Нейтральный", [1] = "Союзник", [2] = "Противник" };
        int category;

        [MenuItem("FFOne/NPC", false, 2)]
        static void Open() => OpenEditor<NpcWindow>("NPC");

        internal static void OpenNpc(int id)
        {
            var window = OpenEditor<NpcWindow>("NPC");
            window.rootVisualElement.schedule.Execute(() =>
            {
                if (window.npcs == null) return;
                window.category = 0;
                window.rootVisualElement.Q<DropdownField>(className: "npc-filter").index = 0;
                var npc = window.npcs.FirstOrDefault(n => Id(n) == id);
                if (npc != null) window.RefreshRows(npc);
                else window.Status($"NPC {id} отсутствует. Проверьте сохранение и перечитайте данные.");
            });
        }

        static int Id(JToken npc) => (int)npc["m_iNpcNumber"];
        static bool Human(JToken npc) => (int)npc["m_iHNpc"] != 0;
        string Name(JToken npc) => (string)names[(int)npc["m_iNpcName"]]["m_strName"];
        string Model(int i) => (string)meshes[i]["m_pstrMMeshModelString"];

        protected override void LoadData()
        {
            var xdt = Store.Xdt("m_pNpcTable", "m_pMissionTable");
            table = (JObject)xdt["m_pNpcTable"];
            names = (JArray)table["m_pNpcStringData"];
            meshes = (JArray)table["m_pNpcMeshData"];
            npcs = (JArray)table["m_pNpcData"];
            tasks = (JArray)xdt["m_pMissionTable"]["m_pMissionData"];
            questTexts = (JArray)xdt["m_pMissionTable"]["m_pMissionStringData"];
            var appearances = (JArray)Store.Hnpc()["appearances"];
            roles = npcs.Skip(1).GroupBy(n => (int)n["m_iNpcType"])
                .OrderBy(g => g.Key).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(Name).Distinct().Take(2)));
            models = Enumerable.Range(1, meshes.Count - 1).ToDictionary(i => i, Model);
            routes = Store.ModelRoutes();
            missingModels = npcs.Skip(1).Where(MissingModel).Select(n => (Id(n), (int)n["m_iMesh"])).ToHashSet();
            models[0] = "Без модели";
            var users = npcs.Where(Human).ToLookup(n => (int)n["m_iHNpcNum"]);
            humanModels = appearances.Where(a => a["parts"].HasValues).ToDictionary(a => (int)a["index"], a =>
                HnpcWindow.Describe(a) + "   " + string.Join(", ", users[(int)a["index"]].Select(Name).Distinct().Take(2)));
        }

        protected override void BuildToolbar(VisualElement toolbar)
        {
            var filter = new DropdownField(new List<string> { "Все NPC", "HNPC", "Противники", "Точки и маркеры" }, category);
            filter.AddToClassList("npc-filter");
            filter.RegisterValueChangedCallback(_ => { category = filter.index; RefreshRows(); });
            toolbar.Add(filter);
            toolbar.Add(ActionButton("+ NPC по образцу", () =>
            {
                if (Selected == null) throw new InvalidOperationException("Сначала выберите образец NPC.");
                var copy = Duplicate(table, (JObject)Selected.Value);
                Changed();
                RefreshRows(copy);
            }));
        }

        internal static JObject Duplicate(JObject table, JObject source)
        {
            var rows = (JArray)table["m_pNpcData"];
            var strings = (JArray)table["m_pNpcStringData"];
            int next = checked(rows.Max(Id) + 1);
            var copy = (JObject)source.DeepClone();
            copy["m_iNpcNumber"] = next;
            var text = (JObject)strings[(int)source["m_iNpcName"]].DeepClone();
            text["m_strName"] = $"{text["m_strName"]} {next}";
            if ((int)source["m_iComment"] == (int)source["m_iNpcName"]) copy["m_iComment"] = strings.Count;
            copy["m_iNpcName"] = strings.Count;
            strings.Add(text);
            rows.Add(copy);
            if (table[NpcMediaBinding.Table] is JArray media)
            {
                foreach (var binding in media.Where(v => Id(v) == Id(source)).ToArray())
                {
                    var duplicate = binding.DeepClone();
                    duplicate["m_iNpcNumber"] = next;
                    media.Add(duplicate);
                }
            }
            return copy;
        }

        protected override IEnumerable<AuthoringRow> Rows()
        {
            foreach (var npc in npcs.Skip(1))
            {
                if (category == 1 && !Human(npc) || category == 2 && (int)npc["m_iTeam"] != 2 ||
                    category == 3 && (int)npc["m_iNpcType"] < 100) continue;
                string prefix = Human(npc) ? "HNPC  " : "";
                yield return new AuthoringRow($"{Id(npc)}   {prefix}{Name(npc)}", npc,
                    $"{Model((int)npc["m_iMesh"])} {names[(int)npc["m_iNpcName"]]["m_strComment"]}");
            }
        }

        protected override void DrawRow(VisualElement body, AuthoringRow row)
        {
            var npc = (JObject)row.Value;
            int id = Id(npc);
            AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/NpcCard.uxml").CloneTree(body);
            var links = body.Q(className: "npc-shortcuts");
            links.Add(ActionButton("На карту", () => PlacementWindow.ChooseNpc(id)));
            if ((int)npc["m_iTeam"] == 2) links.Add(ActionButton("Лут", () => LootWindow.OpenMob(id)));
            else if (QuestLookups.CanGiveQuest(npc))
                links.Add(ActionButton("+ Квест", () => QuestWindow.CreateForNpc(id)));
            if (Human(npc)) links.Add(ActionButton("Облик HNPC", () => HnpcWindow.OpenAppearance((int)npc["m_iHNpcNum"])));
            RelatedQuests(links, id);
            NpcPreview.AddForNpc(body.Q(className: "npc-viewer"), Store, npc);
            DrawText(body, npc);
            var stats = body.Q<Foldout>(className: "npc-stats");
            Choice(stats, "Тип · примеры", npc["m_iNpcType"], roles);
            Choice(stats, "Команда", npc["m_iTeam"], team);
            Field(stats, "Уровень", npc["m_iNpcLevel"]);
            Field(stats, "Здоровье", npc["m_iHP"]);
            var appearance = body.Q<Foldout>(className: "npc-model-settings");
            var human = new Toggle("Сборный HNPC") { value = Human(npc) };
            human.RegisterValueChangedCallback(evt =>
            {
                npc["m_iHNpc"] = evt.newValue ? 1 : 0;
                if (evt.newValue && !humanModels.ContainsKey((int)npc["m_iHNpcNum"]))
                    npc["m_iHNpcNum"] = humanModels.Keys.First();
                Changed();
                Redraw();
            });
            appearance.Add(human);
            if (Human(npc)) Choice(appearance, "Облик", npc["m_iHNpcNum"], humanModels);
            else Choice(appearance, "Модель", npc["m_iMesh"], models);
            var media = body.Q<Foldout>(className: "npc-media");
            media.Add(MediaPicker.Create(table, npc, Changed));
            var motion = body.Q<Foldout>(className: "npc-movement");
            Field(motion, "Масштаб", npc["m_fScale"]);
            Field(motion, "Высота, см", npc["m_iHeight"]);
            Field(motion, "Радиус, см", npc["m_iRadius"]);
            Field(motion, "Скорость ходьбы", npc["m_iWalkSpeed"]);
            Field(motion, "Скорость бега", npc["m_iRunSpeed"]);
            var barks = (JArray)table["m_pNpcBarkerData"];
            var speech = Group(media, "Фоновые реплики");
            Choice(speech, "Набор", npc["m_iBarkerNumber"], barks.Select((v, i) =>
                new KeyValuePair<int, string>(i, i == 0 ? "Нет" : (string)v["m_strName"])));
            int bark = (int)npc["m_iBarkerNumber"];
            if (bark > 0) Fields(speech, (JObject)barks[bark], "m_iExtraNumber");
            Fields(Group(body, "Прочие поля XDT"), npc, ProfileFields);
        }

        void DrawText(VisualElement body, JObject npc)
        {
            int index = (int)npc["m_iNpcName"];
            var strings = body.Q(className: "npc-strings");
            if (npcs.Count(n => (int)n["m_iNpcName"] == index) > 1)
            {
                strings.Add(new HelpBox("Изменения имени и приветствия затронут всех NPC с этим текстом.", HelpBoxMessageType.Warning));
                strings.Add(ActionButton("Отделить текст этого NPC", () =>
                {
                    npc["m_iNpcName"] = names.Count;
                    names.Add(names[index].DeepClone());
                    Changed();
                    Redraw();
                }));
            }
            Field(strings, "Имя XDT", names[index]["m_strName"]);
            Field(strings, "Приветствие XDT", names[index]["m_strComment"]);
            var translations = body.Q(className: "npc-translations");
            translations.Add(ActionButton("Имя", () => TextWindow.OpenKey($"content.npc.{Id(npc)}.name")));
            translations.Add(ActionButton("Приветствие", () => TextWindow.OpenKey($"content.tabledata.npc.npc_string.{index}.str_comment")));
        }

        void RelatedQuests(VisualElement links, int id)
        {
            var related = tasks.Where(t => (int)t["m_iHNPCID"] == id || (int)t["m_iHTerminatorNPCID"] == id ||
                t["m_iCSUEnemyID"].Values<int>().Contains(id)).ToArray();
            if (related.Length == 0) return;
            string Caption(JToken task)
            {
                int index = (int)task["m_iHMissionName"];
                string title = index > 0 && index < questTexts.Count ? (string)questTexts[index]["m_pstrNameString"] : "";
                return $"Квест {QuestData.MissionId(task)} · {title}";
            }
            Button open = null;
            open = ActionButton($"Этапы квестов ({related.Length})", () =>
            {
                if (related.Length == 1) QuestWindow.OpenTask(QuestData.TaskId(related[0]));
                else Pick(open, related.ToDictionary(QuestData.TaskId, Caption), QuestWindow.OpenTask);
            });
            open.tooltip = related.Length == 1 ? Caption(related[0]) : "Найти этап по номеру или названию квеста";
            links.Add(open);
        }

        bool MissingModel(JToken npc) => !Human(npc) && (int)npc["m_iNpcType"] < 100 &&
            !routes.ContainsKey(Model((int)npc["m_iMesh"]));

        protected override void ValidateData()
        {
            MediaAssets.ValidateBindings(table);
            foreach (var npc in npcs.Skip(1))
            {
                if ((int)npc["m_iNpcLevel"] <= 0 || (int)npc["m_iHP"] <= 0 || (double)npc["m_fScale"] <= 0)
                    throw new InvalidDataException($"NPC {Id(npc)} — уровень, здоровье и масштаб должны быть положительными.");
                if (MissingModel(npc) && !missingModels.Contains((Id(npc), (int)npc["m_iMesh"])))
                    throw new InvalidDataException($"NPC {Id(npc)} — выберите модель с привязкой к ассету Unity.");
            }
        }
    }
}
