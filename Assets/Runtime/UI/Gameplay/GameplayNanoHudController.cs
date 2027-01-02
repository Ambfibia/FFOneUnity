using System;
using System.Globalization;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    /// <summary>Source cnNanoWheel animated camera path, bound to the authoritative snapshot.</summary>
    public sealed class GameplayNanoHudController : IDisposable
    {
        public VisualElement View { get; }
        internal VisualElement FirstPortrait => slots[0].Clip;
        readonly VisualElement parent, pivot;
        readonly (VisualElement Root, Label Count) nanoBattery, weaponBattery;
        readonly EventCallback<GeometryChangedEvent> geometry;
        readonly GameplayUiCatalog catalog;
        readonly Slot[] slots = new Slot[3];
        readonly GameplayNanoRenderStage renderStage;
        bool disposed, animated = true, visible = true;
        GameplayUiState lastState;
        sealed class Slot
        {
            public VisualElement Root, Clip, StaminaBack;
            public NanoCooldownOverlay Cooldown;
            public Image Portrait, Skill, SkillBack, Stamina;
            public readonly Image[] Back = new Image[3], Front = new Image[3], Style = new Image[3];
        }

        public GameplayNanoHudController(VisualElement parent)
            : this(parent, FFView.Instantiate("ui/views/Retrobution/GameplayNanoHud", "nano-hud-root"), GameplayUiCatalog.Load()) { }

        internal GameplayNanoHudController(VisualElement parent, VisualElement view, GameplayUiCatalog catalog)
        {
            this.parent = parent ?? throw new ArgumentNullException(nameof(parent));
            View = view;
            RetrobutionImage.BindAll(View);
            pivot = FFView.Require<VisualElement>(View, "nano-hud-pivot");
            for (int i = 0; i < slots.Length; i++)
            {
                string prefix = "nano-" + i;
                var slot = slots[i] = new Slot {
                    Root = FFView.Require<VisualElement>(View, "nano-slot-" + i),
                    Cooldown = new NanoCooldownOverlay(View, i.ToString()),
                    Clip = FFView.Require<VisualElement>(View, prefix + "-portrait-clip"),
                    Portrait = FFView.Require<Image>(View, prefix + "-portrait"),
                    Skill = FFView.Require<Image>(View, prefix + "-skill"),
                    SkillBack = FFView.Require<Image>(View, prefix + "-skill-back"),
                    StaminaBack = FFView.Require<VisualElement>(View, prefix + "-stamina-back"),
                    Stamina = FFView.Require<Image>(View, prefix + "-stamina")
                };
                for (int style = 0; style < 3; style++)
                {
                    slot.Back[style] = FFView.Require<Image>(View, prefix + "-back-" + style);
                    slot.Front[style] = FFView.Require<Image>(View, prefix + "-front-" + style);
                    slot.Style[style] = FFView.Require<Image>(View, prefix + "-style-" + style);
                }
            }
            nanoBattery = RequireBattery("nano");
            weaponBattery = RequireBattery("weapon");
            this.catalog = catalog;
            geometry = _ => Layout();
            var stage = new GameObject("Nano HUD render stage");
            try
            {
                stage.transform.position = new Vector3(5000, 1000, 0);
                renderStage = stage.AddComponent<GameplayNanoRenderStage>();
                parent.RegisterCallback(geometry);
                parent.Add(View);
                Layout();
            }
            catch
            {
                parent.UnregisterCallback(geometry);
                View.RemoveFromHierarchy();
                if (renderStage) renderStage.Dispose();
                else UnityEngine.Rendering.CoreUtils.Destroy(stage);
                throw;
            }

            (VisualElement, Label) RequireBattery(string kind) =>
                (FFView.Require<VisualElement>(View, kind + "-battery"), FFView.Require<Label>(View, kind + "-battery-count"));
        }

        internal static GameplayNanoState? EquippedNano(GameplayUiState state, int slot)
        {
            if (slot < 0 || slot >= state.NanoSlots.Count) return null;
            int id = state.NanoSlots[slot];
            if (id <= 0) return null;
            foreach (var nano in state.Nanos)
                if (nano.IsOwned && nano.Id == id) return nano;
            return null;
        }

        public void Bind(GameplayUiState state)
        {
            if (disposed) return;
            lastState = state;
            View.style.display = state.IsActive && visible ? DisplayStyle.Flex : DisplayStyle.None;
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                var value = EquippedNano(state, i);
                var content = value.HasValue ? catalog.Nano(value.Value.Id) : null;
                slot.Root.style.display = (animated ? content?.NanoModelResource != null : content?.IconAddress != null) ? DisplayStyle.Flex : DisplayStyle.None;
                slot.Root.tooltip = content?.Name ?? "";
                bool active = i == state.ActiveNanoSlot;
                float? remaining = value.HasValue && content?.NanoMaxStamina > 0
                    ? Mathf.Clamp01((float)value.Value.Stamina / content.NanoMaxStamina.Value) : (float?)null;
                for (int style = 0; style < 3; style++)
                    slot.Back[style].style.display = slot.Front[style].style.display = slot.Style[style].style.display
                        = (value?.StyleOverride ?? content?.NanoStyle) == style ? DisplayStyle.Flex : DisplayStyle.None;
                renderStage.Bind(i, slot.Portrait, animated && visible ? content?.NanoModelResource : null, GameplayNanoRenderStage.StaminaCameraOffset(remaining, active));
                if (!animated) slot.Portrait.image = Load(content?.IconAddress);
                bool bar = remaining.HasValue && !active && remaining.Value < .99f;
                slot.StaminaBack.style.display = slot.Stamina.style.display = bar ? DisplayStyle.Flex : DisplayStyle.None;
                slot.Stamina.style.width = 40 * (remaining ?? 0);
                slot.Skill.image = value.HasValue ? Load(catalog.SkillIcon(value.Value.SkillId)) : null;
                slot.SkillBack.style.display = slot.Skill.image ? DisplayStyle.Flex : DisplayStyle.None;
                if (!slot.Skill.image) slot.Cooldown.Set(0);
            }
            BindBattery(nanoBattery, state.NanoBattery);
            BindBattery(weaponBattery, state.WeaponBattery);
        }

        internal void ShowCooldown(int slot, float fraction) => slots[slot].Cooldown.Set(fraction);

        internal void SetOpacity(float opacity)
        {
            View.style.opacity = opacity;
            View.style.visibility = opacity > 0 ? StyleKeyword.Null : Visibility.Hidden;
        }

        internal void SetVisible(bool value)
        {
            if (visible == value) return;
            visible = value;
            if (lastState != null) Bind(lastState);
        }

        internal void SetAnimated(bool value)
        {
            if (animated == value) return;
            animated = value;
            View.EnableInClassList("ff-nano-static", !animated);
            if (animated)
                foreach (var slot in slots) slot.Portrait.image = null;
            if (lastState != null) Bind(lastState);
        }

        static void BindBattery((VisualElement Root, Label Count) battery, int amount)
        {
            battery.Root.style.display = amount > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            battery.Count.text = amount.ToString("0000", CultureInfo.InvariantCulture);
            battery.Count.EnableInClassList("ff-battery-low", amount < 100);
        }
        static Texture2D Load(string address) => string.IsNullOrEmpty(address) ? null : ContentAssets.Load<Texture2D>(address);
        public void Layout()
        {
            float width = parent.resolvedStyle.width, height = parent.resolvedStyle.height;
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            pivot.style.left = width; pivot.style.top = height;
            float scale = RetrobutionLayout.HudScale(height);
            pivot.style.scale = new Scale(new Vector3(scale, scale, 1));
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            renderStage.Dispose();
            parent.UnregisterCallback(geometry);
            foreach (var slot in slots)
            {
                if (slot.Portrait.panel != null) slot.Portrait.image = null;
                if (slot.Skill.panel != null) slot.Skill.image = null;
            }
            View.RemoveFromHierarchy();
        }
    }
}
