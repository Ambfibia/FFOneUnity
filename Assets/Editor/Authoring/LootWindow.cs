using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using static FFOne.Editor.LootData;

namespace FFOne.Editor
{
    internal sealed class LootWindow : AuthoringWindow
    {
        static readonly string[] ResourceNames = { "Тарос", "FM", "Зелья нано", "Усилители" };
        readonly Stack<(string table, JObject row)> history = new();
        LootData data;
        QuestLookups names;
        string table = "Mobs";
        DropdownField category;
        Button back, copy;

        [MenuItem("FFOne/Лут", false, 7)]
        static void Open() => OpenEditor<LootWindow>("Лут");

        internal static void OpenMob(int npcId)
        {
            var window = OpenEditor<LootWindow>("Лут");
            window.rootVisualElement.schedule.Execute(() =>
            {
                if (window.data == null) return;
                if (window.data["Mobs"].TryGetValue(npcId, out var mob)) window.ShowTable("Mobs", mob);
                else if (!window.names.Hostiles.Contains(npcId))
                    window.Status("Сначала сохраните враждебного NPC и перечитайте данные лута.");
                else if (window.names.Npcs.TryGetValue(npcId, out string name) &&
                    EditorUtility.DisplayDialog("Лут", $"Для {npcId} · {name} ещё нет правила. Создать привязку?", "Создать", "Отмена"))
                    window.Duplicate("Mobs", window.data["Mobs"].Values.First(), npcId);
            });
        }

        protected override void LoadData()
        {
            history.Clear();
            names = new QuestLookups(Store.Xdt(QuestLookups.Sections));
            data = new LootData(Store.Server("drops.json"));
        }

        protected override void ValidateData() => data.Validate(names);
        protected override void BuildToolbar(VisualElement toolbar)
        {
            category = new DropdownField(Tables.Values.Select(t => t.title).ToList(), Tables[table].title);
            category.RegisterValueChangedCallback(e =>
            {
                history.Clear();
                ShowTable(Tables.Single(pair => pair.Value.title == e.newValue).Key);
            });
            toolbar.Add(category);
            back = ActionButton("Назад", () =>
            {
                var previous = history.Pop();
                ShowTable(previous.table, previous.row);
            });
            toolbar.Add(back);
            copy = ActionButton("+ По образцу", CopySelected);
            copy.tooltip = "Создать запись на основе выбранной. Связанные таблицы остаются общими.";
            toolbar.Add(copy);
            UpdateToolbar();
        }

        void UpdateToolbar()
        {
            back.EnableInClassList("ff-admin-hidden", history.Count == 0);
            copy.EnableInClassList("ff-admin-hidden", table is "Racing" or "Events");
        }

        void CopySelected()
        {
            if (Selected == null) { Status("Выберите образец в списке."); return; }
            var row = (JObject)Selected.Value;
            string current = table;
            if (current is "Mobs" or "Crates" or "NanoCapsules")
            {
                var options = current == "Mobs" ? names.Npcs : names.Items[9];
                Pick(copy, options.Where(p => p.Key > 0 && (current == "Mobs" ? names.Hostiles.Contains(p.Key) && !data[current].ContainsKey(p.Key)
                    : !data["Crates"].ContainsKey(p.Key) && !data["NanoCapsules"].ContainsKey(p.Key))),
                    id => Duplicate(current, row, id));
            }
            else Duplicate(current, row);
        }

        void Duplicate(string current, JObject row, int? id = null)
        {
            var result = data.Copy(current, row, id);
            Changed();
            ShowTable(current, result);
        }

        void ShowTable(string name, JObject row = null)
        {
            table = name;
            category.SetValueWithoutNotify(Tables[name].title);
            UpdateToolbar();
            RefreshRows(row ?? data[table].Values.FirstOrDefault());
        }

        void Follow(string name, JObject target)
        {
            history.Push((table, (JObject)Selected.Value));
            ShowTable(name, target);
        }

        protected override IEnumerable<AuthoringRow> Rows()
        {
            foreach (var (id, value) in data[table])
                yield return new AuthoringRow($"{id}   {Summary(table, value)}", value);
        }

        string Summary(string name, JObject row)
        {
            string Join(string field) => string.Join(", ", row[field].Values<int>());
            switch (name)
            {
                case "Mobs": return $"{names.Npcs[(int)row["MobID"]]} · правило {row["MobDropID"]}";
                case "MobDrops": return $"Группа {row["CrateDropTypeID"]} · ресурсы {row["MiscDropTypeID"]}";
                case "CrateDropTypes": return $"Ящики {Join("CrateIDs")}";
                case "CrateDropChances": return $"{row["DropChance"]} / {row["DropChanceTotal"]} · {Join("CrateTypeDropWeights")}";
                case "MiscDropTypes": return $"{row["TaroAmount"]} тарос · {row["FMAmount"]} FM";
                case "MiscDropChances": return $"Тарос {row["TaroDropChance"]} / {row["TaroDropChanceTotal"]} · FM {row["FMDropChance"]} / {row["FMDropChanceTotal"]}";
                case "Crates": return $"{names.ItemName(9, (int)row["CrateID"])} · набор {row["ItemSetID"]}";
                case "NanoCapsules": return $"{names.ItemName(9, (int)row["CrateID"])} · {names.Nanos[(int)row["Nano"]]}";
                case "ItemSets": return $"Предметов {row["ItemReferenceIDs"].Count()} · вес {row["DefaultItemWeight"]}";
                case "RarityWeights": return Join("Weights");
                case "ItemReferences": return $"{names.ItemName((int)row["Type"], (int)row["ItemID"])} · {row["Type"]}/{row["ItemID"]}";
                case "Racing": return (string)row["EPName"];
                default: return $"Правило {row["MobDropID"]}";
            }
        }

        IEnumerable<KeyValuePair<int, string>> Options(string name) =>
            data[name].Select(p => new KeyValuePair<int, string>(p.Key, Summary(name, p.Value)));

        void OpenLink(VisualElement body, string caption, Action open)
        {
            var link = ActionButton(caption, open);
            link.RemoveFromClassList("ff-button--primary");
            link.AddToClassList("ff-admin-switch");
            link.AddToClassList("author-choice");
            link.tooltip = "Открыть · " + caption;
            body.Add(link);
        }

        void Links(VisualElement body, JObject row, params string[] targets)
        {
            foreach (string target in targets)
            {
                var (title, key) = Tables[target];
                var linked = data.Linked(row, target);
                OpenLink(body, $"{title} {row[key]}   ·   {Summary(target, linked)}", () => Follow(target, linked));
            }
            var change = Group(body, "Изменить связи или создать копию");
            var note = new Label("Выберите другую запись или создайте отдельную копию для этой связи. Вложенные записи останутся общими.");
            note.AddToClassList("author-note");
            change.Add(note);
            foreach (string target in targets)
            {
                var (title, key) = Tables[target];
                Choice(change, title, row[key], Options(target));
                change.Add(ActionButton($"Копия · {title}", () =>
                {
                    var fork = data.Copy(target, data.Linked(row, target));
                    row[key] = (int)fork[key];
                    Changed();
                    Follow(target, fork);
                }));
            }
        }

        protected override void DrawRow(VisualElement body, AuthoringRow selection)
        {
            var row = (JObject)selection.Value;
            var note = new Label("Правки общей записи влияют на всех, кто её использует.");
            note.AddToClassList("author-note");
            body.Add(note);
            switch (table)
            {
                case "Mobs":
                    Links(body, row, "MobDrops");
                    var rule = data.Linked(row, "MobDrops");
                    var amounts = data.Linked(rule, "MiscDropTypes");
                    var odds = data.Linked(rule, "MiscDropChances");
                    var chance = data.Linked(rule, "CrateDropChances");
                    var ids = data.Linked(rule, "CrateDropTypes")["CrateIDs"];
                    var weights = chance["CrateTypeDropWeights"].Values<double>().ToArray();
                    var preview = Group(body, "За победу", true);
                    for (int i = 0; i < Resources.Length; i++)
                    {
                        string key = Resources[i];
                        preview.Add(new Label($"{ResourceNames[i]}   {amounts[key + "Amount"]}    ·    {Rate(odds, key + "DropChance"):P2}"));
                    }
                    for (int i = 0; i < ids.Count() && i < weights.Length; ++i)
                    {
                        int id = (int)ids[i];
                        double rate = weights.Sum() > 0 ? Rate(chance, "DropChance") * weights[i] / weights.Sum() : 0;
                        var target = data["NanoCapsules"].ContainsKey(id) ? "NanoCapsules" : "Crates";
                        if (data[target].TryGetValue(id, out var crate))
                            OpenLink(preview, $"{rate:P2}    ·    {id}   {names.ItemName(9, id)}", () => Follow(target, crate));
                    }
                    body.Add(ActionButton("Открыть NPC", () => NpcWindow.OpenNpc((int)row["MobID"])));
                    break;
                case "MobDrops":
                    Links(body, row, "MiscDropTypes", "MiscDropChances", "CrateDropTypes", "CrateDropChances");
                    break;
                case "Crates":
                    Links(body, row, "ItemSets", "RarityWeights");
                    break;
                case "CrateDropTypes":
                    var choices = Options("Crates").Concat(Options("NanoCapsules")).ToArray();
                    int slot = 1;
                    foreach (var value in row["CrateIDs"]) Choice(body, $"Ящик {slot++}", value, choices);
                    Resize(body, (JArray)row["CrateIDs"]);
                    break;
                case "CrateDropChances":
                    Chance(body, row, "DropChance", "Ящик");
                    var values = (JArray)row["CrateTypeDropWeights"];
                    for (int i = 0; i < values.Count; ++i) Field(body, $"Вес ящика {i + 1}", values[i]);
                    Resize(body, values);
                    break;
                case "MiscDropTypes":
                case "MiscDropChances":
                    for (int i = 0; i < Resources.Length; i++)
                    {
                        if (table == "MiscDropTypes") Field(body, ResourceNames[i], row[Resources[i] + "Amount"]);
                        else Chance(body, row, Resources[i] + "DropChance", ResourceNames[i]);
                    }
                    break;
                case "RarityWeights":
                    int tier = 1;
                    foreach (var weight in row["Weights"]) Field(body, $"Редкость {tier++}", weight);
                    break;
                case "ItemSets": DrawSet(body, row); break;
                case "ItemReferences":
                    Choice(body, "Тип", row["Type"], QuestLookups.ItemTypes);
                    Choice(body, "Предмет", row["ItemID"], names.Items[(int)row["Type"]].Where(p => p.Key > 0));
                    break;
                case "NanoCapsules": Choice(body, "Нано", row["Nano"], names.Nanos.Where(p => p.Key > 0)); break;
                case "Racing":
                    int rank = 1;
                    var rewards = new[] { new KeyValuePair<int, string>(0, "Нет") }.Concat(Options("Crates")).ToArray();
                    foreach (var reward in row["Rewards"]) Choice(body, $"Ранг {rank++}", reward, rewards);
                    break;
                case "Events":
                    body.Add(new HelpBox("RustyFusion пока не применяет событийные правила при победе над мобом.", HelpBoxMessageType.Info));
                    Links(body, row, "MobDrops");
                    break;
            }
        }

        static double Rate(JObject row, string key) =>
            (double)row[key + "Total"] > 0 ? (double)row[key] / (double)row[key + "Total"] : 0;

        void Chance(VisualElement body, JObject row, string key, string title)
        {
            Field(body, title + " · шанс", row[key]);
            Field(body, title + " · из", row[key + "Total"]);
        }

        void Resize(VisualElement body, JArray array)
        {
            var actions = new VisualElement();
            actions.AddToClassList("author-row");
            actions.Add(ActionButton("+ Позиция", () => { array.Add(array.Last.DeepClone()); Changed(); Redraw(); }));
            if (array.Count > 1)
                actions.Add(ActionButton("Убрать последнюю", () => { array.RemoveAt(array.Count - 1); Changed(); Redraw(); }));
            body.Add(actions);
        }

        void DrawSet(VisualElement body, JObject set)
        {
            Field(body, "Любая редкость", set["IgnoreRarity"]);
            Field(body, "Любой пол", set["IgnoreGender"]);
            Field(body, "Базовый вес", set["DefaultItemWeight"]);
            var ids = (JArray)set["ItemReferenceIDs"];
            Button add = null;
            add = ActionButton("+ Предмет", () =>
            {
                var present = new HashSet<int>(ids.Values<int>());
                Pick(add, Options("ItemReferences").Where(p => !present.Contains(p.Key)), id =>
                {
                    ids.Add(id);
                    Changed();
                    Redraw();
                });
            });
            body.Add(add);
            var template = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/LootOverride.uxml");
            foreach (var value in ids)
            {
                int id = (int)value;
                string key = id.ToString(CultureInfo.InvariantCulture);
                var item = data["ItemReferences"][id];
                var group = Group(body, $"{id}   {Summary("ItemReferences", item)}");
                OpenLink(group, "Открыть предмет", () => Follow("ItemReferences", item));
                Override("AlterItemWeightMap", "Вес");
                Override("AlterGenderMap", "Пол (0–2)");
                Override("AlterRarityMap", "Редкость (0–4)");
                if (ids.Count > 1) group.Add(ActionButton("Убрать из набора", () =>
                {
                    foreach (string field in Overrides) ((JObject)set[field]).Remove(key);
                    value.Remove();
                    Changed();
                    Redraw();
                }));

                void Override(string field, string title)
                {
                    var map = (JObject)set[field];
                    var line = template.CloneTree();
                    var toggle = line.Q<Toggle>();
                    toggle.text = title;
                    toggle.SetValueWithoutNotify(map[key] != null);
                    var editor = line.Q(className: "author-wide");
                    void Refresh()
                    {
                        editor.Clear();
                        if (map[key] != null) Field(editor, "", map[key]);
                        else editor.Add(new Label("По умолчанию"));
                    }
                    toggle.RegisterValueChangedCallback(evt =>
                    {
                        if (evt.newValue) map[key] = field == "AlterItemWeightMap" ? (int)set["DefaultItemWeight"] : 0;
                        else map.Remove(key);
                        Changed();
                        Refresh();
                    });
                    Refresh();
                    group.Add(line);
                }
            }
        }
    }
}
