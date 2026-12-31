using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FFOne.Content
{
    internal sealed class LocalizationPatch
    {
        sealed class Entry
        {
            public readonly string OriginalEn, OriginalRu, En, Ru;

            public Entry(string originalEn, string originalRu, string en, string ru)
            {
                OriginalEn = originalEn;
                OriginalRu = originalRu;
                En = en;
                Ru = ru;
            }
        }

        const int Version = 1;
        readonly string filePath;
        readonly Func<string, string, string> readOriginal;
        readonly Stack<KeyValuePair<string, Entry>[]> history = new();
        Dictionary<string, Entry> entries = new();
        string snapshot;

        internal string Language { get; set; }
        internal IEnumerable<string> Keys => entries.Keys;
        internal bool CanUndo => history.Count != 0;

        internal LocalizationPatch(string filePath, Func<string, string, string> readOriginal, string language = "ru")
        {
            this.filePath = Path.GetFullPath(filePath);
            this.readOriginal = readOriginal;
            Language = language;
            if (!File.Exists(this.filePath)) return;
            snapshot = File.ReadAllText(this.filePath);
            try { Load(snapshot); }
            catch (JsonException ex) { throw InvalidFile(ex); }
        }

        InvalidDataException InvalidFile(Exception inner = null) => new(Language == "ru"
            ? "Некорректный файл правок переводов или неизвестная версия."
            : "Invalid localization patch or unsupported version.", inner);

        void Load(string text)
        {
            // A date-like translation must remain an exact string, including its time zone.
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            var data = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read() || data["version"]?.Type != JTokenType.Integer || data["version"].ToString() != Version.ToString() ||
                data["entries"] is not JArray rows) throw InvalidFile();

            string Field(JObject row, string name, bool optional = false)
            {
                var token = row[name];
                if (optional && token?.Type == JTokenType.Null) return null;
                if (token?.Type != JTokenType.String) throw InvalidFile();
                return (string)token;
            }

            var seen = new HashSet<string>();
            foreach (var item in rows)
            {
                if (item is not JObject row) throw InvalidFile();
                string key = Field(row, "key");
                if (string.IsNullOrWhiteSpace(key) || !seen.Add(key)) throw InvalidFile();
                var entry = new Entry(Field(row, "originalEn", true), Field(row, "originalRu", true),
                    Field(row, "updatedEn"), Field(row, "updatedRu"));
                string en = readOriginal(key, "en"), ru = readOriginal(key, "ru");
                // A later build can already contain an accepted change from this file.
                if (en == entry.En && ru == entry.Ru) continue;
                if (en == null && ru == null || en != entry.OriginalEn || ru != entry.OriginalRu)
                    throw new InvalidDataException(Language == "ru"
                        ? $"Конфликт версий перевода для {key}. Проверьте исходные строки."
                        : $"Translation conflict for {key}. Check the original text.");
                ValidatePair(key, entry.En, entry.Ru, en, ru, Language);
                entries.Add(key, entry);
            }
        }

        internal string Lookup(string key, string language)
        {
            if (entries.TryGetValue(key, out var entry)) return language == "ru" ? entry.Ru : entry.En;
            return (language == "ru" ? readOriginal(key, "ru") : null) ?? readOriginal(key, "en") ?? key;
        }

        internal static IEnumerable<string> Tokens(string value) =>
            Regex.Matches(value ?? "", @"\{[^{}]+\}|[{}]|%[0-9]*[sdf]").Cast<Match>().Select(m => m.Value);

        internal static void ValidatePair(string key, string en, string ru, string originalEn = null,
            string originalRu = null, string language = "ru")
        {
            if (string.IsNullOrWhiteSpace(en) || string.IsNullOrWhiteSpace(ru))
                throw new InvalidDataException(language == "ru" ? $"Заполните EN и RU для {key}." : $"Fill in EN and RU for {key}.");
            IEnumerable<string> Sorted(string text) => Tokens(text).OrderBy(token => token, StringComparer.Ordinal);
            // Comparing only EN to RU would allow deleting a required token from both.
            if (!Sorted(en).SequenceEqual(Sorted(originalEn ?? originalRu ?? ru)) ||
                !Sorted(ru).SequenceEqual(Sorted(originalRu ?? originalEn ?? en)))
                throw new InvalidDataException(language == "ru"
                    ? $"Сохраните все подстановки EN и RU для {key}."
                    : $"Keep all EN and RU placeholders for {key}.");
        }

        internal void Save(string key, string en, string ru)
        {
            string originalEn = readOriginal(key, "en"), originalRu = readOriginal(key, "ru");
            if (originalEn == null && originalRu == null)
                throw new InvalidDataException(Language == "ru" ? $"Нет ключа {key}." : $"Unknown key {key}.");
            if (en == originalEn && ru == (originalRu ?? originalEn))
            {
                Reset(key);
                return;
            }
            if (entries.TryGetValue(key, out var old) && en == old.En && ru == old.Ru) return;
            ValidatePair(key, en, ru, originalEn, originalRu, Language);
            var next = new Dictionary<string, Entry>(entries) { [key] = new Entry(originalEn, originalRu, en, ru) };
            Commit(next);
            history.Push(new[] { new KeyValuePair<string, Entry>(key, old) });
        }

        internal void Reset(string key)
        {
            if (!entries.TryGetValue(key, out var old)) return;
            var next = new Dictionary<string, Entry>(entries);
            next.Remove(key);
            Commit(next);
            history.Push(new[] { new KeyValuePair<string, Entry>(key, old) });
        }

        internal void ResetAll()
        {
            if (entries.Count == 0) return;
            var old = entries.ToArray();
            Commit(new Dictionary<string, Entry>());
            history.Push(old);
        }

        internal void Undo()
        {
            if (!CanUndo) return;
            var next = new Dictionary<string, Entry>(entries);
            foreach (var (key, previous) in history.Peek())
            {
                if (previous == null) next.Remove(key);
                else next[key] = previous;
            }
            Commit(next);
            history.Pop();
        }

        void Commit(Dictionary<string, Entry> next)
        {
            var rows = new JArray();
            foreach (var (key, entry) in next.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                rows.Add(new JObject
                {
                    ["key"] = key,
                    ["originalEn"] = entry.OriginalEn, ["originalRu"] = entry.OriginalRu,
                    ["updatedEn"] = entry.En, ["updatedRu"] = entry.Ru
                });
            string json = new JObject { ["version"] = Version, ["entries"] = rows }.ToString(Formatting.Indented);
            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            string temp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json, new UTF8Encoding(false, true));
                if ((File.Exists(filePath) ? File.ReadAllText(filePath) : null) != snapshot)
                    throw new IOException(Language == "ru"
                        ? "Файл правок изменён извне. Откройте редактор заново."
                        : "The patch file changed externally. Reopen the editor.");
                if (snapshot == null) File.Move(temp, filePath);
                else File.Replace(temp, filePath, null);
                snapshot = json;
                entries = next;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
