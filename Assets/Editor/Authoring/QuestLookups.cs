using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FFOne.Editor
{
    // RustyFusion addresses inventory by (type, item number). The item name is
    // a separate string-table index, not necessarily equal to the item number.
    internal sealed class QuestLookups
    {
        static readonly string[] ItemTables =
        {
            "Weapon", "Shirts", "Pants", "Shoes", "Hat", "Glass", "Back", "General", "Quest", "Chest", "Vehicle"
        };
        public static readonly string[] Sections = ItemTables.Select(name => $"m_p{name}ItemTable")
            .Concat(new[] { "m_pNpcTable", "m_pNanoTable" }).ToArray();
        public static readonly Dictionary<int, string> ItemTypes = new()
        {
            [0] = "Оружие", [1] = "Верх", [2] = "Низ", [3] = "Обувь", [4] = "Голова", [5] = "Лицо",
            [6] = "Спина", [7] = "Расходники", [8] = "Квестовые", [9] = "Ящики", [10] = "Транспорт"
        };

        public readonly Dictionary<int, string> Npcs, Nanos;
        public readonly HashSet<int> Hostiles = new(), Speakers = new();
        public readonly Dictionary<int, string>[] Items = new Dictionary<int, string>[ItemTables.Length];
        public readonly Dictionary<(int type, int id), JObject> Stats = new();

        public static bool CanGiveQuest(JToken npc) =>
            (int)npc["m_iTeam"] != 2 && ((int)npc["m_iNpcType"] < 100 || (int)npc["m_iHNpc"] != 0);

        public QuestLookups(JObject xdt)
        {
            Npcs = Names(xdt["m_pNpcTable"], "Npc");
            foreach (var npc in xdt["m_pNpcTable"]["m_pNpcData"])
            {
                int id = (int)npc["m_iNpcNumber"];
                if (id <= 0) continue;
                if ((int)npc["m_iTeam"] == 2) Hostiles.Add(id);
                else if (CanGiveQuest(npc)) Speakers.Add(id);
            }
            Nanos = Names(xdt["m_pNanoTable"], "Nano");
            for (int type = 0; type < ItemTables.Length; ++type)
            {
                var table = xdt[Sections[type]];
                Items[type] = Names(table, "Item");
                foreach (JObject row in table["m_pItemData"])
                    Stats[(type, (int)row["m_iItemNumber"])] = row;
            }
        }

        static Dictionary<int, string> Names(JToken table, string kind)
        {
            var strings = (JArray)table[$"m_p{kind}StringData"];
            var result = new Dictionary<int, string> { [0] = "Нет" };
            foreach (var row in table[$"m_p{kind}Data"])
            {
                int id = (int)row[$"m_i{kind}Number"];
                int name = (int)row[$"m_i{kind}Name"];
                if (id > 0) result[id] = name >= 0 && name < strings.Count ? (string)strings[name]["m_strName"] ?? "" : "";
            }
            return result;
        }

        public string ItemName(int type, int id) => type >= 0 && type < Items.Length
            && Items[type].TryGetValue(id, out string name) ? name : $"Не найден предмет {type}/{id}";
    }
}
