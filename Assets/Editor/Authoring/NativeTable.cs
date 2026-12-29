using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Kind = FFOne.Content.NativeDataDocument.ValueKind;

namespace FFOne.Editor
{
    // Keep only indices into the selected section. Parsing the entire XDT into
    // JTokens would round numbers and create a second copy of over a million nodes.
    internal sealed class NativeTable
    {
        readonly NativeDataDocument.RowReader reader;
        readonly Dictionary<int, string> changes = new();
        public readonly NativeDataDocument Document;
        public bool Shared => Document.Identity == "data/tables/xdt.json";
        public bool Modified => changes.Count > 0;

        public NativeTable(NativeDataDocument document)
        {
            Document = document;
            reader = new NativeDataDocument.RowReader(document);
        }

        public string Value(int index) => changes.TryGetValue(index, out var value)
            ? value : reader.Nodes[index].Value;

        public string Field(int row, string key)
        {
            int index = reader.Child(row, key);
            return index < 0 ? null : Value(index);
        }

        static string SectionTitle(string key) => key switch
        {
            "m_pAnimationTable" => "Анимации", "m_pAvatarTable" => "Персонажи",
            "m_pBackItemTable" => "Рюкзаки", "m_pChatTable" => "Чат",
            "m_pChestItemTable" => "Контейнеры", "m_pClassSkillTable" => "Навыки классов",
            "m_pClassTable" => "Классы", "m_pCombiningTable" => "Комбинирование",
            "m_pConditionTable" => "Состояния", "m_pCreationItemTable" => "Начальная экипировка",
            "m_pCutSceneTable" => "Ролики", "m_pEmoteTable" => "Эмоции",
            "m_pEnchantTable" => "Улучшения", "m_pFaceItemTable" => "Лица",
            "m_pFilterTable" => "Фильтры", "m_pFirstUseTable" => "Первое использование",
            "m_pGeneralItemTable" => "Предметы", "m_pGlassItemTable" => "Очки",
            "m_pGuideTable" => "Наставники", "m_pHatItemTable" => "Головные уборы",
            "m_pHeadItemTable" => "Головы", "m_pHelpTable" => "Справка",
            "m_pInstanceTable" => "Инстансы", "m_pMessageTable" => "Сообщения",
            "m_pMissionTable" => "Квесты", "m_pNameTable" => "Имена",
            "m_pNanoTable" => "Нано", "m_pNpcTable" => "NPC",
            "m_pPantsItemTable" => "Брюки", "m_pQuestItemTable" => "Квестовые предметы",
            "m_pRulesTable" => "Правила", "m_pShinyTable" => "Коллекционные предметы",
            "m_pShirtsItemTable" => "Верхняя одежда", "m_pShoesItemTable" => "Обувь",
            "m_pSkillBookTable" => "Книги навыков", "m_pSkillTable" => "Навыки",
            "m_pTransportationTable" => "Маршруты", "m_pVehicleItemTable" => "Транспорт",
            "m_pVendorTable" => "Торговцы", "m_pWeaponItemTable" => "Оружие",
            "m_pXComTable" => "XCom", "_ffone" => "Публикация",
            _ => null
        };

        public void Edit(int index, string value)
        {
            if (Shared) throw new InvalidOperationException("Правьте общую XDT в редакторе соответствующего раздела.");
            var node = reader.Nodes[index];
            if (node.Kind is not (Kind.Number or Kind.Boolean or Kind.String))
                throw new InvalidOperationException("Выберите отдельное значение.");
            if (value == node.Value) changes.Remove(index);
            else changes[index] = value;
        }

        public void Apply()
        {
            var check = ScriptableObject.CreateInstance<NativeDataDocument>();
            try
            {
                foreach (var (index, value) in changes)
                {
                    var node = reader.Nodes[index];
                    if (node.Kind == Kind.String) continue;
                    try
                    {
                        check.Import(value);
                        if (check.Nodes.Length != 1 || check.Nodes[0].Kind != node.Kind || check.Nodes[0].Value != value)
                            throw new InvalidDataException();
                    }
                    catch (InvalidDataException)
                    {
                        throw new InvalidDataException($"Поле «{node.Key}» ожидает {node.Kind}. Введено «{value}».");
                    }
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(check); }
            foreach (var (index, value) in changes) reader.Nodes[index].Value = value;
            changes.Clear();
        }

        public IEnumerable<AuthoringRow> Rows(int section, int owner)
        {
            var nodes = reader.Nodes;
            bool array = nodes[section].Kind == Kind.Array;
            var (id, name, strings) = Shared && array ? nodes[section].Key switch
            {
                "m_pNpcData" => ("m_iNpcNumber", "m_iNpcName", "m_pNpcStringData"),
                "m_pNanoData" => ("m_iNanoNumber", "m_iNanoName", "m_pNanoStringData"),
                "m_pNanoTuneData" => ("m_iTuneNumber", "m_iTuneName", "m_pNanoTuneStringData"),
                "m_pMissionData" => ("m_iHTaskID", "m_iHMissionName", "m_pMissionStringData"),
                "m_pItemData" => ("m_iItemNumber", "m_iItemName", "m_pItemStringData"),
                "m_pSkillData" => ("m_iSkillNumber", "m_iSkillNumber", "m_pSkillStringData"),
                _ => default
            } : default;
            int labels = strings == null ? -1 : reader.Child(owner, strings);
            var names = labels < 0 ? Array.Empty<int>() : reader.Children(labels).ToArray();
            int ordinal = 0;
            var search = new StringBuilder();
            var rows = reader.Children(section);
            if (Shared && section == 0) rows = rows.OrderBy(i => nodes[i].Key == "_ffone");
            foreach (int row in rows)
            {
                var node = nodes[row];
                string title = array ? $"[{ordinal}]" : node.Key;
                string text = null;
                search.Clear();
                if (Shared && section == 0 && SectionTitle(node.Key) is string label)
                    title = label + "   ·   " + node.Key;
                if (node.Kind == Kind.Object)
                {
                    if (array && !Shared)
                    {
                        // Category or gender often precede the actual row label.
                        text = Field(row, "label") ?? Field(row, "displayName") ?? Field(row, "name") ?? Field(row, "title");
                        string localId = Field(row, "id") ?? Field(row, "uid");
                        if (!string.IsNullOrEmpty(localId))
                        {
                            search.Append(title).Append(' ');
                            title = localId;
                        }
                    }
                    if (id != null && Field(row, id) is string number)
                    {
                        search.Append(title).Append(' ');
                        title = number;
                        if (int.TryParse(Field(row, name), out int key) && key >= 0 && key < names.Length)
                        {
                            text = Field(names[key], "m_strName") ?? Field(names[key], "m_pstrNameString");
                            search.Append(text).Append(' ');
                        }
                    }
                    // Skip child arrays here. They are searchable when opened as a table.
                    foreach (int child in reader.Children(row))
                    {
                        var field = nodes[child];
                        search.Append(field.Key).Append(' ');
                        if (field.Kind is Kind.Array or Kind.Object) continue;
                        string value = Value(child);
                        search.Append(value).Append(' ');
                        if (array && field.Kind == Kind.String && !string.IsNullOrWhiteSpace(value)) text ??= value;
                    }
                }
                else if (node.Kind != Kind.Array)
                {
                    text = node.Kind == Kind.Null ? "null" : Value(row);
                    search.Append(text);
                }
                if (!string.IsNullOrWhiteSpace(text))
                {
                    string summary = text.Replace('\r', ' ').Replace('\n', ' ');
                    title += "   " + (summary.Length > 96 ? summary[..96] + "…" : summary);
                }
                yield return new AuthoringRow(title, new JValue(row), search.ToString());
                ordinal++;
            }
        }
    }
}
