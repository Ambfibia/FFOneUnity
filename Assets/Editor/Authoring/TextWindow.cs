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
    internal sealed class TextWindow : AuthoringWindow
    {
        JObject english, russian;
        readonly HashSet<string> edited = new();
        readonly Dictionary<string, (string en, string ru)> imported = new();
        LocalizationPatch preview;
        TextField newKey;

        [MenuItem("FFOne/Тексты EN-RU", false, 1)]
        static void Open() => OpenEditor<TextWindow>("Тексты EN / RU");

        internal static void OpenKey(string key)
        {
            var window = OpenEditor<TextWindow>("Тексты EN / RU");
            window.rootVisualElement.schedule.Execute(() =>
            {
                if (window.newKey == null) return;
                window.newKey.value = key;
                window.Search(key);
                if (window.english[key] == null && window.russian[key] == null)
                    window.Status("Для этого ключа ещё нет перевода. Нажмите «+ Ключ».");
            });
        }

        protected override void LoadData()
        {
            preview = null;
            imported.Clear();
            edited.Clear();
            english = Store.Language("en");
            russian = Store.Language("ru");
        }

        protected override void BuildToolbar(VisualElement toolbar)
        {
            if (preview != null)
            {
                newKey = null;
                toolbar.Add(ActionButton($"Принять правки ({preview.Keys.Count()})", () =>
                {
                    string selected = Selected?.Title ?? preview.Keys.First();
                    foreach (string key in preview.Keys)
                    {
                        imported.TryAdd(key, ((string)english[key], (string)russian[key]));
                        english[key] = preview.Lookup(key, "en");
                        russian[key] = preview.Lookup(key, "ru");
                        edited.Add(key);
                    }
                    Changed();
                    ShowPreview(toolbar, null, selected);
                    Status("Правки приняты в черновик. Для записи в проект нажмите «Сохранить».");
                }));
                toolbar.Add(ActionButton("Отмена", () => ShowPreview(toolbar, null)));
                return;
            }
            newKey = new TextField { textEdition = { placeholder = "Новый ключ локализации" } };
            newKey.AddToClassList("author-wide");
            newKey.AddToClassList("ff-input");
            toolbar.Add(newKey);
            toolbar.Add(ActionButton("+ Ключ", () =>
            {
                string key = newKey.value?.Trim();
                if (string.IsNullOrEmpty(key) || key.Any(char.IsWhiteSpace)) throw new InvalidDataException("Укажите ключ без пробелов.");
                if (english[key] == null && russian[key] == null)
                {
                    english[key] = russian[key] = "";
                    edited.Add(key);
                    Changed();
                }
                Search(key);
                RefreshRows(english[key] ?? russian[key]);
            }));
            toolbar.Add(ActionButton("Импорт правок…", () =>
            {
                string path = EditorUtility.OpenFilePanel("Правки переводов из игры", Path.GetFullPath("ToSer"), "json");
                if (!string.IsNullOrEmpty(path)) PreviewFile(toolbar, path);
            }));
        }

        internal void PreviewFile(VisualElement toolbar, string path)
        {
            var patch = new LocalizationPatch(path, (key, language) => (string)(language == "ru" ? russian : english)[key]);
            if (!patch.Keys.Any()) { Status("Новых правок нет."); return; }
            ShowPreview(toolbar, patch);
            Status("Предпросмотр правок из игры. Проверьте изменения по каждому ключу.");
        }

        void ShowPreview(VisualElement toolbar, LocalizationPatch patch, string query = "")
        {
            preview = patch;
            toolbar.Clear();
            BuildToolbar(toolbar);
            RefreshRows(query: query);
            Status(hasUnsavedChanges ? "Есть несохранённые изменения." : "");
        }

        protected override IEnumerable<AuthoringRow> Rows()
        {
            if (preview != null)
            {
                foreach (string key in preview.Keys)
                    yield return new AuthoringRow(key, new JValue(key),
                        $"{english[key]}\n{russian[key]}\n{preview.Lookup(key, "en")}\n{preview.Lookup(key, "ru")}");
                yield break;
            }
            foreach (string key in english.Properties().Select(p => p.Name).Union(russian.Properties().Select(p => p.Name)))
                yield return new AuthoringRow(key, english[key] ?? russian[key], $"{english[key]}\n{russian[key]}");
        }

        protected override void DrawRow(VisualElement body, AuthoringRow row)
        {
            string key = row.Title;
            void AddTranslation(string label, JObject entries)
            {
                var heading = new Label(label);
                heading.AddToClassList("author-section");
                body.Add(heading);
                if (preview != null)
                {
                    string original = (string)entries[key] ?? "—";
                    string updated = preview.Lookup(key, entries == english ? "en" : "ru");
                    var comparison = new Label(original == updated ? $"Без изменений\n{original}" :
                        $"Было\n{original}\n\nСтанет\n{updated}") { enableRichText = false };
                    comparison.AddToClassList("author-note");
                    body.Add(comparison);
                    return;
                }
                var input = new TextField { multiline = true, value = (string)entries[key] ?? "" };
                input.AddToClassList("author-long");
                input.AddToClassList("ff-input");
                input.RegisterValueChangedCallback(evt =>
                {
                    if (entries[key] is JValue current) current.Value = evt.newValue;
                    else entries[key] = evt.newValue;
                    edited.Add(key);
                    Changed();
                });
                body.Add(input);
            }
            AddTranslation("English", english);
            AddTranslation("Русский", russian);
            body.Add(ActionButton("Копировать ключ", () => EditorGUIUtility.systemCopyBuffer = key));
            if (preview != null) return;
            var note = new Label("Поиск по ключу и обоим переводам. В обеих версиях сохраните одинаковые подстановки, например {0} и %s.");
            note.AddToClassList("author-note");
            body.Add(note);
        }

        internal static void ValidatePair(string key, string en, string ru) => LocalizationPatch.ValidatePair(key, en, ru);

        protected override void ValidateData()
        {
            foreach (string key in edited)
            {
                imported.TryGetValue(key, out var original);
                LocalizationPatch.ValidatePair(key, (string)english[key], (string)russian[key], original.en, original.ru);
            }
        }

        protected override string SavedMessage => "Переводы сохранены в проекте. Для поставки обновите Addressables и сборку клиента.";
    }
}
