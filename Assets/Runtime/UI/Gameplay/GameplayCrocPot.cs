using System;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string CrocArt = "ui/en/combi/";
        int crocCarried = -1;
        CrocUpdate crocResult;
        bool crocWaiting;
        bool CrocInProgress => Windows.Current == GameplayWindow.Travel && crocView &&
            (crocWaiting || travelPending == ProtocolCroc.Ok);
        string CrocText(string key) => LocalizationCatalog.Lookup("ui.combi." + key, language);

        sealed class CrocSide
        {
            public readonly Image Icon;
            public readonly VisualElement Background, Badge, Error;
            public readonly Label ErrorCopy;
            public readonly Label Empty, Level;
            public readonly Button Slot, Drop;

            public CrocSide(VisualElement panel, string id)
            {
                var root = FFView.RequireClass<VisualElement>(panel, "croc-" + id + "-selection");
                Icon = FFView.RequireClass<Image>(root, id + "-selected-icon");
                Empty = FFView.RequireClass<Label>(root, id + "-empty");
                Badge = FFView.RequireClass<VisualElement>(root, id + "-badge");
                Error = FFView.RequireClass<VisualElement>(root, id + "-error");
                ErrorCopy = FFView.RequireClass<Label>(Error, "croc-error-copy");
                AutoFit(ErrorCopy);
                AutoFit(Empty);
                Level = FFView.RequireClass<Label>(root, id + "-level");
                Background = FFView.RequireClass<VisualElement>(root, id + "-back");

                AutoFit(Level);
                Slot = FFView.RequireClass<Button>(root, "croc-" + id);
                Drop = FFView.RequireClass<Button>(root, "croc-" + id + "-drop");
            }
        }

        // Both backgrounds use the same three rating columns and four information rows.
        internal sealed class CrocDetails
        {
            readonly VisualElement ratings;
            readonly Label type, range, rarity, trade, rangeCaption;
            readonly string language;
            readonly bool inventoryPopup;

            public CrocDetails(VisualElement parent, string language, bool inventoryPopup = false)
            {
                this.language = language;
                this.inventoryPopup = inventoryPopup;
                var root = FFView.RequireClass<VisualElement>(parent, "croc-details");
                ratings = FFView.RequireClass<VisualElement>(root, "croc-ratings");
                Label Field(string role) => FFView.RequireClass<Label>(root, "croc-" + role);
                Field("status-heading").text = Copy("stats");
                Field("info-heading").text = inventoryPopup ? Inventory("popup.info") : Copy("info");
                Field("type-caption").text = Copy("info.type");
                rangeCaption = Field("range-caption");
                rangeCaption.text = Copy("info.range");
                Field("rarity-caption").text = inventoryPopup ? Inventory("popup.rarity") : Copy("info.rarity");
                Field("trade-caption").text = Copy("info.trade_availability");
                type = Field("type");
                range = Field("range");
                rarity = Field("rarity");
                trade = Field("trade");
            }

            string Copy(string key) => LocalizationCatalog.Lookup("ui.combi." + key, language);
            string Inventory(string key) => LocalizationCatalog.Lookup("ui.inventory." + key, language);

            public void Bind(GameplayItemPresentation item, GameplayItemPresentation baseline)
            {
                SetRating(ratings, "point", LocalizationCatalog.Lookup("ui.croc_pot.point", language), item.PointRating, baseline?.PointRating ?? (inventoryPopup ? 0 : item.PointRating));
                SetRating(ratings, "group", LocalizationCatalog.Lookup("ui.croc_pot.group", language), item.GroupRating, baseline?.GroupRating ?? (inventoryPopup ? 0 : item.GroupRating));
                SetRating(ratings, "defense", LocalizationCatalog.Lookup("ui.croc_pot.defense", language), item.DefenseRating, baseline?.DefenseRating ?? (inventoryPopup ? 0 : item.DefenseRating));

                string kind = item.ItemType switch { 0 => "weapon", 1 => "body", 2 => "legs", 3 => "shoes", _ => null };
                string quality = item.Rarity switch
                {
                    1 => "common", 2 => "uncommon", 3 => "rare", 4 => "ultra_rare", 5 => "amazing", _ => null
                };
                string unavailable = Copy("range.not_applicable");
                type.text = item.ItemType switch
                {
                    4 => LocalizationCatalog.Lookup("ui.croc_pot.head", language),
                    5 => LocalizationCatalog.Lookup("ui.croc_pot.face", language),
                    6 => LocalizationCatalog.Lookup("ui.croc_pot.back", language),
                    10 => LocalizationCatalog.Lookup("ui.croc_pot.vehicle", language),
                    _ => kind == null ? unavailable : Copy("type." + kind)
                };
                range.text = item.AttackRange?.ToString("0.##") ?? unavailable;
                rarity.text = quality == null ? unavailable : Inventory("rarity." + quality);
                trade.text = Inventory(inventoryPopup && item.Tradable ? "popup.trade_value" : "popup.not_tradable");
                if (inventoryPopup) BindInventoryInfo(item);
                else if (item.ItemType == 0 && WorldWeaponCatalog.Load().Find(item.ItemId) is { } weapon)
                {
                    // cnCombiMode uses its own distance groups, different from the inventory popup.
                    range.text = weapon.EquipType switch
                    {
                        0 or 1 or 2 or 3 or 7 or 8 => Copy("range.short"),
                        5 or 6 or 9 or 10 => Copy("range.medium"),
                        4 or 11 => Copy("range.long"),
                        _ => (1f / weapon.Delay).ToString("0.00")
                    };
                }
            }

            void BindInventoryInfo(GameplayItemPresentation item)
            {
                // cnItemDisplayInfo.SetData selects weapon type by target mode,
                // but the displayed distance category comes from the held model.
                if (item.ItemType == 0 && WorldWeaponCatalog.Load().Find(item.ItemId) is { } weapon)
                {
                    string weaponType = weapon.Mode switch
                    {
                        1 => "melee", 2 => "pistol", 3 => "shattergun", 4 => "rifle", 5 => "rocket", 6 => "thrown", _ => null
                    };
                    if (weaponType != null) type.text = Inventory("weapon_type." + weaponType);
                    range.text = weapon.EquipType switch
                    {
                        0 or 1 or 6 => Inventory("range.short"),
                        3 or 4 or 5 or 8 or 9 or 10 => Inventory("range.medium"),
                        2 or 7 or 11 => Inventory("range.long"),
                        _ => range.text
                    };
                }
                bool vehicle = item.ItemType == 10;
                rangeCaption.text = Inventory(vehicle ? "popup.speed" : "popup.range");
                if (vehicle) range.text = LocalizationCatalog.Lookup("ui.croc_pot.class", language).WithPrefix(item.VehicleSpeed.ToString());
                range.EnableInClassList("inventory-range--unavailable", !vehicle && !item.AttackRange.HasValue);
                trade.EnableInClassList("inventory-trade--allowed", item.Tradable);
            }
        }

        sealed class CrocView
        {
            public readonly CrocSide Looks, Stats;
            public readonly VisualElement Shell, Overlay, Wait, Success;
            public readonly Label Cost, Chance, LooksDescription, ResultName, ResultLevel, ResultDescription;
            public readonly Image LooksPreview, ResultIcon, WaitingNpc;
            public readonly CrocDetails PreviewDetails, ResultDetails;
            public readonly Button Clear, Combine;
            public readonly VisualElement PreviewBadge;
            public readonly Label LooksName, ChanceNumber;
            public readonly CrocModel Model;
            public string ChanceClass;

            public CrocView(VisualElement panel, VisualElement overlay, string language)
            {
                Looks = new CrocSide(panel, "looks");
                Stats = new CrocSide(panel, "stats");
                Shell = panel.parent;
                Overlay = overlay;
                Wait = FFView.RequireClass<VisualElement>(overlay, "croc-wait");
                Success = FFView.RequireClass<VisualElement>(overlay, "croc-success");
                WaitingNpc = FFView.RequireClass<Image>(Wait, "croc-waiting-npc");
                Model = new CrocModel(FFView.RequireClass<Image>(panel, "croc-npc"), WaitingNpc);
                PreviewBadge = FFView.RequireClass<VisualElement>(panel, "croc-preview-badge");
                LooksName = FFView.RequireClass<Label>(panel, "looks-name");
                AutoFit(LooksName);
                ChanceNumber = FFView.RequireClass<Label>(panel, "croc-chance-number");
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
            root.EnableInClassList("croc-ru", language == "ru");
            BindInventory(root, false, () => CloseWindow(), true);
            FFView.RequireClass<VisualElement>(root, "inventory-character").RemoveFromHierarchy();
            FFView.RequireClass<Button>(root, "inventory-nanos-tab").SetEnabled(false);

            var shell = FFView.RequireClass<VisualElement>(root, "inventory-window");
            var template = FFView.RequireClass<TemplateContainer>(root, "croc-workshop-template");
            var panel = FFView.RequireClass<VisualElement>(template, "croc-panel");
            var overlay = FFView.RequireClass<VisualElement>(template, "croc-overlay");
            shell.Add(panel);
            root.Add(overlay);
            template.RemoveFromHierarchy();
            var view = new CrocView(panel, overlay, language);
            panel.userData = view;
            FFView.RequireClass<Label>(overlay, "croc-wait-label").text = T("ui.croc_pot.attempting_combination");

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

            void BindAction(Button button, string key, Action clicked)
            {
                button.text = FFStyle.Caption(CrocText(key));
                button.clicked += clicked;
                AutoFit(button);
            }

            BindCrocInput(root, view);
            BindAction(view.Clear, "clear_all", () =>
            {
                playSound?.Invoke("button");
                ClearCroc(root);
            });
            BindAction(view.Combine, "combine", ConfirmCroc);
            BindAction(FFView.RequireClass<Button>(overlay, "combine-more"), "success.combine_more", () => ClearCroc(root));
            BindAction(FFView.RequireClass<Button>(overlay, "my-stuff"), "success.go_to_my_stuff", () => Windows.Open(GameplayWindow.Inventory));
            RefreshCroc(root);
            return root;
        }

        void ResetCroc()
        {
            looksSlot = statsSlot = crocCarried = -1;
            crocResult = null;
        }

        void ClearCroc(VisualElement root)
        {
            ResetCroc();
            RefreshCroc(root);
        }

        void BindCrocInput(VisualElement root, CrocView view)
        {
            var slots = FindInventorySlots(root);
            var bag = FFView.RequireClass<VisualElement>(root, "inventory-grid");
            var equipment = FFView.RequireClass<VisualElement>(root, "equipment-panel");
            bool Editable() => !interactionSuspended && prompt == null && !TravelBusy && crocResult == null;
            void Place(int index, bool style)
            {
                if (!Editable() || index >= 0 && !CanSelectForCroc(session.Snapshot.Inventory[index])) return;
                if (style)
                {
                    looksSlot = index;
                    if (index == statsSlot) statsSlot = -1;
                }
                else
                {
                    statsSlot = index;
                    if (index == looksSlot) looksSlot = -1;
                }
                crocCarried = -1;
                playSound?.Invoke("button");
                RefreshCroc(root);
            }

            bool Over(VisualElement target, VisualElement hit) => hit != null && (hit == target || target.Contains(hit));
            void BindDrag(Button button, Image icon, Func<int> source, bool equipped = false)
            {
                button.RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button != 0 || dragOwner != null || !button.enabledInHierarchy || !Editable()) return;
                    int index = source();
                    if (index < 0) return;
                    dragOwner = button;
                    dragPointer = e.pointerId;
                    dragStart = e.position;
                    dragSource = (equipped ? ItemContainer.Equipment : ItemContainer.Inventory, index);
                    button.CapturePointer(e.pointerId);
                }, TrickleDown.TrickleDown);
                button.RegisterCallback<PointerMoveEvent>(e =>
                {
                    if (dragOwner != button || dragPointer != e.pointerId || !Editable()) return;
                    if (dragImage == null && Vector2.Distance(dragStart, e.position) < 4) return;
                    UpdateItemDragPreview(button, icon, e.position);
                }, TrickleDown.TrickleDown);
                button.RegisterCallback<PointerUpEvent>(e =>
                {
                    if (e.button != 0 || dragOwner != button || dragPointer != e.pointerId || !dragSource.HasValue) return;
                    int from = dragSource.Value.slot;
                    var hit = root.panel?.Pick(e.position);
                    bool dragged = dragImage != null || Vector2.Distance(dragStart, e.position) >= 4;
                    CancelItemDrag();
                    if (!dragged || !Editable() || Over(button, hit) || from != source()) return;
                    crocCarried = -1;
                    bool style = Over(view.Looks.Slot, hit) || Over(view.Looks.Drop, hit);
                    bool stats = Over(view.Stats.Slot, hit) || Over(view.Stats.Drop, hit);
                    if (style || stats)
                    {
                        if (equipped) CrocMessage(CrocText("modal.equipped_item"));
                        else Place(from, style);
                    }
                    else if (Over(equipment, hit) && !equipped)
                        CrocEquipmentWarning(259);
                    else if (Over(bag, hit))
                    {
                        if (equipped) CrocEquipmentWarning(258);
                        else if (from == looksSlot || from == statsSlot) Place(-1, from == looksSlot);
                    }
                }, TrickleDown.TrickleDown);
                button.RegisterCallback<PointerCancelEvent>(e =>
                {
                    if (dragOwner == button && dragPointer == e.pointerId) CancelItemDrag();
                }, TrickleDown.TrickleDown);
                button.RegisterCallback<PointerCaptureOutEvent>(e =>
                {
                    if (dragOwner == button && dragPointer == e.pointerId) CancelItemDrag();
                });
            }

            void BindSide(CrocSide side, bool style)
            {
                foreach (var button in new[] { side.Slot, side.Drop })
                {
                    button.clicked += () => Place(crocCarried, style);
                    BindDrag(button, side.Icon, () => style ? looksSlot : statsSlot);
                }
            }
            BindSide(view.Looks, true);
            BindSide(view.Stats, false);
            foreach (var item in session.Snapshot.Inventory)
            {
                int index = item.Slot;
                var button = slots.Bag[index].Button;
                button.clicked += () =>
                {
                    if (Editable() && CanSelectForCroc(session.Snapshot.Inventory[index])) crocCarried = index;
                };
                BindDrag(button, slots.Bag[index].Icon, () => index);
            }
            foreach (var slot in slots.Equipment)
            {
                var button = slot.Button;
                button.clicked += () =>
                {
                    if (Editable() && button.userData is GameplayItemState { IsEmpty: false }) CrocMessage(CrocText("modal.equipped_item"));
                };
                BindDrag(button, slot.Icon, () => button.userData is GameplayItemState item && !item.IsEmpty ? item.Slot : -1, true);
            }
        }

        static bool CanSelectForCroc(GameplayItemState item) => !item.IsEmpty && item.MetadataComplete;

        internal static GameplayItemPresentation CrocAppearance(GameplayUiCatalog catalog, GameplayItemState item, string language) =>
            item.AppearanceId != 0 ? catalog.Item(item.ItemType, item.AppearanceId, language) : null;

        void RefreshCrocInventory(GameplayUiState before, GameplayUiState after)
        {
            if (!crocView || Windows.Current != GameplayWindow.Travel) return;
            bool inventoryChanged = !ReferenceEquals(before.Inventory, after.Inventory);
            if (!inventoryChanged && before.Taros == after.Taros) return;
            if (!TravelBusy && inventoryChanged)
            {
                CancelItemDrag();
                bool Replaced(int slot) => slot >= 0 && !before.Inventory[slot].Equals(after.Inventory[slot]);
                if (Replaced(looksSlot)) looksSlot = -1;
                if (Replaced(statsSlot)) statsSlot = -1;
                if (Replaced(crocCarried)) crocCarried = -1;
            }
            RefreshTravel();
        }

        // The two preview cameras in cnCombiMode share the Croc Pot actor, not the shopkeeper.
        sealed class CrocModel
        {
            readonly Image preview, cooking;
            NativeModelAssets.Request request;
            GameObject actor;
            NativeNpcAnimator animator;
            GameplayNpcPortrait portrait;
            bool waiting;

            public CrocModel(Image preview, Image cooking)
            {
                this.preview = preview;
                this.cooking = cooking;
                preview.RegisterCallback<AttachToPanelEvent>(_ => Attach());
                preview.RegisterCallback<DetachFromPanelEvent>(_ => Release());
                if (preview.panel != null) Attach();
            }

            void Attach()
            {
                if (!Application.isPlaying || request != null) return;
                request = NativeModelAssets.LoadAsync(WorldNpcCatalog.Load().Find(3219).Model);
                preview.schedule.Execute(Load).Every(16).Until(() => request == null || request.isDone && actor);
            }

            void Load()
            {
                if (request == null || !request.isDone || actor) return;
                if (request.asset is not GameObject prefab)
                {
                    Release();
                    Debug.LogError("Croc Pot preview model could not load.");
                    return;
                }
                actor = UnityEngine.Object.Instantiate(prefab, new Vector3(0, -5100, 0), Quaternion.identity);
                actor.hideFlags = HideFlags.HideAndDontSave;
                foreach (var collider in actor.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                animator = actor.GetComponentInChildren<NativeNpcAnimator>();
                Present();
            }

            public void SetWaiting(bool value)
            {
                if (waiting == value) return;
                waiting = value;
                if (actor) Present();
            }

            void Present()
            {
                portrait?.Dispose();
                portrait = waiting
                    ? new GameplayNpcPortrait(cooking, () => actor.transform, 357, 384, 2.2f, .42f, 0)
                    : new GameplayNpcPortrait(preview, () => actor.transform, 143, 128, 1.3f, .55f, -20);
                if (animator) animator.Play(waiting ? "in_make_out" : "stand1", !waiting, .2f, true);
            }

            void Release()
            {
                portrait?.Dispose();
                portrait = null;
                if (actor) UnityEngine.Object.Destroy(actor);
                actor = null;
                animator = null;
                request?.Dispose();
                request = null;
            }
        }

        internal sealed class CrocRecipe
        {
            public string LooksError, StatsError;
            public long Cost;
            public int Rank = -1;
            public bool Ready => Rank > 0;
        }

        internal static CrocRecipe EvaluateCroc(GameplayItemState looks, GameplayItemState stats, int gender,
            GameplayUiCatalog catalog, WorldTravelCatalog travel)
        {
            var recipe = new CrocRecipe();
            // Retrobution prices a second combination by the preserved style, not its previous stats.
            GameplayItemPresentation Row(GameplayItemState item) => item.IsEmpty || item.ItemType is < 0 or > 3
                ? null : catalog.Item(item.ItemType, item.ItemId);
            var lookItem = Row(looks);
            var style = looks.AppearanceId != 0 ? CrocAppearance(catalog, looks, "en") : lookItem;
            var attributes = Row(stats);
            var previousStyle = CrocAppearance(catalog, stats, "en");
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

        GameplayItemState CrocItem(int slot) => slot < 0 ? default : session.Snapshot.Inventory[slot];

        CrocRecipe CurrentRecipe() => EvaluateCroc(CrocItem(looksSlot), CrocItem(statsSlot),
            session.Snapshot.Gender, GameplayUiCatalog.Load(), travelCatalog);

        void CrocEquipmentWarning(int messageId) =>
            CrocMessage(LocalizationCatalog.Lookup($"content.tabledata.message.message.{messageId}.sz_string", language));

        void CrocMessage(string message, bool returned = false)
        {
            bool hasTitle = message.Contains('\n');
            var dialog = new GameplayPrompt(layers.Host(UiLayer.Dialog), hasTitle ? message.MessagePart(0) : CrocText("title"),
                hasTitle ? message.MessagePart(1) : message, language == "ru", null, _ => Task.CompletedTask, null,
                text => Error?.Invoke(text), playSound, CrocArt + "npc-icon", acknowledgementOnly: true);
            if (returned)
            {
                var catalog = GameplayUiCatalog.Load();
                dialog.View.AddToClassList("gameplay-prompt--returned");
                void Bind(string role, GameplayItemState item)
                {
                    var image = FFView.RequireClass<Image>(dialog.View, "gameplay-prompt-" + role);
                    image.image = Texture(catalog.Item(item, language)?.IconAddress);
                    image.EnableInClassList("gameplay-prompt-combined-item", item.AppearanceId != 0);
                }
                Bind("look", CrocItem(looksSlot));
                Bind("stats", CrocItem(statsSlot));
                dialog.Closed += () =>
                {
                    if (!disposed && Windows.Current == GameplayWindow.Travel && crocView && crocResult is { Combined: false })
                        ClearCroc(Windows.View);
                };
            }
            TrackPrompt(dialog);
        }

        void ConfirmCroc()
        {
            if (prompt != null || !TravelAvailable || crocResult != null) return;
            var recipe = CurrentRecipe();
            if (!recipe.Ready) return;
            if (session.Snapshot.Taros < recipe.Cost)
            {
                CrocMessage(CrocText("modal.not_enough_taros"));
                return;
            }
            int style = looksSlot, stats = statsSlot;
            var a = CrocItem(style);
            var b = CrocItem(stats);
            string[] lines = CrocText("modal.attempt_confirmation").Split(new[] { '\n' }, 2);
            ShowPrompt(lines[0], lines.Length == 2 ? lines[1] : "", null, unused =>
            {
                if (Windows.Current != GameplayWindow.Travel || !crocView || looksSlot != style || statsSlot != stats ||
                    !a.Equals(CrocItem(style)) || !b.Equals(CrocItem(stats)) || !TravelAvailable || recipe.Cost > session.Snapshot.Taros)
                    return Task.CompletedTask;
                return WaitForCroc(style, stats, a, b);
            }, null, CrocArt + "npc-icon");
            var confirm = FFView.RequireClass<Button>(prompt.View, "gameplay-prompt-confirm");
            confirm.text = FFStyle.Caption(LocalizationCatalog.Lookup("ui.common.continue", language));
            AutoFit(confirm);
        }

        GameplayNpcPortrait BindServicePortrait(Image surface, int width, int height, float distance, float elevation, float angle)
        {
            int id = travelNpc?.Id ?? 0;
            return id == 0 ? null : new GameplayNpcPortrait(surface, () => ResolveServiceNpc?.Invoke(id), width, height, distance, elevation, angle);
        }

        async Task WaitForCroc(int style, int stats, GameplayItemState first, GameplayItemState second)
        {
            var root = Windows.View;
            crocWaiting = true;
            try
            {
                prompt?.Dispose();
                playSound?.Invoke("crocpot_inmakeout");
                RefreshTravel();
                float end = Time.unscaledTime + 4;
                while (!disposed && root == Windows.View && Time.unscaledTime <= end)
                {
                    if (travelToken.IsCancellationRequested) break;
                    await Task.Yield();
                }
            }
            finally { crocWaiting = false; }
            if (disposed || !crocView || Windows.Current != GameplayWindow.Travel) return;
            if (root != Windows.View || travelToken.IsCancellationRequested || !TravelAvailable)
            {
                RefreshTravel();
                return;
            }
            var recipe = CurrentRecipe();
            if (looksSlot == style && statsSlot == stats && first.Equals(CrocItem(style)) && second.Equals(CrocItem(stats)) &&
                recipe.Ready && recipe.Cost <= session.Snapshot.Taros)
                await BeginTravel(ProtocolCroc.Ok, () => travelClient.CombineItemsAsync(style, stats, travelToken));
            else ClearCroc(root);
        }

        void ReceiveCroc(ProtocolFrame frame, CrocUpdate reply)
        {
            if (travelPending != ProtocolCroc.Ok || !crocView || reply.LooksSlot != looksSlot || reply.StatsSlot != statsSlot)
                throw new ProtocolException("Croc Pot reply does not match the selected slots.");

            // Keep the selection stable while publishing. The inventory callback may refresh the open view.
            session.ApplyFrame(frame);
            travelPending = 0;
            travelStatus = "";
            crocResult = reply.Failed ? null : reply;
            if (reply.Combined)
            {
                looksSlot = statsSlot = -1;
                playSound?.Invoke("crocpot_success");
            }
            else if (!reply.Failed) playSound?.Invoke("crocpot_fail");
            RefreshTravel();
            if (Windows.Current != GameplayWindow.Travel) return;
            if (reply.Failed) CrocMessage(CrocText("error.wire").Substitute("{error_code}", reply.Error.ToString()));
            else if (!reply.Combined) CrocMessage(CrocText("modal.combination_failed"), returned: true);
        }

        void RefreshCroc(VisualElement root)
        {
            var panel = root.Q(className: "croc-panel");
            if (panel?.userData is not CrocView view) return;
            var catalog = GameplayUiCatalog.Load();
            string Level(GameplayItemPresentation item) =>
                item == null ? "" : CrocText("item.level").Substitute("{level}", item.RequiredLevel.ToString());

            void BindDetails(CrocDetails details, GameplayItemPresentation item)
            {
                var old = session.Snapshot.Equipment[item.ItemType];
                details.Bind(item, old.IsEmpty ? null : catalog.Item(old.ItemType, old.ItemId, language));
            }

            GameplayItemPresentation Detail(CrocSide side, int slot, bool looks, string error)
            {
                var state = CrocItem(slot);
                var item = state.IsEmpty ? null : catalog.Item(state.ItemType, state.ItemId, language);
                var display = looks ? CrocAppearance(catalog, state, language) ?? item : item;
                side.Icon.image = Texture(display?.IconAddress) ?? Texture(item?.IconAddress);
                side.Empty.EnableInClassList("croc-hidden", slot >= 0);
                side.Background.EnableInClassList("croc-hidden", item == null || error != null);
                side.Badge.EnableInClassList("croc-hidden", state.AppearanceId == 0);
                side.Level.text = error == null ? Level(item) : "";
                side.Error.EnableInClassList("croc-hidden", error == null);
                side.Error.EnableInClassList("croc-error-wide", error == "unsupported_item_type");
                side.ErrorCopy.text = error == null ? "" : CrocText("error." + error);
                side.Drop.tooltip = side.Slot.tooltip = display?.Description ?? "";
                return error == null ? display : null;
            }

            var recipe = CurrentRecipe();
            var appearance = Detail(view.Looks, looksSlot, true, recipe.LooksError);
            var stats = Detail(view.Stats, statsSlot, false, recipe.StatsError);
            view.LooksPreview.image = appearance != null ? view.Looks.Icon.image : null;
            view.LooksPreview.EnableInClassList("croc-restricted", appearance != null && stats?.UnavailableTo(session.Snapshot, appearance) == true);
            view.PreviewBadge.EnableInClassList("croc-hidden", appearance == null);
            view.LooksName.text = appearance?.Name ?? "";
            view.LooksDescription.text = appearance?.Description ?? "";
            if (stats != null) BindDetails(view.PreviewDetails, stats);
            view.Cost.text = recipe.Cost.ToString();
            string rank = recipe.Rank switch
            {
                -1 => "not_ready", 0 => "not_possible", 1 => "very_low", 2 => "low",
                3 => "medium", 4 => "good", _ => "very_good"
            };
            view.Chance.text = CrocText("chance." + rank);
            view.ChanceNumber.text = recipe.Rank < 0 ? "?" : recipe.Rank.ToString();
            string color = recipe.Rank < 0 ? "croc-rank-empty" : "croc-rank-" + recipe.Rank;
            if (view.ChanceClass != color)
            {
                if (view.ChanceClass != null)
                {
                    view.Chance.RemoveFromClassList(view.ChanceClass);
                    view.ChanceNumber.RemoveFromClassList(view.ChanceClass);
                }
                view.Chance.AddToClassList(color);
                view.ChanceNumber.AddToClassList(color);
                view.ChanceClass = color;
            }
            FitTree(panel);
            bool waiting = crocWaiting || travelPending == ProtocolCroc.Ok;
            bool editable = !TravelBusy && crocResult == null;
            view.Combine.SetEnabled(editable && recipe.Ready);
            view.Clear.SetEnabled(editable && (looksSlot >= 0 || statsSlot >= 0));
            var slots = FindInventorySlots(root);
            foreach (var item in session.Snapshot.Inventory)
            {
                bool selected = item.Slot == looksSlot || item.Slot == statsSlot;
                var visible = selected ? new GameplayItemState(item.Slot, 0, 0, 0, 0) : item;
                BindInventoryBagItem(root, visible, catalog, false);
                var slot = slots.Bag[item.Slot];
                if (!visible.IsEmpty && !slot.Icon.image)
                    slot.Count.text = item.Quantity > 1 ? $"#{item.ItemId} ×{item.Quantity}" : $"#{item.ItemId}";
                slot.Button.SetEnabled(editable && CanSelectForCroc(visible));
            }

            view.Shell.SetEnabled(!waiting && crocResult == null);
            view.Overlay.EnableInClassList("croc-hidden", !waiting && crocResult == null);
            view.Wait.EnableInClassList("croc-hidden", !waiting);
            view.Success.EnableInClassList("croc-hidden", waiting || crocResult?.Combined != true);
            view.Model.SetWaiting(waiting);
            if (waiting || crocResult?.Combined != true) return;
            var resultItem = crocResult.Item;
            var post = new GameplayItemState(crocResult.LooksSlot, resultItem.ItemType, resultItem.ItemId,
                resultItem.Option, resultItem.TimeLimit);
            var result = catalog.Item(post, language);
            view.ResultIcon.image = Texture(result?.IconAddress);
            view.ResultIcon.EnableInClassList("croc-restricted", result?.UnavailableTo(session.Snapshot) == true);
            view.ResultName.text = result?.Name ?? "";
            view.ResultLevel.text = Level(result);
            view.ResultDescription.text = result?.Description ?? "";
            if (result != null) BindDetails(view.ResultDetails, result);
            FitTree(view.Success);
        }
    }
}
