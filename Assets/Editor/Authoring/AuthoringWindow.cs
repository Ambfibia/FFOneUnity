using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed class AuthoringRow
    {
        public string Title { get; private set; }
        public string Search { get; private set; }
        public readonly JToken Value;

        public AuthoringRow(string title, JToken value, string search = "")
        {
            Value = value;
            Update(title, search);
        }

        internal void Update(string title, string search)
        {
            Title = title;
            Search = search;
        }
    }

    internal abstract class AuthoringWindow : EditorWindow
    {
        const string Folder = "Assets/Editor/Authoring/";
        readonly List<AuthoringRow> filtered = new();
        AuthoringRow[] all;
        VisualElement body, toolbar;
        Label caption, count, status;
        Button save;
        TextField search;
        ListView list;
        ScrollView scroll;
        TwoPaneSplitView panes;
        VisualElement view;
        bool collapsed;
        bool catalogMode;
        string pendingQuery;
        protected AuthoringStore Store { get; private set; }
        protected AuthoringRow Selected { get; private set; }

        protected abstract void LoadData();
        protected abstract IEnumerable<AuthoringRow> Rows();
        protected abstract void DrawRow(VisualElement body, AuthoringRow row);
        protected virtual void BuildToolbar(VisualElement toolbar) { }
        protected virtual void AddActions(GenericMenu menu) { }
        protected virtual VisualElement CreateItem() => MakeLabel();
        protected virtual void BindItem(VisualElement element, AuthoringRow row) =>
            ((Label)element).text = element.tooltip = row.Title;
        protected virtual void ValidateData() { }
        protected virtual void SaveData() => Store.Save();
        protected virtual string SavedMessage => "Сохранено. Для обновления игровых таблиц перезапустите локальный сервер и Play Mode.";
        internal static T OpenEditor<T>(string title) where T : EditorWindow
        {
            // InspectorWindow is internal. Let Unity choose a dock and preserve manually arranged tabs.
            var inspector = typeof(EditorWindow).Assembly.GetType("UnityEditor.InspectorWindow");
            return GetWindow<T>(title, true, inspector ?? typeof(SceneView), typeof(SceneView));
        }

        protected void OnFocus()
        {
            if (Store == null || toolbar == null || !Store.ChangedOnDisk()) return;
            if (hasUnsavedChanges) Status("Таблицы менялись в другом окне. Проверьте изменения перед сохранением.");
            else Reload();
        }
        protected virtual bool Matches(AuthoringRow row, string query) =>
            Contains(row.Title, query) || Contains(row.Search, query);

        static bool Contains(string value, string query) =>
            value?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        public void CreateGUI()
        {
            minSize = new Vector2(320, 360);
            if (toolbar != null && rootVisualElement.Contains(toolbar)) return;
            rootVisualElement.Clear();
            AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Folder + "AuthoringWindow.uxml").CloneTree(rootVisualElement);
            view = rootVisualElement.Q(className: "author");
            view.Q<Label>(className: "author-title").text = titleContent.text;
            panes = view.Q<TwoPaneSplitView>();
            var toggle = view.Q<Button>(className: "author-toggle");
            collapsed = false;
            toggle.clicked += ToggleList;
            view.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                bool compact = evt.newRect.width < 710;
                view.EnableInClassList("author-narrow", evt.newRect.width < 480);
                if (view.ClassListContains("author-compact") == compact) return;
                view.EnableInClassList("author-compact", compact);
                if (collapsed) ToggleList();
                panes.orientation = compact ? TwoPaneSplitViewOrientation.Vertical : TwoPaneSplitViewOrientation.Horizontal;
                SizeIndex();
            });
            panes.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (catalogMode && evt.oldRect.height != evt.newRect.height) SizeIndex();
            });
            toolbar = view.Q(className: "author-tools");
            status = view.Q<Label>(className: "author-status");
            count = view.Q<Label>(className: "author-count");
            caption = view.Q<Label>(className: "author-caption");
            scroll = view.Q<ScrollView>(className: "author-scroll");
            body = view.Q(className: "author-body");
            list = view.Q<ListView>();
            list.makeItem = CreateItem;
            list.bindItem = (item, index) => BindItem(item, filtered[index]);
            list.itemsSource = filtered;
            list.selectionChanged += rows => Run(() => Select(rows.OfType<AuthoringRow>().FirstOrDefault()));
            search = view.Q<TextField>();
            search.RegisterValueChangedCallback(_ => Run(() => Filter(Selected?.Value)));
            save = view.Q<Button>(className: "author-save");
            save.clicked += () => Run(SaveChanges);
            var more = view.Q<Button>(className: "author-more");
            more.clicked += () =>
            {
                var menu = new GenericMenu();
                AddActions(menu);
                if (menu.GetItemCount() > 0) menu.AddSeparator("");
                menu.AddItem(new GUIContent(hasUnsavedChanges ? "Отменить правки и перечитать данные…" : "Перечитать данные"),
                    false, ConfirmReload);
                menu.DropDown(more.worldBound);
            };
            void ConfirmReload()
            {
                if (!hasUnsavedChanges || EditorUtility.DisplayDialog(titleContent.text,
                    "Отменить все несохранённые изменения в этом окне?", "Перечитать", "Отмена"))
                    Reload();
            }
            view.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (!hasUnsavedChanges || !evt.actionKey || evt.keyCode != KeyCode.S) return;
                evt.StopPropagation();
                Run(SaveChanges);
            }, TrickleDown.TrickleDown);
            saveChangesMessage = "Сохранить изменения в окне «" + titleContent.text + "»?";
            Reload();
        }

        void ToggleList()
        {
            collapsed = !collapsed;
            view.EnableInClassList("author-expanded", collapsed);
            if (collapsed) panes.CollapseChild(0);
            else panes.UnCollapse();
            view.Q<Button>(className: "author-toggle").text = collapsed ? "К списку" : "Скрыть список";
        }

        protected void ShowCatalog(bool enabled)
        {
            if (collapsed) ToggleList();
            catalogMode = enabled;
            view.EnableInClassList("author-gallery", enabled);
            list.fixedItemHeight = enabled ? 62 : 26;
            SizeIndex();
        }

        void SizeIndex()
        {
            bool vertical = panes.orientation == TwoPaneSplitViewOrientation.Vertical;
            float height = panes.contentRect.height;
            float catalogHeight = height > 0 ? Mathf.Clamp(height - 186, 128, height * .74f) : 360;
            panes.fixedPaneInitialDimension = vertical ? (catalogMode ? catalogHeight : 174) : 316;
        }

        protected void RefreshSelectedItem()
        {
            if (list.selectedIndex >= 0) list.RefreshItem(list.selectedIndex);
        }

        static VisualElement MakeLabel()
        {
            var label = new Label { enableRichText = false };
            label.AddToClassList("ff-admin-map-place");
            label.AddToClassList("author-item");
            return label;
        }

        protected void Reload()
        {
            DiscardChanges();
            save.AddToClassList("author-hidden");
            Selected = null;
            all = null;
            toolbar.Clear();
            body.Clear();
            filtered.Clear();
            list.SetSelectionWithoutNotify(Array.Empty<int>());
            list.RefreshItems();
            Store = new AuthoringStore();
            Status("");
            Run(() =>
            {
                LoadData();
                BuildToolbar(toolbar);
                if (pendingQuery != null) search.SetValueWithoutNotify(pendingQuery);
                pendingQuery = null;
                RefreshRows();
            });
        }

        public override void SaveChanges()
        {
            if (!hasUnsavedChanges) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Перед сохранением остановите Play Mode.");
            ValidateData();
            try
            {
                EditorUtility.DisplayProgressBar(titleContent.text, "Проверка и сохранение данных…", .5f);
                SaveData();
                base.SaveChanges();
                save.AddToClassList("author-hidden");
                RefreshRows();
                Status(SavedMessage);
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        protected void Changed() => Changed(true);

        protected void Changed(bool modified)
        {
            hasUnsavedChanges = modified;
            save.EnableInClassList("author-hidden", !modified);
            Status(modified ? "Есть несохранённые изменения." : "");
        }

        protected void Search(string query)
        {
            if (search == null) { pendingQuery = query; return; }
            search.SetValueWithoutNotify(query);
            Filter(Selected?.Value);
        }

        protected void RefreshRows(JToken select = null, string query = null)
        {
            if (select != null || query != null) search.SetValueWithoutNotify(query ?? "");
            all = Rows().ToArray();
            Filter(select ?? Selected?.Value);
        }

        void Filter(JToken preferred)
        {
            if (all == null) return;
            string query = search.value?.Trim() ?? "";
            filtered.Clear();
            foreach (var row in all)
                if (query.Length == 0 || Matches(row, query)) filtered.Add(row);
            count.text = $"Записей   {filtered.Count:N0} / {all.Length:N0}";
            int index = Math.Max(0, filtered.FindIndex(row => preferred is JValue
                ? preferred.Equals(row.Value) : ReferenceEquals(row.Value, preferred)));
            list.SetSelectionWithoutNotify(Array.Empty<int>());
            list.RefreshItems();
            if (filtered.Count != 0)
            {
                list.SetSelectionWithoutNotify(new[] { index });
                list.ScrollToItem(index);
            }
            Select(filtered.Count == 0 ? null : filtered[index]);
        }

        void Select(AuthoringRow row)
        {
            if (!ReferenceEquals(row?.Value, Selected?.Value))
            {
                scroll.scrollOffset = Vector2.zero;
                body.Clear();
            }
            Selected = row;
            Redraw();
        }

        protected void Redraw()
        {
            caption.text = Selected?.Title ?? "Нет записей";
            var expanded = body.Query<Foldout>().ToList().Select(f => (f.text, f.value)).ToArray();
            body.Clear();
            if (Selected != null) DrawRow(body, Selected);
            int i = 0;
            body.Query<Foldout>().ForEach(f =>
            {
                if (i < expanded.Length && f.text == expanded[i].text) f.SetValueWithoutNotify(expanded[i].value);
                ++i;
            });
        }

        protected void UpdateSelectedRow(AuthoringRow row)
        {
            if (Selected == null || !ReferenceEquals(Selected.Value, row.Value)) return;
            int index = filtered.IndexOf(Selected);
            if (index < 0) return;
            Selected.Update(row.Title, row.Search);
            caption.text = row.Title;
            list.RefreshItem(index);
        }

        protected void Status(string message)
        {
            status.EnableInClassList("error", false);
            status.text = status.tooltip = message;
        }

        void Run(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Status(ex.Message);
                status.EnableInClassList("error", true);
                if (ex is not (IOException or ArgumentException or InvalidOperationException))
                    Debug.LogException(ex);
            }
        }

        internal static Button GameButton(string text, bool choice = false)
        {
            var button = new Button { text = text, enableRichText = false };
            button.AddToClassList("ff-button");
            button.AddToClassList(choice ? "ff-admin-switch" : "ff-button--primary");
            if (choice) button.AddToClassList("author-choice");
            return button;
        }

        protected Button ActionButton(string text, Action action)
        {
            var button = GameButton(text);
            button.clicked += () => Run(action);
            return button;
        }

        protected Foldout Group(VisualElement parent, string title, bool open = false)
        {
            var foldout = new Foldout { text = title, value = open };
            parent.Add(foldout);
            return foldout;
        }

        protected void Fields(VisualElement parent, JObject obj, params string[] skipKeys)
        {
            foreach (var property in obj.Properties())
                if (!skipKeys.Contains(property.Name)) Field(parent, property.Name, property.Value);
        }

        protected void Field(VisualElement parent, string label, JToken value)
        {
            if (value is JObject obj) { Fields(Group(parent, label), obj); return; }
            if (value is JArray array)
            {
                var group = Group(parent, label + "  ·  " + array.Count);
                for (int i = 0; i < array.Count; ++i) Field(group, $"[{i}]", array[i]);
                return;
            }
            void Bind<T>(BaseField<T> input, T initial)
            {
                input.SetValueWithoutNotify(initial);
                input.tooltip = value.Path;
                input.RegisterValueChangedCallback(evt =>
                {
                    if (evt.newValue is double number && !double.IsFinite(number))
                    {
                        input.SetValueWithoutNotify(evt.previousValue);
                        Status("Введите конечное число.");
                        return;
                    }
                    ((JValue)value).Value = evt.newValue;
                    Changed();
                });
                parent.Add(input);
            }
            if (value?.Type == JTokenType.Integer && !(value.Parent is JProperty p && p.Name.StartsWith("m_f", StringComparison.Ordinal)))
                Bind(new LongField(label), (long)value);
            else if (value?.Type is JTokenType.Float or JTokenType.Integer) Bind(new DoubleField(label), (double)value);
            else if (value?.Type == JTokenType.Boolean) Bind(new Toggle(label), (bool)value);
            else if (value?.Type == JTokenType.String) Bind(new TextField(label) { multiline = true }, (string)value);
            else parent.Add(new Label(label + "  —"));
        }

        protected void Choice(VisualElement parent, string label, JToken value, IEnumerable<KeyValuePair<int, string>> options)
        {
            var line = new VisualElement();
            line.AddToClassList("author-row");
            var caption = new Label(label);
            caption.AddToClassList("author-choice-label");
            line.Add(caption);
            int id = (int)value;
            var button = GameButton($"{id}   {options.FirstOrDefault(x => x.Key == id).Value}", choice: true);
            button.tooltip = value.Path;
            button.clicked += () => Pick(button, options, chosen => Run(() =>
            {
                if (id == chosen) return;
                ((JValue)value).Value = chosen;
                Changed();
                Redraw();
            }));
            line.Add(button);
            parent.Add(line);
        }

        internal static void Pick(VisualElement anchor, IEnumerable<KeyValuePair<int, string>> options, Action<int> chosen)
        {
            UnityEditor.PopupWindow.Show(anchor.worldBound, new ChoicePopup(options, chosen));
        }

        sealed class ChoicePopup : PopupWindowContent
        {
            readonly KeyValuePair<int, string>[] options;
            readonly Action<int> choose;
            public ChoicePopup(IEnumerable<KeyValuePair<int, string>> options, Action<int> choose)
            {
                this.options = options.ToArray();
                this.choose = choose;
            }

            public override Vector2 GetWindowSize() => new(415, 346);
            public override void OnGUI(Rect rect) { }
            public override void OnOpen()
            {
                var root = editorWindow.rootVisualElement;
                AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Folder + "ChoicePopup.uxml").CloneTree(root);
                var input = root.Q<TextField>();
                var results = root.Q<ListView>();
                var found = new List<KeyValuePair<int, string>>();
                results.makeItem = MakeLabel;
                results.bindItem = (item, i) => ((Label)item).text = item.tooltip = $"{found[i].Key}   {found[i].Value}";
                results.itemsSource = found;
                void FilterResults(string query)
                {
                    found.Clear();
                    found.AddRange(options.Where(pair => Contains(pair.Key.ToString(), query) || Contains(pair.Value, query))
                        .OrderByDescending(pair => pair.Key.ToString() == query));
                    results.SetSelectionWithoutNotify(Array.Empty<int>());
                    results.RefreshItems();
                    if (found.Count > 0) results.ScrollToItem(0);
                }
                void Confirm(int index)
                {
                    if (index < 0 || index >= found.Count) return;
                    int id = found[index].Key;
                    editorWindow.Close();
                    choose(id);
                }
                FilterResults("");
                input.RegisterValueChangedCallback(evt => FilterResults(evt.newValue.Trim()));
                input.RegisterCallback<KeyDownEvent>(evt =>
                {
                    if (evt.keyCode == KeyCode.Return) Confirm(0);
                });
                results.selectionChanged += _ => Confirm(results.selectedIndex);
                input.schedule.Execute(input.Focus);
            }
        }
    }
}
