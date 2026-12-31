using System.Globalization;
using System.Linq;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string EquipArt = "ui/en/user-equip/";
        static readonly string[] InventoryGuides = { "edd", "dexter", "mojo-jojo", "ben-tennyson", "computress" };
        public event System.Action<float> InventoryRotationRequested;

        sealed class InventoryNanoCard
        {
            public readonly Label Number, Name, Power;
            public readonly Image Portrait, Skill;
            public readonly VisualElement Stamina;

            public InventoryNanoCard(VisualElement card, Image portrait)
            {
                Number = FFView.RequireClass<Label>(card, "inventory-nano-number");
                Name = FFView.RequireClass<Label>(card, "inventory-nano-name");
                Power = FFView.RequireClass<Label>(card, "inventory-nano-power");
                FFWidgets.AutoFit(Name);
                FFWidgets.AutoFit(Power);
                Skill = FFView.RequireClass<Image>(card, "inventory-nano-skill");
                Stamina = FFView.RequireClass<VisualElement>(card, "inventory-nano-stamina");
                Portrait = portrait;
            }
        }

        sealed class InventoryPreview
        {
            public GameplayNanoRenderStage Stage;
#if UNITY_EDITOR
            public IVisualElementScheduledItem EditorRender;
#endif
            public readonly InventoryNanoCard[] Cards = new InventoryNanoCard[3];
            public readonly Label Name, Level, Health, Fusion, Vehicle, Guide;
            public readonly Label Single, Multi, Defense;
            public readonly VisualElement HealthFill, FusionFill;
            public readonly Image GuideIcon;

            public InventoryPreview(VisualElement character)
            {
                Label Text(string role) => FFView.RequireClass<Label>(character, "inventory-" + role);
                Name = Text("player-name");
                Level = Text("player-level");
                Health = Text("health-value");
                Fusion = Text("fusion-value");
                Vehicle = Text("vehicle-name");
                Guide = Text("guide-name");
                Single = Text("combat-value-0");
                Multi = Text("combat-value-1");
                Defense = Text("combat-value-2");
                FFWidgets.AutoFit(Vehicle);
                FFWidgets.AutoFit(Guide);
                HealthFill = FFView.RequireClass<VisualElement>(character, "inventory-health-fill");
                FusionFill = FFView.RequireClass<VisualElement>(character, "inventory-fusion-fill");
                GuideIcon = FFView.RequireClass<Image>(character, "inventory-guide-icon");
                for (int i = 0; i < Cards.Length; i++)
                    Cards[i] = new InventoryNanoCard(
                        FFView.RequireClass<VisualElement>(character, "inventory-nano-card-" + i),
                        FFView.RequireClass<Image>(character, "inventory-nano-portrait-" + i));
            }
        }

        // Panel_UserClothes draws the live Nano cameras after the authored stat cards.
        void BuildInventoryPresentation(VisualElement root, bool readOnly)
        {
            var redeem = FFView.RequireClass<Button>(root, "inventory-redeem");
            redeem.text = T("ui.inventory_presentation.redeem_code");
            redeem.SetEnabled(!readOnly);
            if (!readOnly) redeem.clicked += OpenRedeemCode;

            Label LabelFor(string role) => FFView.RequireClass<Label>(root, role);
            LabelFor("boost-caption").text = T("ui.inventory_presentation.boosts");
            LabelFor("potion-caption").text = T("ui.inventory_presentation.potions");
            LabelFor("inventory-vehicle-heading").text = T("ui.inventory_presentation.vehicle");
            LabelFor("inventory-guide-heading").text = T("ui.inventory_presentation.guide");
            LabelFor("inventory-health-caption").text = T("ui.inventory_presentation.health");
            LabelFor("inventory-fusion-caption").text = T("ui.inventory_presentation.fusion_matter");

            var character = FFView.RequireClass<VisualElement>(root, "inventory-character");
            var preview = new InventoryPreview(character);
            character.userData = preview;
            character.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                if (!Application.isPlaying || preview.Stage) return;
                preview.Stage = GameplayNanoRenderStage.CreateInventoryStage();
                RefreshInventoryPresentation(root);
            });
            character.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
#if UNITY_EDITOR
                preview.EditorRender?.Pause();
                preview.EditorRender = null;
#endif
                if (preview.Stage) preview.Stage.Dispose();
                preview.Stage = null;
            });
            FFWidgets.Hold(FFView.RequireClass<Button>(character, "inventory-turn-left"), seconds => InventoryRotationRequested?.Invoke(-seconds * 90));
            FFWidgets.Hold(FFView.RequireClass<Button>(character, "inventory-turn-right"), seconds => InventoryRotationRequested?.Invoke(seconds * 90));
        }

#if UNITY_EDITOR
        void EnableInventoryNanoPreviewInEditor(VisualElement root)
        {
            if (Application.isPlaying) return;
            var character = FFView.RequireClass<VisualElement>(root, "inventory-character");
            var preview = (InventoryPreview)character.userData;
            if (preview.Stage) return;
            preview.Stage = GameplayNanoRenderStage.CreateInventoryStage();
            RefreshInventoryPresentation(root);
            preview.EditorRender = character.schedule.Execute(() =>
            {
                if (preview.Stage) preview.Stage.RenderEditorFrame();
            }).Every(64);
        }
#endif

        sealed class InventoryNanoSlot
        {
            readonly GameplayItemPresentation content;
            readonly Image icon;
            public readonly Button Button;
            public int Id => content.ItemId;

            public InventoryNanoSlot(VisualTreeAsset template, GameplayItemPresentation content)
            {
                this.content = content;
                Button = FFView.RequireClass<Button>(template.Instantiate(), "inventory-nano-collection-slot");
                Button.RemoveFromHierarchy();
                Button.name = "inventory-nano-" + Id;
                icon = FFView.RequireClass<Image>(Button, "nano-slot-image");
            }

            public void Bind(bool acquired, string lockedSuffix)
            {
                if (icon.image && Button.ClassListContains("nano-unowned") == !acquired) return;
                Button.tooltip = content.Name + (acquired ? "" : lockedSuffix);
                Button.EnableInClassList("nano-unowned", !acquired);
                icon.image = FFWidgets.Texture(acquired ? content.IconAddress : content.NanoReadyIconAddress);
            }
        }

        void RefreshNanoCollection(VisualElement root)
        {
            if (!root.ClassListContains("inventory-show-nanos") || root.userData is not InventorySlots slots) return;
            // Stamina updates don't change collection order, icons, focus or scroll position.
            if (slots.Nanos.Count == 0)
            {
                foreach (var content in GameplayUiCatalog.Load().Nanos(language))
                {
                    var slot = new InventoryNanoSlot(slots.NanoTemplate, content);
                    slot.Button.clicked += () => { playSound?.Invoke("button"); ShowNanoCard(root, slot.Id); };
                    slots.NanoContainer.Add(slot.Button);
                    slots.Nanos.Add(slot);
                }
            }
            var owned = session.Snapshot.Nanos.Where(nano => nano.IsOwned).Select(nano => nano.Id).ToHashSet();
            string lockedSuffix = T("ui.inventory_presentation.not_acquired");
            foreach (var slot in slots.Nanos) slot.Bind(owned.Contains(slot.Id), lockedSuffix);
        }

        void RefreshInventoryPresentation(VisualElement root)
        {
            if (FindInventorySlots(root) == null) return;
            var state = session.Snapshot;
            string digits = Mathf.Clamp(state.Taros, 0, 999999999).ToString("D9", CultureInfo.InvariantCulture);
            void Text(string role, string value)
            {
                var label = root.Q<Label>(className: role);
                if (label != null) label.text = value;
            }
            Text("inventory-taros", digits);
            // The server caps Taros at 999,999,999, one digit for each cabinet cell.
            for (int i = 0; i < 9; i++) Text("inventory-taros-digit-" + i, digits[digits.Length - 9 + i].ToString());
            Text("boost-count", state.WeaponBattery.ToString());
            Text("potion-count", state.NanoBattery.ToString());
            if (root.Q(className: "inventory-character")?.userData is not InventoryPreview preview) return;

            preview.Name.text = state.DisplayName;
            preview.Level.text = InventoryText("level_value").Substitute("{level}", state.Level.ToString());
            preview.Health.text = state.Hp + "/" + (state.MaxHp?.ToString() ?? "—");
            preview.Fusion.text = state.FusionMatter + "/" + (state.MaxFusionMatter?.ToString() ?? "—");
            preview.HealthFill.style.width = 470 * (state.HealthFraction ?? 0);
            preview.FusionFill.style.width = 470 * (state.FusionMatterFraction ?? 0);
            var catalog = GameplayUiCatalog.Load();
            var ratings = catalog.EquipmentRatings(state.Level, state.Equipment);
            preview.Single.text = ratings.single.ToString();
            preview.Multi.text = ratings.multi.ToString();
            preview.Defense.text = ratings.defense.ToString();
            var vehicle = state.Equipment.FirstOrDefault(item => item.Slot == 8);
            preview.Vehicle.text = vehicle.IsEmpty ? T("ui.inventory_presentation.empty") : catalog.Item(vehicle.ItemType, vehicle.ItemId, language)?.Name ?? "";
            int guideNpc = GuideMailNpc(state.Guide);
            string key = "content.npc." + guideNpc + ".name";
            string guideName = guideNpc > 0 ? LocalizationCatalog.Lookup(key, language) : "—";
            preview.Guide.text = guideName == key ? FFOne.World.WorldNpcCatalog.Load().Find(guideNpc)?.Name ?? "—" : guideName;
            preview.GuideIcon.image = FFWidgets.Texture(state.Guide >= 1 && state.Guide <= InventoryGuides.Length
                ? EquipArt + "guide-" + InventoryGuides[state.Guide - 1] : null);
            for (int i = 0; i < preview.Cards.Length; i++)
            {
                var card = preview.Cards[i];
                int id = i < state.NanoSlots.Count ? state.NanoSlots[i] : 0;
                var nano = state.Nanos.FirstOrDefault(n => n.IsOwned && n.Id == id);
                var content = nano.IsOwned ? catalog.Nano(id, language) : null;
                card.Number.text = content == null ? T("ui.inventory_presentation.empty") : InventoryText("nano.slot").Substitute("{ordinal}", (i + 1).ToString());
                string name = content?.Name ?? "";
                string power = content == null ? "" : catalog.NanoPowerName(id, nano.SkillId, language);
                if (card.Name.text != name || card.Power.text != power)
                {
                    card.Name.text = name;
                    card.Power.text = power;
                    card.Power.tooltip = power;
                    FFWidgets.FitTree(card.Power.parent);
                }
                if (preview.Stage) preview.Stage.Bind(i, card.Portrait, content?.NanoModelResource, 0);
                card.Skill.image = FFWidgets.Texture(content == null ? null : catalog.SkillIcon(nano.SkillId));
                float fraction = content?.NanoMaxStamina > 0 ? Mathf.Clamp01((float)nano.Stamina / content.NanoMaxStamina.Value) : 0;
                card.Stamina.style.width = Length.Percent(100 * fraction);
            }
        }
    }
}
