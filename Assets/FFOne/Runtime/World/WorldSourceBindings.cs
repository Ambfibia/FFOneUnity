#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FFOne.World
{
    public static class WorldSourceBindings
    {
        public static ISet<string> FindUnpublishedModels(string document, IEnumerable<string> bindingIds)
        {
            var published = new HashSet<string>(bindingIds, StringComparer.Ordinal);
            return new HashSet<string>(JObject.Parse(document).Descendants().OfType<JProperty>()
                .Where(p => p.Name == "models" && p.Value is JArray)
                .SelectMany(p => (JArray)p.Value).Select(v => (string)v).Where(id => !string.IsNullOrEmpty(id) && !published.Contains(id)), StringComparer.Ordinal);
        }
    }
}
#endif
