using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed class TextWindow : AuthoringWindow
    {
        JObject english, russian;
        readonly HashSet<string> edited = new();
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
            edited.Clear();
            english = Store.Language("en");
            russian = Store.Language("ru");
        }

        protected override void BuildToolbar(VisualElement toolbar)
        {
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
        }

        protected override IEnumerable<AuthoringRow> Rows()
        {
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
            var note = new Label("Поиск по ключу и обоим переводам. В обеих версиях сохраните одинаковые подстановки, например {0} и %s.");
            note.AddToClassList("author-note");
            body.Add(note);
        }

        internal static void ValidatePair(string key, string en, string ru)
        {
            if (string.IsNullOrWhiteSpace(en) || string.IsNullOrWhiteSpace(ru))
                throw new InvalidDataException($"Заполните EN и RU для {key}.");
            IEnumerable<string> Tokens(string value) =>
                Regex.Matches(value, @"\{[^{}]+\}|%[0-9]*[sdf]").Cast<Match>().Select(m => m.Value).OrderBy(x => x);
            if (!Tokens(en).SequenceEqual(Tokens(ru)))
                throw new InvalidDataException($"Подстановки EN и RU различаются в {key}.");
        }

        protected override void ValidateData()
        {
            foreach (string key in edited) ValidatePair(key, (string)english[key], (string)russian[key]);
        }
    }
}
