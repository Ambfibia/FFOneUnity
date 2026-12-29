using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace FFOne.Editor
{
    internal sealed class HnpcWardrobe
    {
        readonly Dictionary<(string gender, string kind), Dictionary<int, JToken>> available = new();
        readonly Dictionary<string, string> texturePaths = new();
        readonly JArray creator;
        public readonly JArray EyeColors;

        static JObject Document(string name) => (JObject)AssetDatabase.LoadAssetAtPath<NativeDataDocument>(
            "Assets/Data/Tables/data/character_creation/" + name + ".asset").ToToken();

        public HnpcWardrobe()
        {
            creator = (JArray)Document("appearance")["choices"];
            var customization = Document("customization");
            EyeColors = (JArray)customization["eye"];
            foreach (var t in Document("runtime_textures")["textures"])
                texturePaths[(string)t["trueName"]] = (string)t["nativeAsset"]["path"];
            foreach (var t in customization["textures"])
                texturePaths[(string)t["trueName"]] = (string)t["image"]["path"];
            var catalog = Document("avatar_items")["items"];
            foreach (string gender in new[] { "male", "female" })
            {
                var styles = creator.Where(c => (string)c["gender"] == gender)
                    .Select(c => ((string)c["category"], (int)c["value"])).ToHashSet();
                foreach (var item in catalog)
                {
                    string kind = (string)item["category"] switch
                    {
                        "head" => "hair", "weapon" => "rightWeapon", var other => other
                    };
                    int id = (int)item["itemNumber"], requirement = (int)item["requiredGender"];
                    if (kind == "vehicle" || requirement != 0 && requirement != (gender == "male" ? 1 : 2)) continue;
                    var visual = item[gender];
                    if (kind is "face" or "hair")
                    {
                        if (!styles.Contains((kind, id)) || (string)visual["modelStatus"] != "verified_variants") continue;
                    }
                    else if ((string)visual["modelStatus"] != "verified_unique" || visual["models"].Count() != 1) continue;
                    if (!available.TryGetValue((gender, kind), out var slot)) available[(gender, kind)] = slot = new();
                    slot.Add(id, item);
                }
            }
        }

        public IReadOnlyDictionary<int, JToken> Choices(string gender, string kind) => available[(gender, kind)];
        public static string Caption(JToken item) => $"{item["name"]}   ·   ур. {item["level"]}";

        public JObject MakePart(string gender, string kind, int id, int eye)
        {
            var item = Choices(gender, kind)[id];
            var visual = item[gender];
            var models = visual["models"];
            bool feature = kind is "face" or "hair";
            var model = feature ? Variant("01") : models.Single();
            JToken Variant(string variant) => models.Single(m => ((string)m["trueName"]).EndsWith("_type" + variant, StringComparison.OrdinalIgnoreCase));
            int equip = (int)item["equipType"];
            string primary = (string)(visual["primaryTexture"] as JObject)?["trueName"];
            string secondary = (string)(visual["secondaryTexture"] as JObject)?["trueName"];
            string path = NativeAvatarPreview.EquippedTexturePath(visual, "primaryTexture");
            if (feature)
            {
                primary += "_" + (kind == "face" ? (char)('a' + eye) : 'a');
                if (!texturePaths.TryGetValue(primary, out path))
                    throw new InvalidDataException("Нет текстуры конструктора " + primary);
            }
            var part = new JObject
            {
                ["kind"] = kind, ["playerItemId"] = id, ["equipType"] = equip,
                ["trueName"] = model["trueName"], ["exactRoute"] = model["exactRoute"],
                ["nativeAsset"] = model["nativeAsset"],
                ["textures"] = new JArray(primary ?? "", secondary ?? ""),
                ["playerTextures"] = new JArray(path ?? "", NativeAvatarPreview.EquippedTexturePath(visual, "secondaryTexture") ?? "")
            };
            if (feature) part["hatModel"] = Variant("02")["nativeAsset"]["path"];
            int skin = kind switch
            {
                "shoes" => 0, "pants" => 1, "shirt" => 2, "face" => 3, "hair" => 4, "back" when equip == 1 => 5, _ => -1
            };
            if (skin >= 0) part["actorSkinCombinerClothesIndex"] = skin;
            return part;
        }

        public static int Eye(JToken item)
        {
            string texture = (string)item["parts"].FirstOrDefault(p => (string)p["kind"] == "face")?["textures"]?.First;
            return texture?.Length > 1 && texture[^2] == '_' && texture[^1] is >= 'a' and <= 'j' ? texture[^1] - 'a' : 0;
        }

        public int FaceId(JToken item)
        {
            var face = item["parts"].FirstOrDefault(p => (string)p["kind"] == "face");
            if (face?["playerItemId"] != null) return (int)face["playerItemId"];
            string gender = (string)item["gender"];
            string texture = (string)face?["textures"]?.First;
            var faces = Choices(gender, "face");
            int id = faces.FirstOrDefault(pair => texture?.StartsWith((string)pair.Value[gender]["primaryTexture"]["trueName"] + "_",
                StringComparison.OrdinalIgnoreCase) == true).Key;
            return id > 0 ? id : faces.Keys.First();
        }

        // Keep the inactive outfit, including NPC-only meshes and custom textures.
        // A second switch restores it even after closing the window and reopening.
        public void SwitchGender(JToken item, string target)
        {
            if ((string)item["gender"] == target) return;
            var next = item["otherGenderParts"] as JArray;
            if (next == null)
            {
                next = new JArray();
                foreach (string kind in new[] { "face", "hair", "shirt", "pants", "shoes", "hat", "glasses", "back", "rightWeapon" })
                {
                    var old = item["parts"].FirstOrDefault(p => (string)p["kind"] == kind);
                    int id = (int?)old?["playerItemId"] ?? 0;
                    var slot = Choices(target, kind);
                    if (!slot.ContainsKey(id))
                    {
                        var starter = creator.FirstOrDefault(c => (string)c["gender"] == target &&
                            (string)c["category"] == kind && slot.ContainsKey((int)c["value"]));
                        if (starter == null) continue;
                        id = (int)starter["value"];
                    }
                    next.Add(MakePart(target, kind, id, Eye(item)));
                }
            }
            item["otherGenderParts"] = item["parts"];
            item["parts"] = next;
            item["gender"] = target;
        }
    }
}
