using System.Globalization;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class GameplayTargetHud
    {
        static readonly string[] AffinityBacks = { "blue_icon", "red_icon", "yellow_icon" };
        static readonly string[] AffinityIcons = { "a_icon", "b_icon", "c_icon" };
        static readonly string[] MatchIcons = { "nano_win", "nano_draw", "nano_lose" };

        internal const string Art = "ui/en/gameplay/shared/";
        internal const string AffinityArt = "ui/en/gameplay/nano/affinity/";
        readonly VisualElement info, hpBar, damage, hostileDisk, friendlyDisk;
        readonly Image frame, portraitImage, affinityBack, affinityFront, affinityIcon, matchup, nanoReticle;
        readonly Image[] reticles = new Image[3];
        const string ReticleAddress = "ui/views/Retrobution/TargetReticle";
        readonly Label name, levelLabel;
        readonly VisualElement conditions;
        readonly Image[] conditionIcons = new Image[25];
        readonly VisualElement nanoInfo, nanoStamina, nanoDamage;
        readonly Label nanoName;
        readonly Image nanoSkill;
        int nanoId, skillId, maximumStamina;
        int conditionFlags;

        internal void SetConditions(int flags)
        {
            if (conditionFlags == flags) return;
            conditionFlags = flags;
            int index = 0;
            for (int i = 0; i < conditionIcons.Length; i++)
            {
                var icon = conditionIcons[i];
                if ((flags & (1 << i)) == 0)
                {
                    if (icon?.parent != null) icon.RemoveFromHierarchy();
                    continue;
                }
                if (icon == null)
                {
                    string address = GameplayUiCatalog.Load().BuffIcon(i + 1);
                    if (string.IsNullOrEmpty(address)) continue;
                    icon = conditionIcons[i] = new Image { pickingMode = PickingMode.Ignore, image = FFWidgets.Texture(address) };
                    icon.AddToClassList("ff-target-condition");
                }
                if (icon.parent == null) conditions.Insert(index, icon);
                index++;
            }
        }
        readonly VisualElement root;
        object owner;
        NetworkEntityView playerActor;
        GameplayNpcPortrait playerPortrait;
        string language;
        internal bool Visible => info.style.display.value == DisplayStyle.Flex;
        internal VisualElement HealthHint => Visible && targetHostile ? info : null;
        float delayedHealth, hold, delayedStamina, staminaHold;
        bool targetHostile;
        int tickFrame = -1;

        internal GameplayTargetHud(VisualElement root, string prefix)
        {
            this.root = root;
            var template = FFView.InstantiateRoot("ui/views/Retrobution/TargetHud");
            root.Add(template);
            info = Bind<VisualElement>("info");
            conditions = Bind<VisualElement>("conditions");
            frame = Bind<Image>("frame");
            hostileDisk = Bind<VisualElement>("hostile-disk");
            affinityBack = Bind<Image>("affinity-back");
            portraitImage = Bind<Image>("portrait");
            affinityFront = Bind<Image>("affinity-front");
            affinityIcon = Bind<Image>("affinity-icon");
            damage = Bind<VisualElement>("hp-damage");
            hpBar = Bind<VisualElement>("hp");
            name = Bind<Label>("name");
            levelLabel = Bind<Label>("level");
            nanoInfo = Bind<VisualElement>("nano-info");
            nanoName = Bind<Label>("nano-name");
            nanoStamina = Bind<VisualElement>("nano-stamina");
            nanoDamage = Bind<VisualElement>("nano-damage");
            nanoSkill = Bind<Image>("nano-skill");
            FFWidgets.AutoFit(nanoName);
            friendlyDisk = Bind<VisualElement>("friendly-disk");
            matchup = Bind<Image>("matchup");
            reticles[0] = FFView.InstantiateRoot<Image>(ReticleAddress);
            reticles[0].name = prefix + "-target-reticle";
            template.Add(reticles[0]);
            nanoReticle = Bind<Image>("nano-reticle");
            T Bind<T>(string role) where T : VisualElement
            {
                var control = FFView.RequireClass<T>(template, "ff-target-" + role);
                control.name = prefix + "-target-" + role;
                return control;
            }
        }

        internal void Hide()
        {
            info.style.display = DisplayStyle.None;
            HideReticles();
            owner = null;
            SetPlayerPortrait(null);
        }

        void HideReticles()
        {
            nanoReticle.style.display = DisplayStyle.None;
            foreach (var reticle in reticles)
                if (reticle != null) reticle.style.display = DisplayStyle.None;
        }

        internal void Bind(object actor, string displayName, int? level, bool hostile, float? hp, int style,
            int? nanoStyle, Texture portrait, string locale)
        {
            info.style.display = DisplayStyle.Flex;
            HideReticles();

            bool changed = !ReferenceEquals(owner, actor) || language != locale;
            if (changed)
            {
                owner = actor;
                language = locale;
                targetHostile = hostile;
                hostileDisk.style.display = hostile ? DisplayStyle.Flex : DisplayStyle.None;
                friendlyDisk.style.display = hostile ? DisplayStyle.None : DisplayStyle.Flex;
                frame.image = FFWidgets.Texture(playerActor ? "ui/" + locale + "/gameplay/player/character_info" :
                    hostile ? "ui/" + locale + "/gameplay/shared/mop_info" : Art + "npc_info");
                bool affinity = hostile && style >= 0 && style < 3;
                affinityBack.image = affinityFront.image = affinity ? FFWidgets.Texture(AffinityArt + AffinityBacks[style]) : null;
                affinityIcon.image = affinity ? FFWidgets.Texture(AffinityArt + AffinityIcons[style]) : null;
                affinityBack.style.display = affinityFront.style.display = affinityIcon.style.display = affinity ? DisplayStyle.Flex : DisplayStyle.None;
                Layout();
            }
            if (!playerActor) portraitImage.image = portrait;
            portraitImage.style.display = portraitImage.image ? DisplayStyle.Flex : DisplayStyle.None;
            name.text = displayName;
            levelLabel.text = level?.ToString("00", CultureInfo.InvariantCulture) ?? "";
            levelLabel.style.display = level.HasValue && (hostile || playerActor) ? DisplayStyle.Flex : DisplayStyle.None;
            hpBar.style.display = damage.style.display = (hostile || playerActor) && hp.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
            // TickHud is also called before input. Animate the damage trail only once
            // per rendered frame, using the same hold and decay as the player panel.
            float delta = tickFrame != Time.frameCount ? Time.unscaledDeltaTime : 0;
            tickFrame = Time.frameCount;
            float health = hp.GetValueOrDefault();
            UpdateDamage(health, changed, delta, ref delayedHealth, ref hold);
            float barWidth = playerActor ? 186 : 199;
            hpBar.style.width = barWidth * health;
            damage.style.width = barWidth * delayedHealth;
            BindPlayerStatus(changed, delta);
            int affinityResult = FFOne.Tutorial.TutorialTargetHudLayout.Matchup(hostile ? style : -1, nanoStyle);
            matchup.style.display = affinityResult >= 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (affinityResult >= 0)
            {
                matchup.image = FFWidgets.Texture(Art + MatchIcons[affinityResult]);
                if (matchup.image) FFWidgets.Rect(matchup, 0, 0, matchup.image.width, matchup.image.height);
            }
        }

        static void UpdateDamage(float value, bool reset, float delta, ref float delayed, ref float remaining)
        {
            if (reset || value >= delayed) { delayed = value; remaining = .4f; }
            else if (remaining > 0) remaining -= delta;
            else
            {
                delayed = Mathf.Lerp(delayed, value, delta * 5);
                if (delayed - value < .001f) delayed = value;
            }
        }

        void BindPlayerStatus(bool changed, float delta)
        {
            var peer = playerActor ? playerActor.Entity : null;
            bool active = peer?.NanoId > 0;
            info.EnableInClassList("ff-target-info--nano", active);
            nanoInfo.style.display = active ? DisplayStyle.Flex : DisplayStyle.None;
            if (!active) { nanoId = 0; return; }
            changed |= nanoId != peer.NanoId || skillId != peer.NanoSkill;
            if (changed)
            {
                nanoId = peer.NanoId;
                skillId = peer.NanoSkill;
                var catalog = GameplayUiCatalog.Load();
                var nano = catalog.Nano(nanoId, language);
                nanoName.text = nano?.Name ?? "";
                nanoSkill.image = FFWidgets.Texture(catalog.SkillIcon(skillId));
                maximumStamina = nano?.NanoMaxStamina ?? 0;
            }
            float stamina = maximumStamina > 0 ? Mathf.Clamp01((float)peer.NanoStamina / maximumStamina) : 0;
            UpdateDamage(stamina, changed, delta, ref delayedStamina, ref staminaHold);
            nanoStamina.style.width = Length.Percent(stamina * 100);
            nanoDamage.style.width = Length.Percent(delayedStamina * 100);
        }

        internal void SetPlayerPortrait(NetworkEntityView actor)
        {
            if (ReferenceEquals(playerActor, actor)) return;
            playerActor = actor;
            if (!actor)
            {
                playerPortrait?.Dispose();
                playerPortrait = null;
                return;
            }
            playerPortrait ??= GameplayNpcPortrait.ForPlayer(portraitImage, () => playerActor);
        }

        internal void AimAt(Camera camera, Vector3 feet, float actorHeight, bool hostile, bool nanoReady = false,
            float? overheadTop = null, int slot = 0, bool night = false)
        {
            if (!Visible || !camera) return;
            // PrintName projects the attack and conversation icons at different heights.
            var point = camera.WorldToViewportPoint(feet + Vector3.up * (actorHeight * (hostile ? .5f : .8f)));
            if (point.z <= 0) return;
            float width = root.resolvedStyle.width, height = root.resolvedStyle.height;
            if (!float.IsFinite(width) || !float.IsFinite(height)) return;
            var reticle = reticles[slot];
            if (reticle == null)
            {
                reticle = FFView.InstantiateRoot<Image>(ReticleAddress);
                reticle.name = reticles[0].name + "-" + (slot + 1);
                reticles[0].parent.Add(reticle);
                reticles[slot] = reticle;
            }
            reticle.image = FFWidgets.Texture(Art + (!hostile ? "target_icon2" : slot == 0 ? "target_icon1a" : "target_icon1b"));
            float scale = RetrobutionLayout.HudScale(height);
            var rect = FFOne.Tutorial.TutorialTargetHudLayout.Reticle(
                new Vector2(point.x * width, (1 - point.y) * height), hostile, scale, slot > 0);
            if (overheadTop.HasValue)
            {
                // The talk icon has a transparent centre. Keep its lower edge above
                // the world-space service or quest symbol even at close range.
                var top = camera.WorldToViewportPoint(new Vector3(feet.x, overheadTop.Value, feet.z));
                rect.y = Mathf.Min(rect.y, (1 - top.y) * height - rect.height - 3 * scale);
            }
            FFWidgets.Rect(reticle, rect);
            float pulse = .5f + (Mathf.Sin(Time.time * 5) + 1) * .25f;
            float brightness = night && overheadTop.HasValue ? pulse * (1 - WorldDaylight.OverheadDimming) : pulse;
            reticle.tintColor = new Color(brightness, brightness, brightness, pulse);
            reticle.style.display = DisplayStyle.Flex;
            if (nanoReady) ShowNanoReticle(point, width, height);
        }

        internal void AimNanoAt(Camera camera, Vector3 center)
        {
            var point = camera.WorldToViewportPoint(center);
            float width = root.resolvedStyle.width, height = root.resolvedStyle.height;
            if (point.z > 0 && float.IsFinite(width) && float.IsFinite(height)) ShowNanoReticle(point, width, height);
        }

        void ShowNanoReticle(Vector3 point, float width, float height)
        {
            nanoReticle.image = FFWidgets.Texture(Art + "nano_skill_target");
            var size = new Vector2(74, 80) * RetrobutionLayout.HudScale(height);
            FFWidgets.Rect(nanoReticle, new Rect(new Vector2(point.x * width, (1 - point.y) * height) - size / 2, size));
            nanoReticle.style.display = DisplayStyle.Flex;
        }

        internal void Layout()
        {
            float width = root.resolvedStyle.width, height = root.resolvedStyle.height;
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            float scale = RetrobutionLayout.HudScale(height), panelWidth = targetHostile ? 290 : 255;
            // Both discs extend below the 66 px frame. Keep the full height authored in UXML.
            info.style.left = (width - panelWidth * scale) / 2;
            info.style.top = 5 * scale;
            info.style.width = panelWidth;
            frame.style.width = panelWidth;
            info.style.scale = new Scale(new Vector3(scale, scale, 1));
        }

    }
}
