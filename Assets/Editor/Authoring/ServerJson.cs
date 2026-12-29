using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FFOne.Editor
{
    internal static class ServerJson
    {
        // Keep the author's literal spelling (notably fractional coordinates),
        // whitespace and escaped strings. JsonTextReader reports the position
        // immediately after a token, including the colon for a property name.
        public static string Format(string original, JToken edited)
        {
            string newline = original.Contains("\r\n") ? "\r\n" : original.Contains('\r') ? "\r" : "\n";
            string unit = Regex.Match(original, @"[\r\n]([ \t]+)\S").Groups[1].Value;
            if (unit.Length == 0) unit = "  ";
            string leading = original.Substring(0, original.Length - original.TrimStart().Length);
            string trailing = original.Substring(original.TrimEnd().Length);
            string canonical = edited.ToString(Formatting.None);

            bool Matches(string text)
            {
                using var check = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
                return JToken.ReadFrom(check, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error })
                    .ToString(Formatting.None) == canonical && !check.Read();
            }

            string Render(JToken value, string pad)
            {
                using var writer = new StringWriter(CultureInfo.InvariantCulture) { NewLine = newline };
                using var json = new JsonTextWriter(writer)
                {
                    Formatting = Formatting.Indented, IndentChar = unit[0], Indentation = unit.Length
                };
                value.WriteTo(json);
                json.Flush();
                return writer.ToString().Replace(newline, newline + pad);
            }

            var lines = new List<int> { 0 };
            for (int i = 0; i < original.Length; i++)
                if (original[i] == '\n' || original[i] == '\r' && (i + 1 == original.Length || original[i + 1] != '\n'))
                    lines.Add(i + 1);
            using var reader = new JsonTextReader(new StringReader(original)) { DateParseHandling = DateParseHandling.None };
            var result = new StringBuilder(original.Length).Append(leading);
            int End() => lines[reader.LineNumber - 1] + reader.LinePosition;
            int Start(int offset)
            {
                while (char.IsWhiteSpace(original[offset]) || original[offset] == ',') offset++;
                return offset;
            }

            void Write(JToken value, int start, string pad)
            {
                var map = value as JObject;
                var array = value as JArray;
                if (!(map != null && reader.TokenType == JsonToken.StartObject ||
                      array != null && reader.TokenType == JsonToken.StartArray))
                {
                    reader.Skip();
                    if (value is JValue scalar && Equals(scalar.Value, reader.Value))
                        result.Append(original, start, End() - start);
                    else result.Append(Render(value, pad));
                    return;
                }

                result.Append(original[start]);
                int last = End(), index = 0, written = 0;
                var seen = map != null ? new HashSet<string>() : null;
                string childPad = pad + unit;
                bool inline = false;
                while (reader.Read() && reader.TokenType is not (JsonToken.EndObject or JsonToken.EndArray))
                {
                    int from = Start(last), token = from;
                    JToken child;
                    if (map != null)
                    {
                        string name = (string)reader.Value;
                        seen.Add(name);
                        child = map[name];
                        token = Start(End());
                        reader.Read();
                    }
                    else child = index < array.Count ? array[index++] : null;
                    int line = reader.LineNumber;
                    if (child == null) reader.Skip();
                    else
                    {
                        // When the leading entries were deleted the next comma
                        // has no preceding property. Keep its following indent.
                        if (written++ == 0 && last != start + 1) last = original.IndexOf(',', last, from - last) + 1;
                        result.Append(original, last, token - last);
                        Write(child, token, childPad);
                    }
                    inline = line == reader.LineNumber;
                    last = End();
                }
                void Append(string key, JToken addition)
                {
                    if (written++ > 0) result.Append(',');
                    result.Append(newline).Append(childPad);
                    if (key != null) result.Append(JsonConvert.ToString(key)).Append(": ");
                    if (key == null && inline && addition is JObject row)
                        result.Append("{ ").Append(string.Join(", ", row.Properties().Select(p =>
                            JsonConvert.ToString(p.Name) + ": " + p.Value.ToString(Formatting.None)))).Append(" }");
                    else result.Append(Render(addition, childPad));
                }
                if (map != null)
                {
                    foreach (var property in map.Properties())
                        if (!seen.Contains(property.Name)) Append(property.Name, property.Value);
                }
                else while (index < array.Count) Append(null, array[index++]);
                if (last == start + 1 && written > 0) result.Append(newline).Append(pad);
                result.Append(original, last, End() - last);
            }

            try
            {
                reader.Read();
                Write(edited, leading.Length, "");
                string text = result.Append(trailing).ToString();
                if (Matches(text)) return text;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                // Unsupported source layout. Only publish a verified round trip.
            }
            string fallback = leading + Render(edited, "") + trailing;
            if (!Matches(fallback)) throw new InvalidDataException("После записи JSON не совпадает с изменёнными данными.");
            return fallback;
        }
    }
}
