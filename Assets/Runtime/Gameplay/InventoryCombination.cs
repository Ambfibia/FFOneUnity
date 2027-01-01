using System;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using UnityEngine;

namespace FFOne.Gameplay
{
    internal sealed class CrocRecipe
    {
        readonly int gender;
        internal readonly GameplayItemState Looks, Stats;
        internal string LooksError { get; private set; }
        internal string StatsError { get; private set; }
        internal long Cost { get; private set; }
        internal int Rank { get; private set; } = -1;
        internal bool Ready => Rank > 0;

        CrocRecipe(GameplayItemState looks, GameplayItemState stats, int gender)
        {
            Looks = looks;
            Stats = stats;
            this.gender = gender;
        }

        internal static bool CanSelect(GameplayItemState item) => !item.IsEmpty && item.MetadataComplete;

        internal static GameplayItemPresentation Appearance(GameplayUiCatalog catalog, GameplayItemState item, string language) =>
            item.AppearanceId != 0 ? catalog.Item(item.ItemType, item.AppearanceId, language) : null;

        internal bool CanCombine(GameplayUiState state)
        {
            bool Matches(GameplayItemState item) => item.Slot >= 0 && item.Slot < state.Inventory.Count &&
                item.Equals(state.Inventory[item.Slot]);
            return Ready && state.IsActive && state.Hp > 0 && state.Gender == gender && state.Taros >= Cost &&
                Matches(Looks) && Matches(Stats);
        }

        internal static CrocRecipe Evaluate(GameplayItemState looks, GameplayItemState stats, int gender,
            GameplayUiCatalog catalog, WorldTravelCatalog travel)
        {
            var recipe = new CrocRecipe(looks, stats, gender);
            // Retrobution prices a second combination by the preserved style, not its previous stats.
            GameplayItemPresentation Row(GameplayItemState item) => item.IsEmpty || item.ItemType is < 0 or > 3
                ? null : catalog.Item(item.ItemType, item.ItemId);
            var lookItem = Row(looks);
            var style = looks.AppearanceId != 0 ? Appearance(catalog, looks, "en") : lookItem;
            var attributes = Row(stats);
            var previousStyle = Appearance(catalog, stats, "en");
            if (!looks.IsEmpty && (lookItem == null || style == null || !looks.MetadataComplete))
                recipe.LooksError = "unsupported_item_type";
            else if (style != null && style.RequiredGender > 0 && style.RequiredGender != gender)
                recipe.LooksError = "look.gender_mismatch";
            if (!stats.IsEmpty && (attributes == null || !stats.MetadataComplete || stats.AppearanceId != 0 && previousStyle == null))
                recipe.StatsError = "unsupported_item_type";
            else if (attributes?.RequiredGuide > 0 || previousStyle?.RequiredGuide > 0)
                recipe.StatsError = "stats.guide_item";
            else if (attributes?.CashItem == true)
                recipe.StatsError = "stats.shop_item";

            if (style != null && attributes != null &&
                (looks.Slot == stats.Slot || looks.ItemType != stats.ItemType ||
                    looks.ItemType == 0 && WorldWeaponCatalog.Load().Find(style.ItemId)?.Mode != WorldWeaponCatalog.Load().Find(attributes.ItemId)?.Mode))
            {
                recipe.LooksError = "look.stats_type_mismatch";
                recipe.StatsError = "stats.style_type_mismatch";
            }
            if (recipe.LooksError != null || recipe.StatsError != null)
            {
                recipe.Rank = 0;
                return recipe;
            }
            if (style == null || attributes == null) return recipe;
            int gap = Math.Abs(style.Rarity - attributes.Rarity);
            if (!travel.Croc.TryGetValue(Math.Abs(style.RequiredLevel - attributes.RequiredLevel), out var odds) || gap >= odds.Rarity.Length)
            {
                recipe.Rank = 0;
                return recipe;
            }
            recipe.Cost = (long)style.BuyPrice * odds.LooksCost + (long)attributes.BuyPrice * odds.StatsCost;
            // The original indicator uses the grade. The server also applies the level factor for the roll.
            float grade = odds.Rarity[gap];
            recipe.Rank = grade < .1f ? 1 : grade < .3f ? 2 : grade < .7f ? 3 : grade < .9f ? 4 : 5;
            return recipe;
        }
    }

    internal sealed partial class InventoryActions
    {
        CrocRecipe combination;
        bool combinationFaulted;
        internal bool Combining => combination != null;
        internal Func<int, int, Task> CombineItems { private get; set; }
        internal event Action<CrocUpdate> Combined;

        internal async Task<bool> CombineAsync(CrocRecipe recipe)
        {
            if (CombineItems == null || combinationFaulted || Pending || UsePending || !recipe.CanCombine(session.Snapshot))
                return false;
            combination = recipe;
            deadline = Time.unscaledTime + 12;
            try { await CombineItems(recipe.Looks.Slot, recipe.Stats.Slot); }
            catch
            {
                if (combination != recipe) return false;
                FailCombination();
                throw;
            }
            return true;
        }

        void FailCombination()
        {
            combination = null;
            // No request ID is echoed. After an uncertain write, only re-entry makes retries safe.
            combinationFaulted = true;
        }

        internal void ApplyCombination(CrocUpdate reply, Action<GameplayUiState> publish)
        {
            // Standalone snapshots can replay shard state without an attached command transport.
            // Live sessions require an outstanding request even for error replies and duplicate frames.
            var request = combination;
            if (request == null ? CombineItems != null :
                reply.LooksSlot != request.Looks.Slot || reply.StatsSlot != request.Stats.Slot)
                throw new ProtocolException("Croc Pot reply does not match the selected slots.");

            // Hold the request while listeners refresh the two selected slots from the new bag.
            if (!reply.Failed) publish(session.Snapshot.WithCroc(reply));
            if (request == null || combination != request) return;
            combination = null;
            Combined?.Invoke(reply);
        }
    }
}
