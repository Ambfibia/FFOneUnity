using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FFOne.World;
using FFOne.Content;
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
                Role = LocalizationCatalog.Lookup("ui.admin_npc_catalog.egg", language);
                var definition = NativeWorldShinies.Find(egg);
                Name = definition?.Name(language) ?? $"{Role} #{egg}";
                Search = $"Egg Яйцо {egg}\n{definition?.NameEn}\n{definition?.NameRu}";
            }

            internal AdminNpcEntry(AdminNpcEntry leader, int group, bool boss, string language)
            {
                Definition = leader.Definition;
                Kind = 2;
                Group = group;
                Level = leader.Level;
                Role = LocalizationCatalog.Lookup(boss ? "ui.admin_npc_catalog.boss" : "ui.admin_npc_catalog.trio", language);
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
            if (npc.IsBank) return LocalizationCatalog.Lookup("ui.admin_npc_catalog.bank", ru ? "ru" : "en");
            if (npc.IsVendor) return LocalizationCatalog.Lookup("ui.admin_npc_catalog.vendor", ru ? "ru" : "en");
            return npc.Category switch
            {
                5 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.warp", ru ? "ru" : "en"),
                7 or 8 or 9 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.nano_station", ru ? "ru" : "en"),
                13 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.race_start", ru ? "ru" : "en"),
                14 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.race_finish", ru ? "ru" : "en"),
                15 or 16 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.transport", ru ? "ru" : "en"),
                17 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.recall_point", ru ? "ru" : "en"),
                23 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.time_machine", ru ? "ru" : "en"),
                26 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.item_combining", ru ? "ru" : "en"),
                28 => LocalizationCatalog.Lookup("ui.admin_npc_catalog.barber", ru ? "ru" : "en"),
                _ when IsMentorCategory(npc.Category) => LocalizationCatalog.Lookup("ui.admin_npc_catalog.guide", ru ? "ru" : "en"),
                _ when npc.IsGroupNpc => LocalizationCatalog.Lookup("ui.admin_npc_catalog.companion", ru ? "ru" : "en"),
                _ when missionContact => LocalizationCatalog.Lookup("ui.admin_npc_catalog.missions", ru ? "ru" : "en"),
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
