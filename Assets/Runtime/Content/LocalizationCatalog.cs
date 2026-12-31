using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.Content
{
    public static class LocalizationCatalog
    {
        static readonly Dictionary<string, JObject> Languages = new();
        public static async Task PreloadAsync(string language, CancellationToken cancellation = default)
        {
            language = language == "ru" ? "ru" : "en";
            if (Languages.ContainsKey(language)) return;
            // NativeData snapshots Unity fields before parsing on a worker; the cache is
            // published back on the Unity context used by Lookup and frontend builders.
            var document = await NativeData.ObjectAsync("localization/" + language, cancellation);
            cancellation.ThrowIfCancellationRequested();
            Languages[language] = document["entries"] as JObject ?? new JObject();
        }
        static JObject Entries(string language)
        {
            language = language == "ru" ? "ru" : "en";
            if (!Languages.TryGetValue(language, out var entries))
            {
                entries = NativeData.Object("localization/" + language)["entries"] as JObject;
                Languages[language] = entries ?? new JObject();
            }
            return Languages[language];
        }

        internal static LocalizationPatch Preview { get; set; }

        internal static string Original(string key, string language) => (string)Entries(language)[key];

        internal static IEnumerable<string> Search(string query)
        {
            bool Matches(string value) => value?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            var en = Entries("en");
            var ru = Entries("ru");
            int count = 0;
            if (en[query] != null || ru[query] != null)
            {
                yield return query;
                count++;
            }
            foreach (var entry in en.Properties().Concat(ru.Properties().Where(p => en[p.Name] == null)))
            {
                string key = entry.Name;
                if (key == query) continue;
                if (!Matches(key) && !Matches(Preview?.Lookup(key, "en") ?? (string)en[key]) &&
                    !Matches(Preview?.Lookup(key, "ru") ?? (string)ru[key])) continue;
                yield return key;
                if (++count == 100) yield break;
            }
        }

        public static string Lookup(string key, string language = "en")
        {
            string value = Preview?.Lookup(key, language) ?? Original(key, language) ??
                (language == "ru" ? Original(key, "en") : null);
            if (value == null || value == key || value.Length == 0) return value ?? key;
            return LocalizedText.Track(value, key);
        }
        public static void Reload() => Languages.Clear();
    }

    // A caption can pass through several presentation models before a view is created.
    // Preserve the source by object identity, never by comparing the displayed words.
    internal sealed class LocalizedText
    {
        static readonly ConditionalWeakTable<string, LocalizedText> Sources = new();
        internal readonly string Key;
        internal readonly Func<string, string> Render;

        internal LocalizedText(string key, Func<string, string> render)
        {
            Key = key;
            Render = render;
        }

        internal static LocalizedText Source(string text) =>
            text != null && Sources.TryGetValue(text, out var source) ? source : null;

        internal static string Track(string value, string key)
        {
            if (Sources.TryGetValue(value, out var source))
            {
                if (source.Key == key && source.Render == null) return value;
                value = new string(value.ToCharArray());
            }
            Sources.Add(value, new LocalizedText(key, null));
            return value;
        }

        internal static string Transform(string text, Func<string, string> transform)
        {
            string value = transform(text);
            var source = Source(text);
            if (source == null || string.IsNullOrEmpty(value)) return value;
            // String operations may return their input (or another argument) unchanged.
            if (Sources.TryGetValue(value, out _)) value = new string(value.ToCharArray());
            Sources.Add(value, new LocalizedText(source.Key, source.Render == null ? transform :
                template => transform(source.Render(template))));
            return value;
        }
    }
}
