using System;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string CrocArt = "ui/en/combi/";
        int crocCarried = -1, crocResult = -1;
        bool crocWaiting;
        string CrocText(string key) => LocalizationCatalog.Lookup("ui.combi." + key, language);

        sealed class CrocSide
        {
            public readonly Image Icon;
            public readonly VisualElement Background;
            public readonly Label Empty, Name, Level;
            public readonly Button Slot, Drop;

            public CrocSide(VisualElement panel, string id)
            {
                var root = FFView.RequireClass<VisualElement>(panel, "croc-" + id + "-selection");
                Icon = FFView.RequireClass<Image>(root, id + "-selected-icon");
                Empty = FFView.RequireClass<Label>(root, id + "-empty");
                Name = FFView.RequireClass<Label>(root, id + "-name");
                Level = FFView.RequireClass<Label>(root, id + "-level");
                Background = FFView.RequireClass<VisualElement>(root, id + "-back");
                AutoFit(Name);
                AutoFit(Level);
                Slot = FFView.RequireClass<Button>(root, "croc-" + id);
                Drop = FFView.RequireClass<Button>(root, "croc-" + id + "-drop");
            }
        }

        // Both backgrounds use the same three rating columns and four information rows.
        internal sealed class CrocDetails
        {
            readonly VisualElement ratings;
            readonly Label type, range, rarity, trade;
            readonly string language;

            public CrocDetails(VisualElement parent, string language)
            {
                this.language = language;
                var root = FFView.RequireClass<VisualElement>(parent, "croc-details");
                ratings = FFView.RequireClass<VisualElement>(root, "croc-ratings");
                Label Field(string role) => FFView.RequireClass<Label>(root, "croc-" + role);
                Field("status-heading").text = Copy("stats");
                Field("info-heading").text = Copy("info");
                Field("type-caption").text = Copy("info.type");
                Field("range-caption").text = Copy("info.range");
                Field("rarity-caption").text = Copy("info.rarity");
                Field("trade-caption").text = Copy("info.trade_availability");
                type = Field("type");
                range = Field("range");
                rarity = Field("rarity");
                trade = Field("trade");
            }

            string Copy(string key) => LocalizationCatalog.Lookup("ui.combi." + key, language);

            public void Bind(GameplayItemPresentation item, GameplayItemPresentation baseline)
            {
                bool ru = language == "ru";
                SetRating(ratings, "point", ru ? "Урон" : "Point", item.PointRating, baseline?.PointRating ?? 0);
                SetRating(ratings, "group", ru ? "По группе" : "Group", item.GroupRating, baseline?.GroupRating ?? 0);
                SetRating(ratings, "defense", ru ? "Защита" : "Defense", item.DefenseRating, baseline?.DefenseRating ?? 0);

                string Inventory(string key) => LocalizationCatalog.Lookup("ui.inventory." + key, language);
                string kind = item.ItemType switch { 0 => "weapon", 1 => "body", 2 => "legs", 3 => "shoes", _ => null };
                string quality = item.Rarity switch
                {
                    1 => "common", 2 => "uncommon", 3 => "rare", 4 => "ultra_rare", 5 => "amazing", _ => null
                };
                string unavailable = Copy("range.not_applicable");
                type.text = kind == null ? unavailable : Copy("type." + kind);
                range.text = item.AttackRange?.ToString("0.##") ?? unavailable;
                rarity.text = quality == null ? unavailable : Inventory("rarity." + quality);
                trade.text = Inventory(item.Tradable ? "popup.trade_value" : "popup.not_tradable");
            }
        }

        sealed class CrocView
        {
            public readonly CrocSide Looks, Stats;
            public readonly VisualElement Overlay, Wait, Success;
            public readonly Label Cost, Chance, LooksDescription, ResultName, ResultLevel, ResultDescription;
            public readonly Image LooksPreview, ResultIcon, WaitingNpc;
            public readonly CrocDetails PreviewDetails, ResultDetails;
            public readonly Button Clear, Combine;
            public GameplayNpcPortrait WaitingPortrait;

            public CrocView(VisualElement panel, VisualElement overlay, string language)
            {
                Looks = new CrocSide(panel, "looks");
                Stats = new CrocSide(panel, "stats");
                Overlay = overlay;
                Wait = FFView.RequireClass<VisualElement>(overlay, "croc-wait");
                Success = FFView.RequireClass<VisualElement>(overlay, "croc-success");
                WaitingNpc = FFView.RequireClass<Image>(Wait, "croc-waiting-npc");
                Cost = FFView.RequireClass<Label>(panel, "croc-cost");
                Chance = FFView.RequireClass<Label>(panel, "croc-chance");
                LooksPreview = FFView.RequireClass<Image>(panel, "looks-preview-icon");
                LooksDescription = FFView.RequireClass<Label>(panel, "looks-description");
                PreviewDetails = new CrocDetails(panel, language);
                ResultDetails = new CrocDetails(Success, language);
                ResultName = FFView.RequireClass<Label>(Success, "result-name");
                ResultLevel = FFView.RequireClass<Label>(Success, "croc-result-level");
                ResultDescription = FFView.RequireClass<Label>(Success, "croc-result-description");
                ResultIcon = FFView.RequireClass<Image>(Success, "result-icon");
                AutoFit(LooksDescription);
                AutoFit(ResultName);
                AutoFit(ResultLevel);
                AutoFit(ResultDescription);
                AutoFit(Chance);
                Clear = FFView.RequireClass<Button>(panel, "croc-clear");
                Combine = FFView.RequireClass<Button>(panel, "croc-combine");
            }
        }

        VisualElement BuildCrocView()
        {
            var root = FFView.InstantiateClass("ui/views/Retrobution/Inventory", "inventory-screen");
            root.AddToClassList("croc-view");
            BindInventory(root, false, () => { if (!TravelBusy) Windows.Close(); }, true);
            FFView.RequireClass<VisualElement>(root, "inventory-character").RemoveFromHierarchy();
            FFView.RequireClass<Button>(root, "inventory-nanos-tab").SetEnabled(false);

            var shell = FFView.RequireClass<VisualElement>(root, "inventory-window");
            var template = FFView.RequireClass<TemplateContainer>(root, "croc-workshop-template");
            var panel = FFView.RequireClass<VisualElement>(template, "croc-panel");
            var overlay = FFView.RequireClass<VisualElement>(template, "croc-overlay");
            shell.Add(panel);
            shell.Add(overlay);
            template.RemoveFromHierarchy();
            var view = new CrocView(panel, overlay, language);
            panel.userData = view;
            BindServicePortrait(FFView.RequireClass<Image>(panel, "croc-npc"), 143, 128, 1.3f, .55f, -20);

            void Localize(VisualElement parent, string role, string key, bool upper = true)
            {
                var label = FFView.RequireClass<Label>(parent, role);
                var value = CrocText(key);
                label.text = upper ? FFStyle.Caption(value) : value;
                AutoFit(label);
            }

            Localize(panel, "croc-title", "title");
            Localize(panel, "croc-intro", "intro", false);
            Localize(panel, "croc-style-caption", "style");
            Localize(panel, "croc-stats-caption", "stats");
            Localize(panel, "croc-new", "new_combined_item");
            Localize(panel, "croc-taros", "taros");
            Localize(panel, "croc-chance-title", "chance.title");
            view.Looks.Empty.text = CrocText("look.empty");
            view.Stats.Empty.text = CrocText("stats.empty");
            Localize(overlay, "croc-result-title", "success.hooray");
            Localize(overlay, "croc-result-message", "success.message", false);

            void ApplySelection(bool style)
            {
                if (interactionSuspended || prompt != null || TravelBusy || crocResult != -1) return;
                if (crocCarried >= 0 && !CanSelectForCroc(session.Snapshot.Inventory[crocCarried])) return;
                if (style) { looksSlot = crocCarried; if (looksSlot >= 0 && statsSlot == looksSlot) statsSlot = -1; }
                else { statsSlot = crocCarried; if (statsSlot >= 0 && looksSlot == statsSlot) looksSlot = -1; }
                crocCarried = -1;
                playSound?.Invoke("button");
                RefreshCroc(root);
            }

            void BindDrop(Button button, bool style)
            {
                button.userData = style;
                button.clicked += () => ApplySelection(style);
            }
            BindDrop(view.Looks.Slot, true);
            BindDrop(view.Looks.Drop, true);
            BindDrop(view.Stats.Slot, false);
            BindDrop(view.Stats.Drop, false);

            void BindAction(Button button, string key, Action clicked)
            {
                button.text = FFStyle.Caption(CrocText(key));
                button.clicked += clicked;
                AutoFit(button);
            }
            BindAction(view.Clear, "clear_all", () =>
            {
                looksSlot = statsSlot = crocCarried = -1;
                playSound?.Invoke("button");
                RefreshCroc(root);
            });
            BindAction(view.Combine, "combine", ConfirmCroc);
            BindAction(FFView.RequireClass<Button>(overlay, "combine-more"), "success.combine_more", () => ResetCrocResult(root));
            BindAction(FFView.RequireClass<Button>(overlay, "my-stuff"), "success.go_to_my_stuff", () => Windows.Open(GameplayWindow.Inventory));
            foreach (var bagItem in session.Snapshot.Inventory)
            {
                int index = bagItem.Slot;
                var button = InventoryBagSlot(root, index);
                void Carry()
                {
                    if (!interactionSuspended && prompt == null && !TravelBusy && crocResult == -1 &&
                        CanSelectForCroc(session.Snapshot.Inventory[index])) crocCarried = index;
                }
                button.clicked += Carry;
                button.RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button == 0 && button.enabledInHierarchy) Carry();
                }, TrickleDown.TrickleDown);
                button.RegisterCallback<PointerUpEvent>(e =>
                {
                    if (e.button != 0 || crocCarried != index || !button.HasPointerCapture(e.pointerId)) return;
                    for (var target = root.panel?.Pick(e.position); target != null && root.Contains(target); target = target.parent)
                    {
                        if (target == button) return;
                        if (target is Button dest && dest.userData is bool style) { ApplySelection(style); return; }
                    }
                    crocCarried = -1;
                }, TrickleDown.TrickleDown);
            }
            RefreshCroc(root);
            return root;
        }

        static bool CanSelectForCroc(GameplayItemState item) =>
            !item.IsEmpty && item.MetadataComplete && item.ItemType is >= 0 and <= 3;

        internal static GameplayItemPresentation CrocAppearance(GameplayUiCatalog catalog, GameplayItemState item, string language)
        {
            int appearance = (int)((uint)item.Option >> 16);
            return !item.IsEmpty && item.ItemType is >= 0 and <= 3 && appearance != 0
                ? catalog.Item(item.ItemType, appearance, language) : null;
        }

        Texture2D CrocAppearanceIcon(GameplayUiCatalog catalog, GameplayItemState item) =>
            Texture(CrocAppearance(catalog, item, language)?.IconAddress);

        void RefreshCrocInventory(GameplayUiState before, GameplayUiState after)
        {
            if (!crocView || Windows.Current != GameplayWindow.Travel) return;
            bool inventoryChanged = !ReferenceEquals(before.Inventory, after.Inventory);
            if (!inventoryChanged && before.Taros == after.Taros) return;
            if (!TravelBusy && inventoryChanged)
            {
                bool Replaced(int slot) => slot >= 0 && !before.Inventory[slot].Equals(after.Inventory[slot]);
                if (Replaced(looksSlot)) looksSlot = -1;
                if (Replaced(statsSlot)) statsSlot = -1;
                if (Replaced(crocCarried)) crocCarried = -1;
            }
            RefreshTravel();
        }

        bool CrocRecipe(out long cost, out float chance)
        {
            cost = 0; chance = 0;
            if (looksSlot < 0 || statsSlot < 0 || looksSlot == statsSlot) return false;
            var a = session.Snapshot.Inventory[looksSlot]; var b = session.Snapshot.Inventory[statsSlot];
            if (!CanSelectForCroc(a) || !CanSelectForCroc(b) || a.ItemType != b.ItemType) return false;
            var catalog = GameplayUiCatalog.Load();
            var look = catalog.Item(a.ItemType, a.ItemId); var stat = catalog.Item(b.ItemType, b.ItemId);
            if (look == null || stat == null || !travelCatalog.Croc.TryGetValue(Math.Abs(look.RequiredLevel - stat.RequiredLevel), out var odds)) return false;
            int gap = Math.Abs(look.Rarity - stat.Rarity);
            if (gap >= odds.Rarity.Length) return false;
            cost = (long)look.BuyPrice * odds.LooksCost + (long)stat.BuyPrice * odds.StatsCost;
            chance = odds.Base * odds.Rarity[gap] * 100; return true;
        }

        void ConfirmCroc()
        {
            if (!TravelAvailable || !CrocRecipe(out var cost, out _) || session.Snapshot.Taros < cost) return;
            int style = looksSlot, stats = statsSlot;
            var a = session.Snapshot.Inventory[style]; var b = session.Snapshot.Inventory[stats];
            string[] lines = CrocText("modal.attempt_confirmation").Split(new[] {'\n'}, 2);
            ShowPrompt(lines[0], lines.Length == 2 ? lines[1] : "", null, unused => {
                if (Windows.Current != GameplayWindow.Travel || !crocView || looksSlot != style || statsSlot != stats ||
                    !a.Equals(session.Snapshot.Inventory[style]) || !b.Equals(session.Snapshot.Inventory[stats]) ||
                    !CrocRecipe(out var updated, out _) || updated > session.Snapshot.Taros) return Task.CompletedTask;
                return WaitForCroc(style, stats, a, b);
            }, null, CrocArt + "npc-icon");
        }

        GameplayNpcPortrait BindServicePortrait(Image surface, int width, int height, float distance, float elevation, float angle)
        {
            int id = travelNpc?.Id ?? 0;
            return id == 0 ? null : new GameplayNpcPortrait(surface, () => ResolveServiceNpc?.Invoke(id), width, height, distance, elevation, angle);
        }

        async Task WaitForCroc(int style, int stats, GameplayItemState first, GameplayItemState second)
        {
            crocWaiting = true;
            try
            {
                // GameplayPrompt normally stays open until its asynchronous action finishes.
                prompt?.Dispose();
                RefreshTravel();
                float end = Time.time + 4;
                while (!disposed && Windows.Current == GameplayWindow.Travel && Time.time <= end)
                { if (travelToken.IsCancellationRequested) return; await Task.Yield(); }
            }
            finally { crocWaiting = false; }
            if (disposed || Windows.Current != GameplayWindow.Travel || !crocView) return;
            if (first.Equals(session.Snapshot.Inventory[style]) && second.Equals(session.Snapshot.Inventory[stats]) &&
                CrocRecipe(out var cost, out _) && cost <= session.Snapshot.Taros)
                await BeginTravel(ProtocolCroc.Ok, () => travelClient.CombineItemsAsync(style, stats, travelToken));
            RefreshTravel();
        }

        void ResetCrocResult(VisualElement root)
        {
            crocResult = -1;
            RefreshCroc(root);
        }

        void RefreshCroc(VisualElement root)
        {
            var panel = root.Q(className: "croc-panel");
            if (panel?.userData is not CrocView view) return;
            var catalog = GameplayUiCatalog.Load();
            string Level(GameplayItemPresentation item) =>
                item == null ? "" : CrocText("item.level").Replace("{level}", item.RequiredLevel.ToString());

            void BindDetails(CrocDetails details, GameplayItemPresentation item)
            {
                var old = session.Snapshot.Equipment[item.ItemType];
                details.Bind(item, old.IsEmpty ? null : catalog.Item(old.ItemType, old.ItemId, language));
            }

            GameplayItemPresentation Detail(CrocSide side, int slot, bool looks)
            {
                var state = slot < 0 ? default : session.Snapshot.Inventory[slot];
                var item = state.IsEmpty ? null : catalog.Item(state.ItemType, state.ItemId, language);
                var display = looks ? CrocAppearance(catalog, state, language) ?? item : item;
                side.Icon.image = Texture(display?.IconAddress) ?? Texture(item?.IconAddress);
                side.Empty.EnableInClassList("croc-hidden", item != null);
                side.Background.EnableInClassList("croc-hidden", item == null);
                side.Name.text = display?.Name ?? "";
                side.Level.text = Level(item);
                side.Drop.tooltip = side.Slot.tooltip = display?.Description ?? "";
                return display;
            }

            var appearance = Detail(view.Looks, looksSlot, true);
            view.LooksPreview.image = view.Looks.Icon.image;
            view.LooksDescription.text = appearance?.Description ?? "";
            var stats = Detail(view.Stats, statsSlot, false);
            if (stats != null) BindDetails(view.PreviewDetails, stats);
            bool recipe = CrocRecipe(out long cost, out float chance);
            view.Cost.text = cost.ToString();
            string rank = !recipe ? looksSlot >= 0 && statsSlot >= 0 ? "not_possible" : "not_ready" :
                chance < 10 ? "very_low" : chance < 30 ? "low" : chance < 70 ? "medium" : chance < 90 ? "good" : "very_good";
            view.Chance.text = CrocText("chance." + rank);
            FitTree(panel);
            view.Combine.SetEnabled(!TravelBusy && recipe && session.Snapshot.Taros >= cost);
            view.Clear.SetEnabled(!TravelBusy && (looksSlot >= 0 || statsSlot >= 0));
            var bag = FindInventorySlots(root).Bag;
            foreach (var item in session.Snapshot.Inventory)
            {
                BindInventoryBagItem(root, item, catalog, false);
                var slot = bag[item.Slot];
                if (!item.IsEmpty && !slot.Icon.image)
                    slot.Count.text = item.Quantity > 1 ? $"#{item.ItemId} ×{item.Quantity}" : $"#{item.ItemId}";
                slot.Button.SetEnabled(!TravelBusy && CanSelectForCroc(item));
            }

            bool waiting = crocWaiting || travelPending == ProtocolCroc.Ok;
            view.Overlay.EnableInClassList("croc-hidden", !waiting && crocResult == -1);
            view.Wait.EnableInClassList("croc-hidden", !waiting);
            view.Success.EnableInClassList("croc-hidden", waiting || crocResult < 0);
            if (waiting)
            {
                view.WaitingPortrait ??= BindServicePortrait(view.WaitingNpc, 357, 384, 2.2f, .42f, 0);
                return;
            }
            view.WaitingPortrait?.Dispose();
            view.WaitingPortrait = null;
            if (crocResult == -1) return;
            if (crocResult == -2)
            {
                string[] lines = CrocText("modal.combination_failed").Split(new[] {'\n'}, 2);
                ShowPrompt(lines[0], lines.Length == 2 ? lines[1] : "", null,
                    _ => { ResetCrocResult(root); return Task.CompletedTask; },
                    () => { ResetCrocResult(root); return Task.CompletedTask; }, CrocArt + "npc-icon");
                return;
            }
            var post = session.Snapshot.Inventory[crocResult];
            var row = catalog.Item(post.ItemType, post.ItemId, language);
            var result = CrocAppearance(catalog, post, language) ?? row;
            view.ResultIcon.image = Texture(result?.IconAddress) ?? Texture(row?.IconAddress);
            view.ResultName.text = result?.Name ?? "";
            view.ResultLevel.text = Level(row);
            view.ResultDescription.text = result?.Description ?? "";
            if (row != null) BindDetails(view.ResultDetails, row);
            FitTree(view.Success);
        }
    }
}
