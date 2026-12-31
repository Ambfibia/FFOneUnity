using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        sealed class VendorView
        {
            public readonly VisualElement Panel;
            public readonly VisualTreeAsset Row, Item;
            public readonly ScrollView List;
            public readonly Label Status;
            public readonly List<(Button button, float price)> Rows = new();
            public VisualElement LastVendorControl, LastInventoryControl;
            public bool Opening = true;

            public VendorView(TemplateContainer template)
            {
                Panel = FFView.RequireClass<VisualElement>(template, "vendor-panel");
                List = FFView.RequireClass<ScrollView>(Panel, "vendor-list");
                Status = FFView.RequireClass<Label>(Panel, "vendor-status");
                Row = FFView.RequireClass<TemplateContainer>(template, "vendor-row-template").templateSource;
                Item = FFView.RequireClass<TemplateContainer>(template, "vendor-item-template").templateSource;
            }
        }

        VendorView vendorView;
        string VendorText(string key) => LocalizationCatalog.Lookup("ui.vendor." + key, language);
        string VendorPrice(float price) => VendorText("item.price").Substitute("{price}", price.ToString("0", CultureInfo.InvariantCulture));

        internal VisualElement VendorPadAction(List<VisualElement> choices, bool left, VisualElement current)
        {
            var view = vendorView;
            if (view == null) return null;
            if (choices.Contains(current))
            {
                if (view.Panel.Contains(current)) view.LastVendorControl = current;
                else view.LastInventoryControl = current;
            }

            // A tab change or buyback can replace the rows while the inventory has focus.
            var previous = left ? view.LastVendorControl : view.LastInventoryControl;
            if (choices.Contains(previous)) return previous;
            if (left)
                return choices.Find(b => b.ClassListContains("vendor-row"))
                    ?? choices.Find(b => b.ClassListContains(serviceBuyback ? "vendor-restore" : "vendor-buy"));
            return choices.Find(b => b.ClassListContains("inventory-bag-slot") && b.ClassListContains("inventory-item-occupied"))
                ?? choices.Find(b => b.ClassListContains("inventory-bag-slot"))
                ?? choices.Find(b => b.ClassListContains("inventory-equipment-tab"));
        }

        void BindVendor(VisualElement root, VisualElement shell, TemplateContainer template)
        {
            root.AddToClassList("vendor-screen");
            var view = vendorView = new VendorView(template);
            var panel = view.Panel;
            shell.Add(panel);

            var title = FFView.RequireClass<Label>(panel, "vendor-title");
            title.text = VendorText("shopkeeper").Substitute("{name}", NpcSpeaker(serviceDefinition.Type));
            FFWidgets.AutoFit(title);
            string key = $"tabledata.npc.service.{serviceDefinition.ServiceNumber}.str_service";
            var greeting = FFView.RequireClass<Label>(panel, "vendor-greeting");
            var service = LocalizationCatalog.Lookup(key, language);
            greeting.text = service == key ? "" : service;
            FFWidgets.AutoFit(greeting);
            FFWidgets.AutoFit(view.Status);
            int npcId = serviceNpc.Id;
            if (serviceDefinition.HnpcAppearance >= 0)
                new GameplayNpcPortrait(FFView.RequireClass<Image>(panel, "vendor-portrait"),
                    () => ResolveServiceNpc?.Invoke(npcId), 200, 150, .5f, 1.2f, 0);

            void Tab(string role, bool restore)
            {
                var label = FFView.RequireClass<Label>(panel, role + "-label");
                label.text = VendorText(restore ? "tab.buyback" : "tab.buy");
                FFWidgets.AutoFit(label);
                FFView.RequireClass<Button>(panel, role).clicked += () =>
                {
                    if (serviceBuyback == restore || !ServiceCanAct || prompt != null) return;
                    playSound?.Invoke("tab_click01");
                    serviceBuyback = restore;
                    serviceMessage = "";
                    view.List.scrollOffset = Vector2.zero;
                    PopulateVendorRows();
                    RefreshService();
                };
            }
            Tab("vendor-buy", false);
            Tab("vendor-restore", true);
            var stuff = FFView.RequireClass<Button>(panel, "vendor-stuff");
            var stuffCaption = FFView.RequireClass<Label>(stuff, "retro-text");
            stuffCaption.text = LocalizationCatalog.Lookup("ui.inventory.go_to_my_stuff", language);
            FFWidgets.AutoFit(stuffCaption, buttonLabel: true);
            stuff.clicked += () =>
            {
                if (!ServiceCanAct || prompt != null) return;
                playSound?.Invoke("button");
                Windows.Open(GameplayWindow.Inventory);
            };
            PopulateVendorRows();

            // The background stays fixed. Panel_Vendor.ScrollWindow slides the contents in over one second.
            panel.style.visibility = Visibility.Hidden;
            float start = Time.unscaledTime;
            panel.schedule.Execute(() =>
            {
                float scale = shell.resolvedStyle.scale.value.x;
                if (!(scale > 0) || !(panel.layout.width > 0)) return;
                float elapsed = Mathf.Clamp01(Time.unscaledTime - start);
                float distance = shell.worldBound.xMin / scale + panel.layout.width;
                panel.style.translate = new Translate(-distance * (1 - Mathf.Sin(elapsed * Mathf.PI * .5f)), 0);
                panel.style.visibility = StyleKeyword.Null;
                if (elapsed < 1) return;
                view.Opening = false;
                RefreshService();
            }).Every(16).Until(() => !view.Opening);
        }

        void PopulateVendorRows()
        {
            var view = vendorView;
            if (view == null) return;
            view.Panel.EnableInClassList("vendor-panel--buyback", serviceBuyback);
            view.List.Clear();
            view.Rows.Clear();
            if (serviceBuyback)
            {
                for (int i = 0; i < buyback.Count; i++)
                {
                    int index = i;
                    var item = buyback[i];
                    var content = GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId, language);
                    int count = item.ItemType == 7 ? Math.Max(1, item.Option & 0xffff) : 1;
                    AddVendorRow("buyback-row-" + i, item, content, (content?.SellPrice ?? 0) * count, count,
                        () => PromptRestore(index));
                }
            }
            else
            {
                foreach (var row in vendorListings)
                {
                    var content = GameplayUiCatalog.Load().Item(row.Item.ItemType, row.Item.ItemId, language);
                    AddVendorRow("vendor-row-" + row.SourceSlot, row.Item, content, row.Price, 1, () => PromptBuy(row, content));
                }
            }
        }

        void AddVendorRow(string name, EquipmentItem item, GameplayItemPresentation content, float price, int count, Action action)
        {
            var row = FFView.RequireClass<Button>(vendorView.Row.Instantiate(), "vendor-row");
            row.name = name;
            void SelectItem()
            {
                if (!ServiceCanAct || prompt != null) return;
                playSound?.Invoke("button");
                action();
            }
            row.clicked += SelectItem;
            row.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == 1) SelectItem();
            });
            var slot = FFView.RequireClass<VisualElement>(row, "vendor-slot");
            slot.EnableInClassList("vendor-slot--restricted", content?.UnavailableTo(session.Snapshot) == true);
            FFView.RequireClass<Image>(slot, "vendor-icon").image = FFWidgets.Texture(content?.IconAddress);
            if (serviceBuyback && item.ItemType == 7)
                FFView.RequireClass<Label>(slot, "vendor-count").text = count.ToString();
            var title = FFView.RequireClass<Label>(row, "vendor-name");
            title.text = content?.Name ?? $"{item.ItemType}:{item.ItemId}";
            FFWidgets.AutoFit(title);
            row.tooltip = title.text;
            if (content != null)
            {
                FFView.RequireClass<Label>(row, "vendor-level").text = VendorText("item.level").Substitute("{level}", content.RequiredLevel.ToString());
                if (item.ItemType == 10)
                    FFView.RequireClass<Label>(row, "vendor-speed").text = VendorText("item.vehicle_speed").Substitute("{speed}", content.VehicleSpeed.ToString());
            }
            var cost = FFView.RequireClass<Label>(row, "vendor-price");
            cost.text = VendorPrice(price);
            FFWidgets.AutoFit(cost);
            vendorView.Rows.Add((row, price));
            vendorView.List.Add(row);
        }

        void RefreshVendor(bool ready)
        {
            var view = vendorView;
            if (view == null) return;
            view.Panel.SetEnabled(ready && !view.Opening);
            foreach (var row in view.Rows)
                row.button.EnableInClassList("vendor-row--expensive", row.price > session.Snapshot.Taros);
            view.Panel.EnableInClassList("vendor-panel--empty", view.Rows.Count == 0);
            view.Status.text = serviceMessage.Length > 0 ? serviceMessage
                : servicePending != 0 ? T("ui.vendor.waiting_for_server")
                : view.Rows.Count > 0 ? ""
                : serviceBuyback ? T("ui.vendor.no_items_available_for_buyback")
                : T("ui.vendor.the_vendor_has_no_items_for_sale");
        }

        enum VendorAction { Buy, Sell, Buyback }

        void ShowVendorItem(GameplayItemPresentation item, VendorAction action, float price, int maximum,
            Func<int, Task> confirm, int? chargeLimit = null)
        {
            if (vendorView == null || !ServiceCanAct || prompt != null) return;
            var shell = vendorView.Item.Instantiate();
            shell.AddToClassList("ff-screen");
            var card = FFView.RequireClass<VisualElement>(shell, "vendor-item-card");
            bool keypad = item.ItemType == 7 && action != VendorAction.Buyback && maximum > 1;
            card.EnableInClassList("vendor-item-card--general", keypad);
            card.EnableInClassList("vendor-item-card--chest", item.ItemType == 9 && action != VendorAction.Buyback && maximum == 1);
            void FitCard(GeometryChangedEvent evt)
            {
                var size = shell.layout.size;
                if (size.x > 0 && size.y > 0 && card.layout.width > 0 && card.layout.height > 0)
                    card.style.scale = new Scale(Vector3.one * Mathf.Min(RetrobutionLayout.Scale(size.y),
                        size.x / card.layout.width, size.y / card.layout.height));
            }
            shell.RegisterCallback<GeometryChangedEvent>(FitCard);
            card.RegisterCallback<GeometryChangedEvent>(FitCard);
            BindVendorDetails(card, item);
            var yes = FFView.RequireClass<Button>(card, "vendor-confirm");
            var no = FFView.RequireClass<Button>(card, "vendor-cancel");
            var field = FFView.RequireClass<TextField>(card, "vendor-quantity");
            var total = FFView.RequireClass<Label>(card, "vendor-total");
            yes.text = VendorText("popup." + action.ToString().ToLowerInvariant());
            no.text = T("ui.vendor.cancel");
            card.EnableInClassList("vendor-item-card--stack", maximum > 1);
            field.value = "1";
            if (keypad)
            {
                var clear = FFView.RequireClass<Button>(card, "vendor-clear");
                clear.text = LocalizationCatalog.Lookup("ui.inventory.popup.clear_short", language);
                clear.clicked += () => field.value = "";
                bool replace = true;
                field.RegisterValueChangedCallback(_ => replace = false);
                card.Query<Button>(className: "vendor-digit").ForEach(button =>
                    button.clicked += () =>
                    {
                        field.value = replace || field.value == "0" ? button.text : field.value + button.text;
                        replace = false;
                    });
            }
            void UpdateTotal(string text)
            {
                bool valid = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count >= 1 && count <= maximum;
                // RustyFusion charges one Taro per unit, including a partial final pack.
                float cost = chargeLimit.HasValue ? Math.Min(chargeLimit.Value, price * count) : price * count;
                bool shortfall = action != VendorAction.Sell && cost > session.Snapshot.Taros;
                total.text = valid ? VendorPrice(cost) : $"1 – {maximum}";
                total.EnableInClassList("vendor-total--error", !valid || shortfall);
                yes.SetEnabled(valid && !shortfall && chargeLimit != 0);
            }
            field.RegisterValueChangedCallback(evt => UpdateTotal(evt.newValue));
            UpdateTotal(field.value);
            var owner = vendorView;
            var opener = owner.Panel.panel?.focusController.focusedElement as VisualElement;
            var dialog = new GameplayPrompt(layers.Host(UiLayer.Dialog), shell, text =>
            {
                if (vendorView != owner || !ServiceCanAct) return Task.CompletedTask;
                return confirm(Quantity(text, maximum));
            }, message => Error?.Invoke(message), playSound);
            TrackPrompt(dialog);
            void CloseWithShop(DetachFromPanelEvent evt) => dialog.Dispose();
            owner.Panel.RegisterCallback<DetachFromPanelEvent>(CloseWithShop);
            if (action == VendorAction.Buy && item.ItemType is >= 0 and <= 6)
                BindVendorPreview(card, item, dialog);
            dialog.Closed += () =>
            {
                owner.Panel.UnregisterCallback<DetachFromPanelEvent>(CloseWithShop);
                if (owner == vendorView && opener?.panel != null && opener.enabledInHierarchy) opener.Focus();
            };
            FFView.RequireClass<Button>(card, "vendor-dismiss").clicked += dialog.Cancel;
            if (maximum > 1)
            {
                dialog.EnableQuantityInput(maximum);
                field.Focus();
            }
            else FFWidgets.FocusWindow(shell, no);
        }

        void BindVendorPreview(VisualElement card, GameplayItemPresentation item, GameplayPrompt dialog)
        {
            var stage = appearancePreview;
            if (!stage || previewCharacter?.Equipment == null || item.ItemType >= previewCharacter.Equipment.Length ||
                item.ItemId <= 0 || (item.RequiredGender > 0 && item.RequiredGender != previewCharacter.Style.Gender) ||
                (item.RequiredGuide > 0 && item.RequiredGuide != session.Snapshot.Guide)) return;

            // Level limits equipping the item, but does not prevent trying it on.
            card.AddToClassList("vendor-item-card--wearable");
            var open = FFView.RequireClass<Button>(card, "vendor-try");
            var close = FFView.RequireClass<Button>(card, "vendor-preview-close");
            var image = FFView.RequireClass<Image>(card, "vendor-avatar");
            open.text = VendorText("popup.try_on");
            FFWidgets.AutoFit(open);
            bool showing = false;
            float rotation = 0;
            void Turn(float degrees)
            {
                if (!showing || !stage || interactionSuspended) return;
                stage.Rotate(degrees);
                rotation += degrees;
            }
            FFWidgets.Hold(FFView.RequireClass<Button>(card, "vendor-turn-left"), dt => Turn(100 * dt), .1f);
            FFWidgets.Hold(FFView.RequireClass<Button>(card, "vendor-turn-right"), dt => Turn(-100 * dt), .1f);
            void Hide()
            {
                if (!showing) return;
                showing = false;
                if (stage)
                {
                    stage.Rotate(-rotation);
                    stage.EndDraft();
                }
                rotation = 0;
                image.image = null;
                card.RemoveFromClassList("vendor-item-card--preview");
                open.SetEnabled(true);
            }
            open.clicked += () =>
            {
                if (showing || !stage || !ServiceCanAct) return;
                bool transferFocus = open.focusController?.focusedElement == open;
                showing = true;
                var draft = NativeAvatarPreview.Snapshot(previewCharacter);
                draft.Equipment[item.ItemType] = new EquipmentItem { ItemType = item.ItemType, ItemId = item.ItemId };
                card.AddToClassList("vendor-item-card--preview");
                open.SetEnabled(false);
                image.style.opacity = 0;
                stage.ShowDraft(draft, image);
                if (transferFocus) close.Focus();
                image.schedule.Execute(() =>
                {
                    if (!showing) return;
                    if (!stage || stage.DraftError != null) Hide();
                    else if (stage.DraftReady) image.style.opacity = 1;
                }).Every(16).Until(() => !showing || image.style.opacity.value == 1);
            };
            close.clicked += () =>
            {
                bool transferFocus = close.focusController?.focusedElement == close;
                Hide();
                if (transferFocus) open.Focus();
            };
            dialog.Closed += Hide;
        }

        void BindVendorDetails(VisualElement card, GameplayItemPresentation item)
        {
            string Copy(string key) => LocalizationCatalog.Lookup("ui.inventory." + key, language);
            void Set(string role, string text)
            {
                var label = FFView.RequireClass<Label>(card, "vendor-" + role);
                label.text = text;
                FFWidgets.AutoFit(label);
            }
            FFView.RequireClass<Image>(card, "vendor-item-icon").image = FFWidgets.Texture(item.IconAddress);
            Set("item-name", item.Name);
            Set("item-level", VendorText("item.level").Substitute("{level}", item.RequiredLevel.ToString()));
            FFView.RequireClass<Label>(card, "vendor-item-description").text = item.Description;
            Set("item-status", Copy("popup.status"));
            Set("item-info", Copy("popup.info"));
            Set("amount", Copy("popup.amount"));
            string unavailable = Copy("popup.not_available");
            Set("stat-point", item.ItemType == 0 ? item.PointRating.ToString() : unavailable);
            Set("stat-group", item.ItemType == 0 ? item.GroupRating.ToString() : unavailable);
            Set("stat-defense", item.ItemType is >= 1 and <= 3 ? item.DefenseRating.ToString() : unavailable);
            string[] types = { "weapon", "body", "legs", "shoes", "hat", "glasses", "back", "general", "quest", "crate", "vehicle" };
            string[] rarities = { "", "common", "uncommon", "rare", "ultra_rare", "amazing" };
            Set("type-caption", Copy("popup.type"));
            Set("type", (uint)item.ItemType < types.Length ? Copy("item_type." + types[item.ItemType]) : unavailable);
            Set("range-caption", Copy(item.ItemType == 10 ? "popup.speed" : "popup.range"));
            Set("range", item.ItemType == 10 ? item.VehicleSpeed.ToString() : item.AttackRange?.ToString("0.##") ?? unavailable);
            Set("rarity-caption", Copy("popup.rarity"));
            Set("rarity", item.Rarity > 0 && item.Rarity < rarities.Length ? Copy("rarity." + rarities[item.Rarity]) : unavailable);
            Set("trade-caption", T("ui.vendor.trading"));
            Set("trade", Copy(item.Tradable ? "popup.trade_value" : "popup.not_tradable"));
        }
    }
}
