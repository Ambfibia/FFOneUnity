using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FFOne.Editor
{
    internal static class TextLanguageTools
    {
        const string KeyVariable = "FFONE_GOOGLE_TRANSLATE_API_KEY";
        const string TranslateUrl = "https://translation.googleapis.com/language/translate/v2";
        const string CheckUrl = "http://127.0.0.1:8081/v2/check";
        const string TokenStart = "<span class=\"notranslate\">";

        internal static async Task<string[]> TranslateAsync(string[] lines, bool fromRussian, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var requests = TranslationRequests(lines, fromRussian);
            string key = Environment.GetEnvironmentVariable(KeyVariable)?.Trim();
            if (string.IsNullOrEmpty(key))
                throw new InvalidOperationException($"Задайте ключ Google Cloud Translation в переменной окружения {KeyVariable} и перезапустите Unity.");

            var result = new List<string>(lines.Length);
            using var http = Client(local: false);
            http.DefaultRequestHeaders.Add("X-Goog-Api-Key", key);
            foreach (var request in requests)
            {
                using var body = new StringContent(request.ToString(Formatting.None), Encoding.UTF8, "application/json");
                var response = await PostAsync(http, TranslateUrl, body, token).ConfigureAwait(false);
                if (response["data"]?["translations"] is not JArray rows || rows.Count != ((JArray)request["q"]).Count)
                    throw new InvalidDataException("Google вернул неполный перевод. Изменения не применены.");
                foreach (var row in rows)
                {
                    if (row["translatedText"]?.Type != JTokenType.String)
                        throw new InvalidDataException("В ответе Google отсутствует текст перевода.");
                    result.Add(Decode(lines[result.Count], (string)row["translatedText"], result.Count + 1));
                }
            }
            token.ThrowIfCancellationRequested();
            return result.ToArray();
        }

        internal static List<JObject> TranslationRequests(string[] lines, bool fromRussian)
        {
            if (lines.Length is < 1 or > 100)
                throw new InvalidOperationException("Для перевода выберите от 1 до 100 строк.");
            if (lines.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("Среди выделенных строк есть пустые. Выберите исходный текст.");

            // Basic v2 allows 100 KB per request. Count escaped UTF-8 bytes and reserve the JSON envelope.
            const int limit = 99000;
            var requests = new List<JObject>();
            JArray batch = null;
            int size = 0;
            foreach (string line in lines)
            {
                string encoded = Escape(line).Replace("\r\n", "\n").Replace("\n", "<br>");
                foreach (string placeholder in LocalizationPatch.Tokens(line).Distinct())
                {
                    string value = Escape(placeholder);
                    encoded = encoded.Replace(value, TokenStart + value + "</span>");
                }
                int bytes = Encoding.UTF8.GetByteCount(JsonConvert.ToString(encoded)) + 1;
                if (bytes > limit) throw new InvalidOperationException("Одна из строк слишком длинная для Google Translate.");
                if (batch == null || size + bytes > limit)
                {
                    size = 0;
                    batch = new JArray();
                    requests.Add(new JObject
                    {
                        ["source"] = fromRussian ? "ru" : "en",
                        ["target"] = fromRussian ? "en" : "ru",
                        ["format"] = "html",
                        ["q"] = batch
                    });
                }
                batch.Add(encoded);
                size += bytes;
            }
            return requests;
        }

        // Text nodes contain no attributes. Mono's HtmlEncode also turns Cyrillic into numeric entities.
        static string Escape(string value) => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        internal static string Decode(string original, string html, int number)
        {
            string text = html.Replace(TokenStart, "").Replace("</span>", "")
                .Replace("<br>", "\n").Replace("<br/>", "\n").Replace("<br />", "\n");
            if (text.Contains("<") || text.Count(c => c == '\n') != original.Count(c => c == '\n'))
                throw new InvalidDataException($"Google изменил разметку строки {number}. Перевод не применён.");
            text = WebUtility.HtmlDecode(text);
            LocalizationPatch.ValidatePair($"строки {number}", original, text);
            return text;
        }

        internal static async Task<string> CheckAsync(string text, bool russian, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Выберите непустую строку для проверки.");
            using var http = Client(local: true);
            using var body = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["language"] = russian ? "ru" : "en-US",
                ["text"] = text
            });
            var response = await PostAsync(http, CheckUrl, body, token).ConfigureAwait(false);
            return Suggestions(text, response);
        }

        internal static string Suggestions(string text, JObject response)
        {
            if (response["matches"] is not JArray matches)
                throw new InvalidDataException("Неожиданный ответ LanguageTool.");
            if (matches.Count == 0) return "LanguageTool не нашёл ошибок.";
            var notes = new List<string>();
            foreach (var match in matches)
            {
                int start = (int)match["offset"], length = (int)match["length"];
                if (start < 0 || length < 0 || start > text.Length - length)
                    throw new InvalidDataException("LanguageTool вернул неверную позицию ошибки.");
                string fragment = length == 0 ? $"Символ {start + 1}" : $"«{text.Substring(start, length)}»";
                string note = $"{fragment} — {match["message"]}";
                if (match["replacements"] is JArray { Count: > 0 } options)
                    note += "\n" + string.Join(", ", options.Take(3).Select(choice => $"«{choice["value"]}»"));
                notes.Add(note);
            }
            return string.Join("\n\n", notes);
        }

        // Local checks must stay on loopback. Neither service may redirect a POST or the API key.
        static HttpClient Client(bool local) => new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = !local })
        {
            Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1024 * 1024
        };

        static async Task<JObject> PostAsync(HttpClient http, string url, HttpContent body, CancellationToken token)
        {
            string service = url == CheckUrl ? "LanguageTool" : "Google Translate";
            try
            {
                using var response = await http.PostAsync(url, body, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new IOException($"{service} вернул ошибку HTTP {(int)response.StatusCode}.");
                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
                return JObject.Load(reader);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException($"{service} не ответил за 30 секунд.");
            }
            catch (HttpRequestException)
            {
                token.ThrowIfCancellationRequested();
                throw new IOException(url == CheckUrl
                    ? "Запустите локальный HTTP-сервер LanguageTool на 127.0.0.1, порт 8081."
                    : "Нет соединения с Google Translate. Проверьте подключение к интернету.");
            }
            catch (JsonException)
            {
                throw new InvalidDataException($"Сервис {service} вернул некорректный ответ.");
            }
        }
    }
}
