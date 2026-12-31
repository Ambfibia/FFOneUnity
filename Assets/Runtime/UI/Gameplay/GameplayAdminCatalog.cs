using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FFOne.Content;
using UnityEngine;

namespace FFOne.UI
{
    public sealed partial class GameplayUiCatalog
    {
        internal GameplayItemPresentation[] AdminEntries(bool nanos, string language)
        {
            return items.Values
                .Where(row => (nanos ? row.Type == 19 : row.Type is >= 0 and <= 10) &&
                    row.Id is > 0 and <= short.MaxValue)
                .OrderBy(row => row.Type).ThenBy(row => row.Id)
                .Select(row =>
                {
                    var item = Item(row.Type, row.Id, language);
                    // Some XDT rows use placeholder strings that are translated literally.
                    if (string.IsNullOrWhiteSpace(item.Name) || row.Name is "null" or "none")
                        item.Name = (LocalizationCatalog.Lookup("ui.admin_catalog.unnamed_item", language)) + row.Id;
                    if (row.Description is "null" or "none") item.Description = "";
                    return item;
                }).ToArray();
        }

        internal List<GameplayItemPresentation> SearchAdminEntries(GameplayItemPresentation[] entries,
            string query, int itemType)
        {
            query = query?.Trim() ?? "";
            bool byId = int.TryParse(query.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out int id);
            var words = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var matches = new List<GameplayItemPresentation>();
            foreach (var item in entries)
            {
                if (itemType >= 0 && item.ItemType != itemType) continue;
                if (byId ? item.ItemId == id : MatchesName(item)) matches.Add(item);
            }
            return matches;

            bool MatchesName(GameplayItemPresentation item)
            {
                // Keep English XDT names searchable when a translated name is displayed.
                foreach (string word in words)
                    if (item.Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0 &&
                        items[(item.ItemType, item.ItemId)].Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0)
                        return false;
                return true;
            }
        }
    }

    public sealed partial class GameplayUiController
    {
        static readonly string[] AdminTypeKeys =
        {
            "weapon", "body", "legs", "shoes", "hat", "glasses", "back", "general", "quest", "crate", "vehicle"
        };
        string adminCatalogLanguage;
        GameplayItemPresentation[] adminCatalogItems, adminCatalogNanos;

        string AdminTypeName(int itemType)
        {
            if (itemType == 19) return T("ui.admin_catalog.nanos");
            return (uint)itemType < AdminTypeKeys.Length
                ? LocalizationCatalog.Lookup("ui.inventory.item_type." + AdminTypeKeys[itemType], language)
                : T("ui.admin_catalog.all");
        }

        List<GameplayItemPresentation> AdminCatalog(bool nanos, string query, int itemType = -1)
        {
            if (adminCatalogLanguage != language)
            {
                adminCatalogLanguage = language;
                adminCatalogItems = adminCatalogNanos = null;
            }
            var catalog = GameplayUiCatalog.Load();
            var entries = nanos ? (adminCatalogNanos ??= catalog.AdminEntries(true, language))
                : (adminCatalogItems ??= catalog.AdminEntries(false, language));
            return catalog.SearchAdminEntries(entries, query, nanos ? -1 : itemType);
        }

        internal static Texture2D AdminCatalogIcon(GameplayItemPresentation entry)
        {
            var icon = FFWidgets.Texture(entry?.IconAddress);
            return !icon && entry?.ItemType == 8 ? GameplayJournalView.MissionIcon(null) : icon;
        }

        internal static int AdminMaxCount(GameplayItemPresentation entry)
        {
            if (entry.ItemType == 19) return 1;
            // RustyFusion gives ordinary copies of quest items a default stack of 99.
            if (entry.ItemType == 8 && entry.MaxStack == 0) return 99;
            return Mathf.Clamp(entry.MaxStack, 1, ushort.MaxValue);
        }

        string AdminGrantError(GameplayItemPresentation entry, int amount = 1) =>
            CheckAdminGrant(entry, amount, session.Snapshot, chatUserLevel, language);

        internal static string CheckAdminGrant(GameplayItemPresentation entry, int amount, GameplayUiState state,
            int userLevel, string language)
        {
            if (userLevel > ChatCommandCatalog.Developer)
                return LocalizationCatalog.Lookup("ui.admin_catalog.access_denied", language);
            if (entry == null) return LocalizationCatalog.Lookup("ui.admin_catalog.select_an_entry", language);
            int limit = AdminMaxCount(entry);
            if (amount < 1 || amount > limit)
                return LocalizationCatalog.Lookup("ui.admin_catalog.enter_a_quantity_from_1_to_limit", language).Substitute("{limit}", limit.ToString());
            if (entry.ItemType == 19)
            {
                if (state.Nanos.Any(nano => nano.Id == entry.ItemId))
                    return LocalizationCatalog.Lookup("ui.chat.command.nano.already_owned", language);
            }
            else if (!state.Inventory.Any(item => item.IsEmpty))
                return LocalizationCatalog.Lookup("ui.bank.inventory_full", language);
            return null;
        }

        // /itemQ replaces a mission counter. Granting a copy must only change the ordinary inventory.
        internal static string AdminGrantCommand(GameplayItemPresentation entry, int amount = 1) =>
            entry.ItemType == 19 ? $"/nano {entry.ItemId}" : $"/item {entry.ItemType} {entry.ItemId} {amount}";
    }
}
