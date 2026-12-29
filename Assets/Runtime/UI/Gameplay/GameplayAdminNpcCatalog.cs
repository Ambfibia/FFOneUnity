using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FFOne.World;
using UnityEngine;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        internal sealed class AdminNpcEntry
        {
            internal readonly WorldNpcDefinition Definition;
            internal readonly string Name, Role, Search;
            internal readonly int Level;
            internal readonly int Kind, Group;
            readonly int eggType;
            internal int Type => Definition?.Type ?? eggType;
            internal int Category => Definition?.Category ?? -1;
            internal int MaxHp => Definition?.MaxHp ?? 0;
            internal bool Hostile => Definition?.Hostile == true;

            internal AdminNpcEntry(int egg, string language)
            {
                Kind = 1;
                eggType = egg;
                Role = language == "ru" ? "Яйцо" : "Egg";
                Name = $"{Role} #{egg}";
                Search = $"Egg Яйцо {egg}";
            }

            internal AdminNpcEntry(AdminNpcEntry leader, int group, bool boss, string language)
            {
                Definition = leader.Definition;
                Kind = 2;
                Group = group;
                Level = leader.Level;
                Role = language == "ru" ? (boss ? "Босс со свитой" : "Тройка") : (boss ? "Boss and escort" : "Trio");
                Name = $"{leader.Name} ({Role})";
                Search = leader.Search + "\n" + Role;
            }

            internal AdminNpcEntry(WorldNpcDefinition npc, string language, bool missionContact)
            {
                Definition = npc;
                Level = GameplayUiCatalog.Load().NpcLevel(npc.Type) ?? 0;
                string english = GameplayWorldAnnotations.NpcName(npc.Type, "en", npc).Trim();
                string russian = GameplayWorldAnnotations.NpcName(npc.Type, "ru", npc).Trim();
                Name = language == "ru" ? russian : english;
                Role = AdminNpcRole(npc, language == "ru", missionContact);
                Search = $"{english}\n{russian}\n{npc.Name}\n{Role}";
            }
        }

        string adminNpcLanguage;
        AdminNpcEntry[] adminNpcEntries;

        List<AdminNpcEntry> AdminNpcCatalog(string query, int filter)
        {
            if (adminNpcEntries == null || adminNpcLanguage != language)
            {
                var singles = BuildAdminNpcEntries(language);
                var expanded = new List<AdminNpcEntry>(singles.Length);
                var groups = adminTemplates.Where(e => e.kind == 2).ToLookup(e => e.ty);
                foreach (var actor in singles)
                {
                    expanded.Add(actor);
                    foreach (var group in groups[actor.Type])
                        expanded.Add(new AdminNpcEntry(actor, group.group, group.boss, language));
                }
                expanded.AddRange(adminTemplates.Where(e => e.kind == 1).Select(e => new AdminNpcEntry(e.ty, language)));
                adminNpcEntries = expanded.ToArray();
                adminNpcLanguage = language;
            }
            return SearchAdminNpcs(adminNpcEntries, query).Where(entry => filter switch
            {
                0 => entry.Kind == 0 && !entry.Hostile,
                1 => entry.Hostile,
                2 => entry.Kind == 1,
                3 => entry.Kind == 2,
                _ => true
            }).ToList();
        }

        internal static AdminNpcEntry[] BuildAdminNpcEntries(string language)
        {
            var contacts = new HashSet<int>();
            foreach (var task in WorldMissionCatalog.Load().Tasks)
            {
                contacts.Add(task.GiverNpc);
                contacts.Add(task.EndNpc);
            }

            // NetworkWorldEntities builds HNPCs from avatar parts, independently of model routes.
            return WorldNpcCatalog.Load().Definitions
                .Where(npc => npc.Type > 0 && npc.MaxHp > 0 && !npc.HiddenMarker &&
                    (npc.HnpcAppearance >= 0 || npc.Scale > 0 && !string.IsNullOrEmpty(npc.Model)))
                .OrderBy(npc => npc.Type)
                .Select(npc => new AdminNpcEntry(npc, language, contacts.Contains(npc.Type)))
                .ToArray();
        }

        static string AdminNpcRole(WorldNpcDefinition npc, bool ru, bool missionContact)
        {
            if (npc.Hostile) return "";
            if (npc.IsBank) return ru ? "Банк" : "Bank";
            if (npc.IsVendor) return ru ? "Торговец" : "Vendor";
            return npc.Category switch
            {
                5 => ru ? "Телепорт" : "Warp",
                7 or 8 or 9 => ru ? "Нано-станция" : "Nano Station",
                13 => ru ? "Старт гонки" : "Race start",
                14 => ru ? "Финиш гонки" : "Race finish",
                15 or 16 => ru ? "Транспорт" : "Transport",
                17 => ru ? "Точка возврата" : "Recall point",
                23 => ru ? "Машина времени" : "Time machine",
                26 => ru ? "Объединение предметов" : "Item combining",
                28 => ru ? "Парикмахер" : "Barber",
                _ when IsMentorCategory(npc.Category) => ru ? "Наставник" : "Guide",
                _ when npc.IsGroupNpc => ru ? "Напарник" : "Companion",
                _ when missionContact => ru ? "Задания" : "Missions",
                _ => ""
            };
        }

        internal static List<AdminNpcEntry> SearchAdminNpcs(AdminNpcEntry[] entries, string query, bool? hostile = null)
        {
            query = query?.Trim() ?? "";
            bool category = query.StartsWith("type:", StringComparison.OrdinalIgnoreCase) ||
                query.StartsWith("тип:", StringComparison.OrdinalIgnoreCase);
            string number = category ? query.Substring(query.IndexOf(':') + 1).Trim() : query.TrimStart('#');
            bool byNumber = int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int id);
            var words = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var matches = new List<AdminNpcEntry>();
            foreach (var entry in entries)
            {
                if (hostile.HasValue && entry.Hostile != hostile.Value) continue;
                if (byNumber ? (category ? entry.Category : entry.Type) == id : Matches(entry.Search))
                    matches.Add(entry);
            }
            return matches;

            bool Matches(string text)
            {
                foreach (string word in words)
                    if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
                return true;
            }
        }

        Texture2D AdminNpcIcon(AdminNpcEntry entry)
        {
            if (entry == null) return null;
            if (entry.Kind == 1) return FFWidgets.Texture(MapIconRoute(ShinyMapIcon));
            var icon = FFWidgets.Texture(GameplayUiCatalog.Load().NpcPortrait(entry.Type, language));
            int marker = entry.Definition.MapIcon;
            if (!icon && marker is > 0 and <= 34) icon = FFWidgets.Texture(MapIconRoute(marker));
            return icon ? icon : GameplayJournalView.MissionIcon(null);
        }

        // The shard expects the XDT NPC number, never a service category or a live entity ID.
        internal static string AdminSummonCommand(AdminNpcEntry entry, int amount = 1)
        {
            if (amount is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(amount));
            return $"/summon {entry.Type} {amount}";
        }
    }
}
