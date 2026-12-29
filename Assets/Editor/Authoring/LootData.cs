using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FFOne.Editor
{
    internal sealed class LootData
    {
        public static readonly Dictionary<string, (string title, string id)> Tables = new()
        {
            ["Mobs"] = ("Мобы", "MobID"),
            ["MobDrops"] = ("Правила выпадения", "MobDropID"),
            ["MiscDropTypes"] = ("Ресурсы", "MiscDropTypeID"),
            ["MiscDropChances"] = ("Шансы ресурсов", "MiscDropChanceID"),
            ["CrateDropTypes"] = ("Группы ящиков", "CrateDropTypeID"),
            ["CrateDropChances"] = ("Шансы ящиков", "CrateDropChanceID"),
            ["Crates"] = ("Ящики", "CrateID"),
            ["RarityWeights"] = ("Веса редкости", "RarityWeightID"),
            ["ItemSets"] = ("Наборы", "ItemSetID"),
            ["ItemReferences"] = ("Предметы", "ItemReferenceID"),
            ["NanoCapsules"] = ("Капсулы нано", "CrateID"),
            ["Racing"] = ("Призы за гонки", "EPID"),
            ["Events"] = ("События", "EventID")
        };
        public static readonly string[] Resources = { "Taro", "FM", "Potion", "Boost" };
        public static readonly string[] Overrides = { "AlterItemWeightMap", "AlterGenderMap", "AlterRarityMap" };
        readonly JToken source;
        readonly Dictionary<string, Dictionary<int, JObject>> rows = new();
        public Dictionary<int, JObject> this[string name] => rows[name];

        public LootData(JToken source)
        {
            this.source = source;
            foreach (var pair in Tables)
            {
                var values = source[pair.Key];
                var entries = values is JObject map ? map.Properties().Select(p => p.Value) : values.Children();
                rows.Add(pair.Key, entries.Cast<JObject>().ToDictionary(v => (int)v[pair.Value.id]));
            }
        }

        public JObject Copy(string table, JObject template, int? explicitId = null)
        {
            // JSON object keys are storage slots. RustyFusion indexes by the ID
            // inside each row, which can differ even for an uninterrupted table.
            int id = explicitId ?? checked(rows[table].Keys.Max() + 1);
            if (rows[table].ContainsKey(id)) throw new InvalidDataException($"Уже существует запись {id}.");
            var result = (JObject)template.DeepClone();
            result[Tables[table].id] = id;
            if (source[table] is JObject entries)
            {
                int key = checked(entries.Properties().Max(p => int.Parse(p.Name, CultureInfo.InvariantCulture)) + 1);
                entries.Add(key.ToString(CultureInfo.InvariantCulture), result);
            }
            else ((JArray)source[table]).Add(result);
            rows[table].Add(id, result);
            return result;
        }

        static void Check(bool ok, string error)
        {
            if (!ok) throw new InvalidDataException(error);
        }

        static void CheckChance(JObject row, string key, string title)
        {
            int chance = (int)row[key], total = (int)row[key + "Total"];
            Check(total > 0 && chance >= 0 && chance <= total, $"{title}. Требуется 0 ≤ шанс ≤ всего, всего > 0.");
        }

        internal static void CheckWeights(JToken weights, string title)
        {
            Check(weights.Values<int>().All(v => v >= 0) && weights.Values<long>().Sum() is > 0 and <= int.MaxValue,
                $"{title}. Укажите неотрицательные веса с суммой от 1 до {int.MaxValue}.");
        }

        public void Validate(QuestLookups names)
        {
            foreach (var (id, mob) in rows["Mobs"])
                Check(id > 0 && names.Npcs.ContainsKey(id) && rows["MobDrops"].ContainsKey((int)mob["MobDropID"]),
                    $"Моб {id}. Проверьте NPC и правило выпадения.");
            foreach (var (id, item) in rows["ItemReferences"])
                Check((int)item["ItemID"] > 0 && names.Stats.ContainsKey(((int)item["Type"], (int)item["ItemID"])),
                    $"Ссылка {id}. Предмет не найден в таблице выбранного типа.");
            foreach (var (id, set) in rows["ItemSets"])
            {
                var refs = set["ItemReferenceIDs"].Values<int>().ToArray();
                Check(refs.Length > 0 && refs.All(rows["ItemReferences"].ContainsKey) && refs.Distinct().Count() == refs.Length,
                    $"Набор {id}. Нужны существующие предметы без повторов.");
                Check((int)set["DefaultItemWeight"] >= 0, $"Набор {id}. Отрицательный вес.");
                foreach (string key in Overrides)
                {
                    int max = key == "AlterGenderMap" ? 2 : key == "AlterRarityMap" ? 4 : int.MaxValue;
                    Check(((JObject)set[key]).Properties().All(v => (int)v.Value >= 0 && (int)v.Value <= max),
                        $"Набор {id}. Для {key} требуется значение от 0 до {max}.");
                }
            }
            foreach (var (id, rarity) in rows["RarityWeights"]) CheckWeights(rarity["Weights"], $"Редкость {id}");
            foreach (var (id, chance) in rows["CrateDropChances"])
            {
                CheckChance(chance, "DropChance", $"Шанс ящиков {id}");
                CheckWeights(chance["CrateTypeDropWeights"], $"Шанс ящиков {id}");
            }
            foreach (var (id, chance) in rows["MiscDropChances"])
                foreach (string key in Resources) CheckChance(chance, key + "DropChance", $"Шанс ресурсов {id} · {key}");
            foreach (var (id, amounts) in rows["MiscDropTypes"])
                foreach (string key in Resources) Check((int)amounts[key + "Amount"] >= 0, $"Ресурсы {id}. Отрицательное количество {key}.");
            foreach (var (id, capsule) in rows["NanoCapsules"])
                Check(id > 0 && names.Items[9].ContainsKey(id) && (int)capsule["Nano"] > 0 && names.Nanos.ContainsKey((int)capsule["Nano"]),
                    $"Капсула {id}. Не найден ящик или нано.");
            foreach (var (id, crate) in rows["Crates"])
            {
                Check(id > 0 && names.Items[9].ContainsKey(id) && !rows["NanoCapsules"].ContainsKey(id), $"Ящик {id}. Проверьте ID ящика.");
                var set = Linked(crate, "ItemSets");
                var rarity = Linked(crate, "RarityWeights");
                foreach (int gender in new[] { 1, 2 })
                    Check(HasItems(names, set, (JArray)rarity["Weights"], gender), $"Ящик {id}. Нет доступных наград для пола {gender}.");
            }
            foreach (var (id, group) in rows["CrateDropTypes"])
                Check(group["CrateIDs"].HasValues && group["CrateIDs"].Values<int>().All(i => i > 0 && names.Items[9].ContainsKey(i)),
                    $"Группа {id}. Выберите существующие ящики.");
            foreach (var (id, rule) in rows["MobDrops"])
            {
                Linked(rule, "MiscDropTypes");
                Linked(rule, "MiscDropChances");
                var crates = Linked(rule, "CrateDropTypes")["CrateIDs"];
                var weights = Linked(rule, "CrateDropChances")["CrateTypeDropWeights"];
                Check(crates.Count() == weights.Count(), $"Правило {id}. Число ящиков и весов должно совпадать.");
                Check(crates.Values<int>().All(i => rows["Crates"].ContainsKey(i) || rows["NanoCapsules"].ContainsKey(i)),
                    $"Правило {id}. Для ящика не задано содержимое.");
            }
            foreach (var (id, race) in rows["Racing"])
                Check(race["Rewards"].Values<int>().All(i => i == 0 || rows["Crates"].ContainsKey(i)), $"Гонка {id}. Не найден приз.");
            foreach (var entry in rows["Events"].Values) Linked(entry, "MobDrops");
        }

        public JObject Linked(JObject row, string table)
        {
            int id = (int)row[Tables[table].id];
            if (!rows[table].TryGetValue(id, out var linked))
                throw new InvalidDataException($"Не найдена запись «{Tables[table].title}» {id}.");
            return linked;
        }

        // Server crate_pool filters by gender and eligible rarity before rolling.
        // Zero rarity matches all tiers. A missing rarity defaults to the first.
        bool HasItems(QuestLookups names, JObject set, JArray tiers, int gender)
        {
            long total = 0;
            foreach (int id in set["ItemReferenceIDs"].Values<int>())
            {
                var item = rows["ItemReferences"][id];
                var stats = names.Stats[((int)item["Type"], (int)item["ItemID"])];
                string key = id.ToString(CultureInfo.InvariantCulture);
                int required = (int?)set["AlterGenderMap"][key] ?? (int?)stats["m_iReqSex"] ?? 0;
                if (!(bool)set["IgnoreGender"] && required != 0 && required != gender) continue;
                int rarity = (int?)set["AlterRarityMap"][key] ?? (int?)stats["m_iRarity"] ?? 1;
                if (!(bool)set["IgnoreRarity"] && rarity != 0 && (rarity < 1 || rarity > tiers.Count || (int)tiers[rarity - 1] <= 0)) continue;
                total += (int?)set["AlterItemWeightMap"][key] ?? (int)set["DefaultItemWeight"];
            }
            Check(total <= int.MaxValue, $"Набор {set["ItemSetID"]}. Сумма весов слишком велика.");
            return total > 0;
        }
    }
}
