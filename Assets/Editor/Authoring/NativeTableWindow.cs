using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using UnityEngine.UIElements;
using Kind = FFOne.Content.NativeDataDocument.ValueKind;

namespace FFOne.Editor
{
    internal sealed class NativeTableWindow : AuthoringWindow
    {
        const string Root = "Assets/Data/Tables/";
        [SerializeField] string path = AuthoringStore.XdtAsset;
        readonly Stack<(int section, int owner, string title, JToken selected, string query)> history = new();
        NativeTable table;
        int section, owner, revision;
        string breadcrumb;
        Button back;
        Label location;
        TextField search;

        [MenuItem("FFOne/Таблицы", false, 9)]
        static void Open() => OpenEditor<NativeTableWindow>("Таблицы");

        [OnOpenAsset]
        static bool OpenAsset(EntityId instanceId, int line)
        {
            string assetPath = AssetDatabase.GetAssetPath(instanceId);
            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith(Root, StringComparison.Ordinal) ||
                AssetDatabase.GetMainAssetTypeAtPath(assetPath) != typeof(NativeDataDocument)) return false;
            OpenDocument(assetPath);
            return true;
        }

        internal static void OpenDocument(string assetPath)
        {
            var window = OpenEditor<NativeTableWindow>("Таблицы");
            window.SwitchDocument(assetPath);
        }

        internal void SwitchDocument(string next)
        {
            if (next == path && table != null) return;
            if (hasUnsavedChanges && !EditorUtility.DisplayDialog("Таблицы",
                "Открыть другой документ и отменить несохранённые изменения?", "Отменить правки", "Остаться")) return;
            path = next;
            search?.SetValueWithoutNotify("");
            Reload();
        }

        protected override void LoadData()
        {
            history.Clear();
            section = 0;
            owner = -1;
            breadcrumb = "";
            table = null;
            if (string.IsNullOrEmpty(path)) return;
            var document = AssetDatabase.LoadAssetAtPath<NativeDataDocument>(path);
            if (!document || document.Nodes.Length == 0)
            {
                Status("Нет данных в " + path);
                path = null;
                return;
            }
            table = new NativeTable(document);
            revision = EditorUtility.GetDirtyCount(document);
            breadcrumb = table.Shared ? "XDT" : document.Identity;
        }

        protected override void BuildToolbar(VisualElement toolbar)
        {
            search = rootVisualElement.Q<TextField>(className: "author-search");
            if (table == null)
            {
                search.textEdition.placeholder = "Путь или имя документа";
                toolbar.Add(ActionButton("Открыть XDT", () => SwitchDocument(AuthoringStore.XdtAsset)));
                return;
            }
            search.textEdition.placeholder = "Имя, #ID, поле или значение";
            AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/NativeTableToolbar.uxml").CloneTree(toolbar);
            toolbar.Q<Button>(className: "table-library").clicked += () => SwitchDocument(null);
            toolbar.Q<Button>(className: "table-project").clicked += () => Selection.activeObject = table.Document;
            back = toolbar.Q<Button>(className: "table-back");
            back.clicked += Back;
            location = toolbar.Q<Label>(className: "table-location");
            ShowLocation();
            if (table.Shared) Status("XDT · Только чтение. В строках NPC и квестов есть переход в редактор.");
        }

        void ShowLocation()
        {
            back.SetEnabled(history.Count != 0);
            location.text = location.tooltip = breadcrumb;
        }

        void Enter(int index, string label)
        {
            history.Push((section, owner, breadcrumb, Selected.Value, search.value));
            owner = (int)Selected.Value;
            section = index;
            breadcrumb += "  /  " + label;
            ShowLocation();
            RefreshRows(query: "");
        }

        void Back()
        {
            var previous = history.Pop();
            (section, owner, breadcrumb) = (previous.section, previous.owner, previous.title);
            ShowLocation();
            RefreshRows(previous.selected, previous.query);
        }

        static IEnumerable<AuthoringRow> Documents()
        {
            // Find paths only. Most of the library consists of per-model and map documents.
            var paths = AssetDatabase.FindAssets("t:NativeDataDocument", new[] { Root.TrimEnd('/') })
                .Select(AssetDatabase.GUIDToAssetPath)
                .OrderBy(p => p.StartsWith(Root + "data/", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(p => p, StringComparer.Ordinal);
            foreach (string file in paths)
                yield return new AuthoringRow(file[Root.Length..^6], new JValue(file));
        }

        protected override IEnumerable<AuthoringRow> Rows() =>
            table == null ? Documents() : table.Rows(section, owner);

        protected override bool Matches(AuthoringRow row, string query)
        {
            if (table != null && query.StartsWith("#", StringComparison.Ordinal) && query.Length > 1)
            {
                string id = query[1..];
                return row.Title == id || row.Title.StartsWith(id + " ", StringComparison.Ordinal)
                    || row.Title.StartsWith($"[{id}]", StringComparison.Ordinal);
            }
            return base.Matches(row, query);
        }

        protected override void DrawRow(VisualElement body, AuthoringRow row)
        {
            if (table == null)
            {
                string file = (string)row.Value;
                body.Add(ActionButton("Открыть таблицу", () => SwitchDocument(file)));
                body.Add(ActionButton("Выделить в Project", () => Selection.activeObject = AssetDatabase.LoadMainAssetAtPath(file)));
                return;
            }
            int index = (int)row.Value;
            var document = table.Document;
            var node = document.Nodes[index];
            if (node.Kind != Kind.Object || document.Children(index).Take(129).Count() > 128)
            {
                DrawField(body, index, string.IsNullOrEmpty(node.Key) ? row.Title : node.Key);
                return;
            }
            if (table.Shared)
            {
                if (int.TryParse(table.Field(index, "m_iNpcNumber"), out int npc) && npc > 0)
                    body.Add(ActionButton("Открыть NPC", () => NpcWindow.OpenNpc(npc)));
                if (int.TryParse(table.Field(index, "m_iHTaskID"), out int task) && task > 0)
                    body.Add(ActionButton("Открыть квест", () => QuestWindow.OpenTask(task)));
            }
            foreach (int child in document.Children(index))
                DrawField(body, child, document.Nodes[child].Key);
        }

        void DrawField(VisualElement body, int index, string label)
        {
            var node = table.Document.Nodes[index];
            if (node.Kind is Kind.Array or Kind.Object)
            {
                int count = table.Document.Children(index).Count();
                var button = ActionButton($"{label}   ·   {count:N0}", () => Enter(index, label));
                button.SetEnabled(count != 0);
                body.Add(button);
                return;
            }
            string value = table.Value(index);
            if (node.Kind == Kind.Boolean)
            {
                var toggle = new Toggle(label) { value = value == "true" };
                toggle.SetEnabled(!table.Shared);
                toggle.RegisterValueChangedCallback(evt => Edit(index, evt.newValue ? "true" : "false"));
                body.Add(toggle);
                return;
            }
            var input = new TextField(label)
            {
                multiline = node.Kind == Kind.String,
                isReadOnly = table.Shared || node.Kind == Kind.Null,
                tooltip = label + "  ·  " + node.Kind,
                value = node.Kind == Kind.Null ? "null" : value
            };
            input.AddToClassList("table-field");
            input.EnableInClassList("table-readonly", input.isReadOnly);
            input.RegisterValueChangedCallback(evt => Edit(index, evt.newValue));
            body.Add(input);
        }

        void Edit(int index, string value)
        {
            table.Edit(index, value);
            Changed(table.Modified);
        }

        protected override string SavedMessage => "Документ Unity сохранён. Отменить правку можно через Undo.";

        protected override void SaveData()
        {
            var document = table.Document;
            if (!document || EditorUtility.GetDirtyCount(document) != revision)
                throw new IOException("Документ изменён в другом окне. Перечитайте данные.");
            Undo.RecordObject(document, "Изменить таблицу");
            table.Apply();
            EditorUtility.SetDirty(document);
            AssetDatabase.SaveAssetIfDirty(document);
            revision = EditorUtility.GetDirtyCount(document);
        }

        void OnEnable() => Undo.undoRedoPerformed += AfterUndo;
        void OnDisable() => Undo.undoRedoPerformed -= AfterUndo;

        void AfterUndo()
        {
            if (table == null || !table.Document || revision == EditorUtility.GetDirtyCount(table.Document)) return;
            if (!hasUnsavedChanges) Reload();
            else Status("Документ изменён. Перечитайте данные перед сохранением.");
        }
    }
}
