using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed partial class TextWindow : EditorWindow
    {
        const string Folder = "Assets/Editor/Authoring/";
        const string Hidden = "text-hidden";
        const string Shortcuts = "Enter — следующая строка    ·    Shift+Enter — перенос    ·    Ctrl / Shift — выделение    ·    F12 — перевод";
        readonly List<string> visible = new();
        AuthoringStore store;
        JObject english, russian;
        TextTable table;
        TextContext context;
        LocalizationPatch preview;
        VisualElement view, popup, create, previewBar;
        TextField search, needle, newKey;
        DropdownField mode, filter;
        Toggle replace, auto;
        Button save, accept, enHeader, ruHeader;
        Label count, status, empty;
        ListView list;
        bool? sortRussian;
        bool descending;
        string found;
        int displayedRevision;

        [MenuItem("FFOne/Тексты EN-RU", false, 1)]
        static void Open() => OpenWindow();

        static TextWindow OpenWindow() => GetWindow<TextWindow>("Тексты EN / RU", true, typeof(SceneView));

        internal static void OpenKey(string key)
        {
            var window = OpenWindow();
            window.rootVisualElement.schedule.Execute(() =>
            {
                if (!window || window.table == null) return;
                window.Run(() => window.ShowKey(key));
            });
        }

        void CreateGUI()
        {
            minSize = new Vector2(400, 390);
            var root = rootVisualElement;
            if (view != null && root.Contains(view)) return;
            root.Clear();
            AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Folder + "TextWindow.uxml").CloneTree(root);
            view = root.Q(className: "texts");
            count = view.Q<Label>(className: "author-count");
            status = view.Q<Label>(className: "author-status");
            empty = view.Q<Label>(className: "text-empty");
            search = view.Q<TextField>(className: "author-search");
            mode = Options("text-mode", "Текст", "НПС", "Квест");
            filter = Options("text-filter", "Расслабленный", "Строгий");
            replace = view.Q<Toggle>(className: "text-replace");
            auto = view.Q<Toggle>(className: "text-auto");
            search.RegisterValueChangedCallback(_ => Run(Filter));
            Bind("text-clear", () => { search.value = ""; search.Focus(); });
            popup = view.Q(className: "text-popup");
            needle = popup.Q<TextField>();
            needle.RegisterValueChangedCallback(_ => found = null);
            Bind("text-find", ShowFind);
            Bind("text-next", FindNext);
            Bind("text-close", () => popup.AddToClassList(Hidden));
            create = view.Q(className: "text-create");
            newKey = create.Q<TextField>();
            Bind("text-add", AddKey);
            Bind("text-dismiss", () => create.AddToClassList(Hidden));
            previewBar = view.Q(className: "text-preview");
            accept = Bind("text-accept", Accept);
            Bind("text-cancel", () => ShowPreview(null));
            save = Bind("author-save", SaveChanges);
            Bind("author-more", More);
            Bind("text-icon", () => Sort(null));
            enHeader = Bind("text-en", () => Sort(false));
            ruHeader = Bind("text-ru", () => Sort(true));
            list = view.Q<ListView>();
            InitTable();
            view.RegisterCallback<KeyDownEvent>(KeyDown, TrickleDown.TrickleDown);
            saveChangesMessage = "Сохранить изменения переводов в проекте и отдельном файле?";
            Run(Reload);
        }

        Button Bind(string role, Action action)
        {
            var button = view.Q<Button>(className: role);
            button.clicked += () => Run(action);
            return button;
        }

        DropdownField Options(string role, params string[] choices)
        {
            var field = view.Q<DropdownField>(className: role);
            field.choices = choices.ToList();
            field.index = 0;
            field.RegisterValueChangedCallback(_ => Run(Filter));
            return field;
        }

        void Run(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Status(ex.Message, true);
                if (ex is not (IOException or InvalidDataException or ArgumentException or InvalidOperationException))
                    Debug.LogException(ex);
            }
        }

        void Status(string text, bool error = false)
        {
            status.text = status.tooltip = text;
            status.EnableInClassList("error", error);
        }

        void OnFocus()
        {
            if (store == null || !store.ChangedOnDisk()) return;
            if (hasUnsavedChanges || preview != null) Status("Файлы изменились в другом окне. Проверьте правки.", true);
            else Run(Reload);
        }

        void OnDisable()
        {
            CancelRequest();
            reveal?.Pause();
            if (pending != null && hasUnsavedChanges) Run(() => Commit());
        }

        public override void DiscardChanges()
        {
            pending = null;
            base.DiscardChanges();
        }

        void Reload()
        {
            CancelRequest();
            var next = new AuthoringStore();
            var en = next.Language("en");
            var ru = next.Language("ru");
            var index = new TextContext(en, ru);
            store = next;
            english = en;
            russian = ru;
            context = index;
            table = new TextTable(en, ru);
            DiscardChanges();
            ShowPreview(null);
        }

        public override void SaveChanges()
        {
            Commit(false);
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Перед сохранением остановите Play Mode.");
            table.Validate();
            try
            {
                if (!auto.value) EditorUtility.DisplayProgressBar(titleContent.text, "Сохранение переводов…", .5f);
                store.SaveTranslations();
                table.MarkSaved();
                base.SaveChanges();
                Status("Сохранено в проекте и " + AuthoringStore.TranslationFile);
            }
            finally { if (!auto.value) EditorUtility.ClearProgressBar(); }
        }

        internal static void ValidatePair(string key, string en, string ru) => LocalizationPatch.ValidatePair(key, en, ru);

        void Filter()
        {
            if (table == null) return;
            Commit();
            CancelRequest();
            if (EditingTable()) list.Focus();
            if (found != null || !hasUnsavedChanges && preview == null) Status(Shortcuts);
            found = null;
            ClearSelection();
            search.textEdition.placeholder = mode.index switch
            {
                1 => "ID или имя НПС на английском или русском",
                2 => "ID или название квеста на английском или русском",
                _ => "Поиск по тексту EN / RU"
            };
            Rebuild();
            if (visible.Count > 0) list.ScrollToItem(0);
        }

        string Value(string key, bool ru) => preview == null ? table.Get(key, ru) : preview.Lookup(key, ru ? "ru" : "en");

        bool Matches(string value, string query) => TextTable.Matches(value, query, filter.index == 1);

        void Rebuild()
        {
            string query = search.value.Trim();
            visible.Clear();
            IEnumerable<string> keys = preview?.Keys ?? table.Keys;
            if (mode.index != 0)
            {
                var related = context.Search(mode.index == 2, query, name => Matches(name, query));
                keys = keys.Where(related.Contains);
            }
            else if (query.Length > 0)
            {
                // A full key from a linked authoring window opens exactly one row.
                bool exactKey = english[query] != null || russian[query] != null;
                keys = keys.Where(key => exactKey ? key == query :
                    Matches(Value(key, false), query) || Matches(Value(key, true), query));
            }
            visible.AddRange(keys);
            if (sortRussian.HasValue) table.Sort(visible, sortRussian.Value, descending, preview);
            if (selected.Count > 0) selected.IntersectWith(visible);
            displayedRevision = table.Revision;
            list.EnableInClassList(Hidden, visible.Count == 0);
            empty.EnableInClassList(Hidden, visible.Count != 0);
            list.RefreshItems();
            UpdateCount();
        }

        void RefreshAfterEdit()
        {
            if (!this || table == null || table.Revision == displayedRevision || pending != null) return;
            if (!sortRussian.HasValue && search.value.Length == 0) return;
            // Keep the active editor and the destinations of a pending paste in place.
            if (EditingTable() ||
                selected.Any(key => string.IsNullOrEmpty(Value(key, selectedRussian)))) return;
            Run(Rebuild);
        }

        bool EditingTable() => view.focusController?.focusedElement is VisualElement focused &&
            (focused == list || list.Contains(focused));

        void Sort(bool? ru)
        {
            Commit();
            descending = sortRussian == ru && !descending;
            sortRussian = ru;
            void Header(Button button, bool russian, string label)
            {
                button.text = label + (ru == russian ? descending ? "   ↓" : "   ↑" : "");
                button.EnableInClassList("sorted", ru == russian);
            }
            Header(enHeader, false, "Текст на английском");
            Header(ruHeader, true, "Текст на русском");
            Filter();
        }

        void ShowFind()
        {
            popup.RemoveFromClassList(Hidden);
            needle.Focus();
            needle.SelectAll();
        }

        void FindNext()
        {
            Commit();
            string query = needle.value.Trim();
            if (query.Length == 0) { ShowFind(); return; }
            int start = visible.IndexOf(found);
            for (int i = 1; i <= visible.Count; ++i)
            {
                string key = visible[(start + i) % visible.Count];
                bool ru = !Matches(Value(key, false), query);
                if (ru && !Matches(Value(key, true), query)) continue;
                found = key;
                bool editing = EditingTable();
                if (!editing) Select(key, ru);
                Reveal(key, ru, editing);
                Status(key);
                return;
            }
            Status("В текущей выборке совпадений нет.");
        }

        void More()
        {
            var menu = new GenericMenu();
            if (preview == null)
            {
                menu.AddItem(new GUIContent("Новый ключ…"), false, () => CreateKey(""));
                menu.AddItem(new GUIContent("Импорт правок из игры…"), false, () => Run(() =>
                {
                    string path = EditorUtility.OpenFilePanel("Правки переводов из игры", Path.GetFullPath("ToSer"), "json");
                    if (!string.IsNullOrEmpty(path)) PreviewFile(path);
                }));
                menu.AddSeparator("");
            }
            menu.AddItem(new GUIContent("Перечитать данные"), false, () =>
            {
                if (!hasUnsavedChanges || EditorUtility.DisplayDialog(titleContent.text,
                    "Отменить все несохранённые изменения в этом окне?", "Перечитать", "Отмена")) Run(Reload);
            });
            menu.ShowAsContext();
        }

        void CreateKey(string key)
        {
            create.RemoveFromClassList(Hidden);
            newKey.value = key;
            newKey.Focus();
        }

        void AddKey()
        {
            Commit();
            string key = newKey.value.Trim();
            int revision = table.Revision;
            table.Add(key);
            if (revision != table.Revision) context = new TextContext(english, russian);
            hasUnsavedChanges = table.Dirty;
            ShowKey(key);
        }

        void ShowKey(string key)
        {
            mode.SetValueWithoutNotify(mode.choices[0]);
            search.SetValueWithoutNotify(key);
            ShowPreview(null, false);
            if (english[key] == null && russian[key] == null)
            {
                CreateKey(key);
                Status("Для этого ключа ещё нет перевода. Нажмите «+ Ключ».");
            }
            else Reveal(key, false, true);
        }

        internal void PreviewFile(string path)
        {
            Commit();
            var patch = new LocalizationPatch(path, (key, language) => (string)(language == "ru" ? russian : english)[key]);
            if (!patch.Keys.Any()) { Status("Новых правок нет."); return; }
            ShowPreview(patch);
            Status("Предпросмотр. Под исходным текстом показаны правки из игры.");
        }

        void ShowPreview(LocalizationPatch patch, bool reset = true)
        {
            preview = patch;
            create.AddToClassList(Hidden);
            previewBar.EnableInClassList(Hidden, patch == null);
            save.SetEnabled(patch == null);
            replace.SetEnabled(patch == null);
            auto.SetEnabled(patch == null);
            if (patch != null) accept.text = $"Принять правки ({patch.Keys.Count()})";
            if (reset)
            {
                mode.SetValueWithoutNotify(mode.choices[0]);
                search.SetValueWithoutNotify("");
            }
            Filter();
            Status(hasUnsavedChanges ? "Есть несохранённые изменения." : Shortcuts);
        }

        void Accept()
        {
            var keys = preview.Keys.ToArray();
            foreach (bool ru in new[] { false, true })
                table.Apply(keys, ru, keys.Select(key => Value(key, ru)).ToArray(), false);
            hasUnsavedChanges = table.Dirty;
            ShowKey(visible.FirstOrDefault() ?? keys[0]);
            if (auto.value) SaveChanges();
            else Status("Правки приняты в черновик. Для записи в проект нажмите «Сохранить».");
        }
    }
}
