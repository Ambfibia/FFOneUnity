using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FFOne.Content;
using Newtonsoft.Json.Linq;

namespace FFOne.Editor
{
    internal sealed class TextTable
    {
        readonly JObject english, russian;
        readonly List<string> keys;
        readonly Dictionary<string, (string en, string ru)> originals = new();

        internal IReadOnlyList<string> Keys => keys;
        internal bool Dirty => originals.Count != 0;
        internal int Revision { get; private set; }

        internal TextTable(JObject english, JObject russian)
        {
            this.english = english;
            this.russian = russian;
            keys = english.Properties().Select(p => p.Name)
                .Concat(russian.Properties().Where(p => english[p.Name] == null).Select(p => p.Name)).ToList();
        }

        internal string Get(string key, bool russian) => (string)(russian ? this.russian : english)[key] ?? "";

        internal void Add(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Any(char.IsWhiteSpace))
                throw new InvalidDataException("Укажите ключ без пробелов.");
            if (english[key] != null || russian[key] != null) return;
            originals.Add(key, (null, null));
            english[key] = russian[key] = "";
            keys.Add(key);
            Revision++;
        }

        internal int Apply(IReadOnlyList<string> keys, bool russian, IReadOnlyList<string> values, bool replace)
        {
            if (keys.Count != values.Count)
                throw new InvalidDataException($"Выбрано строк — {keys.Count}, получено — {values.Count}.");

            // Resolve the whole batch against the opposite column before changing any cell.
            var edits = new Dictionary<string, string>();
            var replacements = new Dictionary<string, string>();
            for (int i = 0; i < keys.Count; ++i)
            {
                string key = keys[i];
                if (english[key] == null && this.russian[key] == null)
                    throw new InvalidDataException($"Нет ключа {key}.");
                string value = values[i] ?? "";
                edits.Add(key, value);
                // An empty cell is an unfinished edit (including Cut), never a replacement for hidden rows.
                if (!replace || string.IsNullOrWhiteSpace(value)) continue;
                string source = Get(key, !russian);
                if (string.IsNullOrWhiteSpace(source)) continue;
                if (replacements.TryGetValue(source, out string previous) && previous != value)
                    throw new InvalidDataException("Для одного оригинала получены разные переводы. Отключите автозамену.");
                replacements[source] = value;
            }
            if (replacements.Count > 0)
                foreach (string key in this.keys)
                    if (replacements.TryGetValue(Get(key, !russian), out string value))
                        edits.TryAdd(key, value);

            int changed = 0;
            var target = russian ? this.russian : english;
            foreach (var (key, value) in edits)
            {
                if (Get(key, russian) == value) continue;
                originals.TryAdd(key, ((string)english[key], (string)this.russian[key]));
                var original = originals[key];
                // Reverting a previously missing language must restore its fallback in the game.
                if (value.Length == 0 && original != (null, null) && (russian ? original.ru : original.en) == null)
                    target.Remove(key);
                else target[key] = value;
                if (original == ((string)english[key], (string)this.russian[key])) originals.Remove(key);
                changed++;
            }
            if (changed > 0) Revision++;
            return changed;
        }

        internal void Validate()
        {
            foreach (var (key, original) in originals)
                LocalizationPatch.ValidatePair(key, (string)english[key], (string)russian[key], original.en, original.ru);
        }

        internal void MarkSaved() => originals.Clear();

        internal static bool Matches(string value, string query, bool strict)
        {
            if (string.IsNullOrEmpty(query)) return true;
            if (string.IsNullOrEmpty(value)) return false;
            static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_' ||
                char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;
            int start = 0;
            while ((start = value.IndexOf(query, start, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = start + query.Length;
                if (!strict || ((!Word(query[0]) || start == 0 || !Word(value[start - 1])) &&
                    (!Word(query[^1]) || end == value.Length || !Word(value[end])))) return true;
                start++;
            }
            return false;
        }

        internal void Sort(List<string> keys, bool russian, bool descending, LocalizationPatch preview = null)
        {
            var comparer = StringComparer.Create(CultureInfo.GetCultureInfo(russian ? "ru-RU" : "en-US"), true);
            string Value(string key) => preview?.Lookup(key, russian ? "ru" : "en") ?? Get(key, russian);
            var sorted = (descending ? keys.OrderByDescending(Value, comparer) : keys.OrderBy(Value, comparer)).ToArray();
            keys.Clear();
            keys.AddRange(sorted);
        }

        // A single spreadsheet column. Quoted cells may span lines and escape a quote by doubling it.
        static readonly char[] Special = { '\r', '\n', '\t', '"' };
        static readonly Regex ClipboardRow = new(@"\G(?:""(?<quoted>(?:[^""]|"""")*)""|(?<plain>[^\r\n]*))(?<end>\r\n|[\r\n]|\z)");

        internal static string Copy(IReadOnlyList<string> lines)
        {
            static string Quote(string value) => value.Length > 0 && value.IndexOfAny(Special) < 0
                ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
            return string.Join("\n", lines.Select(Quote));
        }

        internal static string[] Paste(string text)
        {
            var rows = new List<string>();
            foreach (Match match in ClipboardRow.Matches(text))
            {
                var quoted = match.Groups["quoted"];
                rows.Add(quoted.Success ? quoted.Value.Replace("\"\"", "\"") : match.Groups["plain"].Value);
                if (match.Groups["end"].Length == 0) break;
            }
            return rows.ToArray();
        }
    }
}
