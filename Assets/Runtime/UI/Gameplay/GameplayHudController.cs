using System;
using System.Collections.Generic;
using System.Globalization;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    /// <summary>Binds the source-authored HUD without folding its distinct pivots into one transform.</summary>
    public sealed class GameplayHudController : IDisposable
    {
        public VisualElement View { get; }
        public Image Portrait { get; }
        internal VisualElement PlayerStatus => topLeft;
        internal VisualElement StatusEffects => statusStack;
        internal VisualElement StatusCard => statusCard;
        internal readonly GameplayCompass Compass;
        readonly VisualElement statusStack, statusCard, statusDetails;

        internal void SetStatusVisible(bool visible, float opacity = 1)
        {
            statusDetails.style.opacity = opacity;
            statusCard.EnableInClassList("ui-suppressed", !visible);
            var host = visible ? statusCard : statusStack;
            if (buffStrip.parent != host) host.Add(buffStrip);
        }
        // The name box spans the full bar even as the fill shrinks.
        internal VisualElement HealthHint => name.parent;
        readonly VisualElement parent, topLeft, center, health, damage, expFrame, expFill;
        const string BuffCellAddress = "ui/views/Retrobution/GameplayBuffEffects";
        internal const int InfectionId = 17;
        internal const int Infection = 1 << (InfectionId - 1);
        // CnGuiSkillBuffIcon.UpdateIconList draws debuffs first. Keep the extra
        // conditions supported by FFOne after the original player icon list.
        static readonly int[] ConditionOrder = {
            8, 9, 10, 11, 17, 19,
            1, 3, 4, 5, 6, 7, 13, 14, 15, 16, 18, 20, 24,
            2, 12, 21, 22, 23, 25
        };
        readonly VisualElement buffStrip;
        readonly BuffCell[] buffCells = new BuffCell[26];
        BuffCell vehicleCell;
        int displayedBuffFlags;
        internal const float RocketLockDistance = 28.1f;
        const float MinBracketGap = 3, MaxBracketGap = 24;
        readonly VisualElement bracketLeft, bracketRight;
        float bracketGap = MaxBracketGap;
        readonly VisualElement playerBackground;
        readonly Label name, level;
        readonly EventCallback<GeometryChangedEvent> geometry;
        float fullHealthWidth, healthFraction, delayedHealth, hold;
        float? experienceFraction;
        bool healthInitialized;

        public GameplayHudController(VisualElement parent, string language = "en")
        {
            this.parent = parent;
            View = FFView.InstantiateRoot("ui/views/Retrobution/GameplayHud");
            playerBackground = FFView.RequireClass<VisualElement>(View, "hud-player-background");
            SetLanguage(language);
            topLeft = FFView.RequireClass<VisualElement>(View, "ff-player-status");
            statusStack = FFView.RequireClass<VisualElement>(topLeft, "ff-status-stack");
            statusCard = FFView.RequireClass<VisualElement>(topLeft, "ff-status-card");
            statusDetails = FFView.RequireClass<VisualElement>(statusCard, "ff-status-details");
            buffStrip = FFView.RequireClass<VisualElement>(statusCard, "gameplay-buffs");
            Compass = new GameplayCompass(statusStack);
            center = FFView.RequireClass<VisualElement>(View, "hud-projectile-crosshair");
            // Older HUD templates draw a static reticle. They have no separately
            // movable brackets and must still be able to open the gameplay HUD.
            bracketLeft = center.Q(className: "hud-rocket-bracket-left");
            bracketRight = center.Q(className: "hud-rocket-bracket-right");
            if ((bracketLeft == null) != (bracketRight == null))
                throw new InvalidOperationException("The rocket reticle requires a pair of brackets.");
            health = FFView.RequireClass<VisualElement>(statusDetails, "hud-hp");
            damage = FFView.RequireClass<VisualElement>(statusDetails, "hud-hp-damage");
            expFrame = FFView.RequireClass<VisualElement>(topLeft, "hud-exp-frame");
            expFill = FFView.RequireClass<VisualElement>(topLeft, "hud-exp-fill");
            Portrait = FFView.RequireClass<Image>(statusDetails, "hud-portrait");
            name = FFView.RequireClass<Label>(statusDetails, "hud-name");
            level = FFView.RequireClass<Label>(statusDetails, "hud-level");
            name.enableRichText = level.enableRichText = false;
            // CnGuiCharacter_info uses pMenuSkin.label (Chalet), including the
            // level digits. Keep its accepted Cyrillic-capable replacement.
            FFWidgets.Font(name, true, 12); FFWidgets.Font(level, true, 12);
            // The status card can start hidden. Its first layout can occur much
            // later than the root's and must still establish the full HP width.
            health.RegisterCallback<GeometryChangedEvent>(MeasureHealthBar);
            geometry = _ => Layout();
            View.RegisterCallback(geometry);
            parent.Add(View);
            SetExperienceVisible(false); // Primary localized.expBartype default is zero.
        }

        public void Bind(GameplayUiState snapshot)
        {
            name.text = snapshot.DisplayName;
            // CnGuiCharacter_info.Update formats the source level with Int32.ToString("00").
            level.text = snapshot.Level.ToString("00", CultureInfo.InvariantCulture);
            health.tooltip = snapshot.MaxHp.HasValue ? $"{snapshot.Hp} / {snapshot.MaxHp.Value}" : snapshot.Hp.ToString();
            SetHealth(snapshot.HealthFraction);
            SetExperience(snapshot.FusionMatterFraction);
        }

        public void SetLanguage(string language)
        {
            // The template's inline image can still be unresolved before its first panel layout.
            var frame = FFWidgets.Texture("ui/" + (language == "ru" ? "ru" : "en") + "/gameplay/player/character_info");
            if (frame) playerBackground.style.backgroundImage = new StyleBackground(frame);
        }

        public void SetHealth(float? fraction)
        {
            bool known = fraction.HasValue && float.IsFinite(fraction.Value);
            health.style.visibility = damage.style.visibility = known ? Visibility.Visible : Visibility.Hidden;
            if (!known) { healthInitialized = false; return; }
            healthFraction = Mathf.Clamp01(fraction.Value);
            if (!healthInitialized) { delayedHealth = healthFraction; hold = .4f; healthInitialized = true; }
            DrawHealth();
        }

        public void Tick(float delta)
        {
            if (!healthInitialized) return;
            if (healthFraction >= delayedHealth) { delayedHealth = healthFraction; hold = .4f; }
            else if (hold > 0) hold -= Mathf.Max(0, delta);
            else
            {
                delayedHealth = Mathf.Lerp(delayedHealth, healthFraction, Mathf.Max(0, delta) * 5);
                if (delayedHealth - healthFraction < .001f) delayedHealth = healthFraction;
            }
            DrawHealth();
        }

        void DrawHealth()
        {
            if (fullHealthWidth <= 0) return;
            health.style.width = fullHealthWidth * healthFraction;
            damage.style.width = fullHealthWidth * delayedHealth;
        }

        public void SetExperience(float? fraction)
        {
            // A current value without the original level threshold is not a percentage.
            experienceFraction = fraction.HasValue && float.IsFinite(fraction.Value) ? Mathf.Clamp01(fraction.Value) : (float?)null;
            expFill.style.visibility = experienceFraction.HasValue ? Visibility.Visible : Visibility.Hidden;
            DrawExperience();
        }

        void DrawExperience()
        {
            // Binding occurs before the first panel layout; resolved width is then NaN.
            // Preserve the model value and calculate the source width after attachment.
            float width = parent.resolvedStyle.width;
            expFill.style.width = float.IsFinite(width) && width > 0
                ? Mathf.Max(0, width - 14) * (experienceFraction ?? 0)
                : 0;
        }

        public void SetExperienceVisible(bool visible)
        {
            expFrame.style.display = expFill.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        sealed class BuffCell
        {
            public readonly VisualElement View;
            public readonly Image Icon;
            public readonly Label Timer;
            float fraction = 1;

            public BuffCell(string name, bool circular = false)
            {
                View = FFView.InstantiateRoot(BuffCellAddress);
                View.name = name;
                Icon = FFView.RequireClass<Image>(View, "gameplay-buff-icon");
                Timer = FFView.RequireClass<Label>(View, "gameplay-buff-timer");
                Icon.generateVisualContent = context => DrawBuff(context, Icon, fraction, circular);
            }

            public void SetFraction(float value)
            {
                if (fraction == value) return;
                fraction = value;
                Icon.MarkDirtyRepaint();
            }
        }

        internal void StartVehicleCooldown()
        {
            if (vehicleCell == null)
            {
                vehicleCell = new BuffCell("vehicle-cooldown", circular: true);
                // ES824 is the vehicle dealer's overhead sign. Use its actual particle texture.
                var sign = EffectPrefabs.Load(EffectPrefabs.Resource(824));
                var material = sign && sign.Emitters.Length > 0 ? sign.Emitters[0].WorldMaterial : null;
                vehicleCell.Icon.image = material ? material.GetTexture("_MainTex") : null;
            }
            UpdateVehicleCooldown(Gameplay.VehicleActions.Cooldown);
        }

        internal void UpdateVehicleCooldown(float remaining)
        {
            if (vehicleCell == null) return;
            if (remaining <= 0)
            {
                if (vehicleCell.View.parent != null) vehicleCell.View.RemoveFromHierarchy();
                return;
            }
            if (vehicleCell.View.parent == null) buffStrip.Add(vehicleCell.View);
            vehicleCell.SetFraction(Mathf.Clamp01(remaining / Gameplay.VehicleActions.Cooldown));
            vehicleCell.Timer.style.display = DisplayStyle.None;
        }

        internal static IEnumerable<string> EntryIcons(GameplayUiState state, int conditions, bool animatedNanos)
        {
            var catalog = GameplayUiCatalog.Load();
            var icons = new HashSet<string>(StringComparer.Ordinal);
            for (int slot = 0; slot < state.NanoSlots.Count; slot++)
            {
                if (GameplayNanoHudController.EquippedNano(state, slot) is not GameplayNanoState nano) continue;
                Add(catalog.SkillIcon(nano.SkillId));
                if (!animatedNanos) Add(catalog.Nano(nano.Id)?.IconAddress);
            }
            foreach (int id in ConditionOrder)
                if ((conditions & (1 << (id - 1))) != 0) Add(catalog.BuffIcon(id));
            return icons;

            void Add(string address)
            {
                if (!string.IsNullOrEmpty(address)) icons.Add(address);
            }
        }

        void SyncConditions(int flags)
        {
            // Existing cells stay in order. Insert newly active effects before the vehicle timer.
            int index = 0;
            foreach (int id in ConditionOrder)
            {
                var cell = buffCells[id];
                if ((flags & (1 << (id - 1))) == 0)
                {
                    if (cell?.View.parent != null) cell.View.RemoveFromHierarchy();
                    continue;
                }
                if (cell == null)
                {
                    string address = GameplayUiCatalog.Load().BuffIcon(id);
                    if (string.IsNullOrEmpty(address)) continue;
                    cell = buffCells[id] = new BuffCell("buff-" + id);
                    cell.Icon.image = FFWidgets.Texture(address);
                }
                if (cell.View.parent == null) buffStrip.Insert(index, cell.View);
                index++;
            }
            displayedBuffFlags = flags;
        }

        internal void ShowConditions(int flags, BuffState buffs = null)
        {
            if (displayedBuffFlags != flags) SyncConditions(flags);
            if (flags == 0) return;
            double now = Time.unscaledTimeAsDouble;
            for (int id = 1; id < buffCells.Length; id++)
            {
                var cell = buffCells[id];
                if (cell?.View.parent == null) continue;
                var fraction = buffs?.EggFraction(id, now);
                cell.SetFraction(fraction ?? 1);
                var remaining = fraction.HasValue ? null : buffs?.RemainingSeconds(id, now);
                cell.Timer.style.display = remaining.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
                cell.Timer.text = remaining.HasValue ? Math.Ceiling(remaining.Value).ToString(CultureInfo.InvariantCulture) : "";
            }
        }

        // Sweep clockwise from twelve o'clock with stationary UVs. Keep every corner
        // of a square buff and sample the vehicle icon along a circle instead.
        static void DrawBuff(MeshGenerationContext context, Image icon, float remaining, bool circular)
        {
            if (!icon.image || remaining <= 0) return;
            Rect rect = icon.contentRect;
            float start = (1 - remaining) * 8;
            int firstCorner = 1 + 2 * Mathf.FloorToInt((start + 1) / 2);
            int triangles = circular ? Mathf.CeilToInt(remaining * 48) : 1 + (9 - firstCorner) / 2;
            var mesh = context.Allocate(triangles + 2, triangles * 3, icon.image);
            void Point(Vector2 uv)
            {
                mesh.SetNextVertex(new Vertex
                {
                    position = new Vector3(rect.x + rect.width * uv.x, rect.y + rect.height * uv.y, Vertex.nearZ),
                    uv = new Vector2(uv.x, 1 - uv.y), tint = Color.white
                });
            }
            Point(Vector2.one * .5f);
            float angle = start * Mathf.PI / 4;
            if (circular)
            {
                for (int i = 0; i < triangles; i++)
                {
                    float a = Mathf.Lerp(angle, 2 * Mathf.PI, (float)i / triangles);
                    Point(Vector2.one * .5f + new Vector2(Mathf.Sin(a), -Mathf.Cos(a)) * .5f);
                }
            }
            else
            {
                var edge = new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle));
                Point(Vector2.one * .5f + edge * (.5f / Mathf.Max(Mathf.Abs(edge.x), Mathf.Abs(edge.y))));
                for (int corner = firstCorner; corner < 8; corner += 2)
                    Point(new Vector2(corner <= 3 ? 1 : 0, corner is 3 or 5 ? 1 : 0));
            }
            Point(new Vector2(.5f, 0));
            for (ushort i = 1; i <= triangles; i++)
            {
                mesh.SetNextIndex(0);
                mesh.SetNextIndex(i);
                mesh.SetNextIndex((ushort)(i + 1));
            }
        }

        public void SetVisible(bool visible) => View.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;

        internal void SetRocketAim(bool visible, float distance = RocketLockDistance, bool reloading = false)
        {
            center.EnableInClassList("ui-suppressed", !visible);
            if (!visible)
            {
                bracketGap = MaxBracketGap;
                return;
            }

            center.EnableInClassList("hud-projectile-crosshair--reloading", reloading);
            if (bracketLeft == null) return;
            // CnGuiCharacter_info.OnOwnGUI closes the brackets only when the
            // camera ray crosses a target within lock range, not over terrain.
            float gap = distance < RocketLockDistance
                ? Mathf.Lerp(MaxBracketGap, MinBracketGap, distance / RocketLockDistance)
                : MaxBracketGap;
            bracketGap = Mathf.Lerp(bracketGap, gap, .35f);
            bracketLeft.style.translate = new Translate(-bracketGap, 0);
            bracketRight.style.translate = new Translate(bracketGap, 0);
        }

        public void Layout()
        {
            float width = parent.resolvedStyle.width, height = parent.resolvedStyle.height;
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            float scale = RetrobutionLayout.HudScale(height);
            foreach (var group in new[] { topLeft, center })
            {
                group.style.transformOrigin = new TransformOrigin(0, 0);
                group.style.scale = new Scale(new Vector3(scale, scale, 1));
            }
            center.style.left = (int)width / 2; center.style.top = (int)height / 2;
            expFrame.style.width = width;
            DrawExperience();
        }

        void MeasureHealthBar(GeometryChangedEvent change)
        {
            if (!(change.newRect.width > 0) || !float.IsFinite(change.newRect.width)) return;
            fullHealthWidth = change.newRect.width;
            health.UnregisterCallback<GeometryChangedEvent>(MeasureHealthBar);
            if (healthInitialized) DrawHealth();
        }

        public void Dispose()
        {
            health.UnregisterCallback<GeometryChangedEvent>(MeasureHealthBar);
            View.UnregisterCallback(geometry);
            if (Portrait.panel != null) Portrait.image = null;
            View.RemoveFromHierarchy();
        }
    }
}
