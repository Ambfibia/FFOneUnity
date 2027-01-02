using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class GameplayRewardCounters
    {
        const string FusionMatter = "fusion-matter";
        const string Taros = "taros";
        readonly VisualElement root;
        readonly Counter fusionMatter, taros;
        readonly DropLane crates, potions, boosts, eggs;
        readonly VisualElement inventoryFull;
        readonly Label questNotice;
        readonly Queue<(int npc, int item, bool found)> questLoot = new();
        float questNoticeRemaining;
        bool questNoticeFound;
        bool bagIsFull, showingFull;
        float nextBagCheck, fullRemaining;
        readonly Action<string> playSound;
        string language;
        bool initialized;
        float stepClock;

        public GameplayRewardCounters(VisualElement hud, VisualElement notificationLayer, string language, Action<string> playSound)
        {
            this.playSound = playSound;
            root = FFView.RequireClass<VisualElement>(hud, "reward-counters");
            questNotice = root.Q<Label>(className: "reward-quest-notice");
            fusionMatter = new Counter(root, "reward-counter--fusion", FusionMatter);
            taros = new Counter(root, "reward-counter--taros", Taros);
            crates = new DropLane(root, "crate", "ui.gameplay.reward.crate");
            inventoryFull = root.Q(className: "reward-inventory-full");
            potions = new DropLane(root, "potion", "ui.gameplay.reward.potions");
            boosts = new DropLane(root, "boost", "ui.gameplay.reward.boosts");
            eggs = new DropLane(root, "egg", null);
            notificationLayer.Add(root);
            if (questNotice != null) notificationLayer.Add(questNotice);
            SetLanguage(language);
        }

        public void Remove()
        {
            questNotice?.RemoveFromHierarchy();
            root.RemoveFromHierarchy();
        }

        internal static string ArtAddress(string locale, string art) => "ui/" + locale + "/gameplay/rewards/" + art;

        public static async Task PreloadAsync(string language, CancellationToken cancellation)
        {
            async Task Load(string art)
            {
                if (language == "ru" && await ContentAssets.GetAsync<Texture2D>(ArtAddress("ru", art), cancellation)) return;
                await ContentAssets.GetAsync<Texture2D>(ArtAddress("en", art), cancellation);
            }
            await Task.WhenAll(Load(FusionMatter), Load(Taros));
        }

        public void SetLanguage(string language)
        {
            this.language = language;
            fusionMatter.SetLanguage(language);
            taros.SetLanguage(language);
        }

        internal static Vector2 CounterOrigin(float width, Vector2 chatSize)
        {
            const float gap = 8;
            float left = chatSize.x + gap + 172;
            float right = width - 243 - gap - 170;
            // The counters straddle the pivot. On narrow screens the chat and
            // Nano belt leave no room for both, so use the row above them.
            return left <= right ? new Vector2(Mathf.Clamp(width / 2, left, right), 0)
                : new Vector2(width / 2, Mathf.Max(chatSize.y, 121) + gap);
        }

        public void Layout(float width, float height, Vector2 chatSize)
        {
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            float scale = RetrobutionLayout.HudScale(height);
            var origin = CounterOrigin(width / scale, chatSize);
            root.style.left = origin.x * scale;
            root.style.bottom = origin.y * scale;
            root.style.scale = new Scale(new Vector3(scale, scale, 1));
            // This label is a sibling of the counters so it can float above the world.
            if (questNotice != null)
            {
                questNotice.style.scale = root.style.scale;
                questNotice.style.maxWidth = width / scale - 32;
            }
        }

        public void Receive(GameplayUiState previous, GameplayUiState reward)
        {
            if (reward.IsTutorial) return;
            if (reward.Taros > previous.Taros) playSound?.Invoke("taros");
            if (reward.FusionMatter > previous.FusionMatter) playSound?.Invoke("fusionmatter");
            bool potionOnly = reward.NanoBattery > previous.NanoBattery &&
                reward.Taros <= previous.Taros && reward.FusionMatter <= previous.FusionMatter;
            foreach (var item in reward.Inventory)
            {
                var before = previous.Inventory[item.Slot];
                if (!item.IsGainOver(before)) continue;
                potionOnly = false;
                // RustyFusion replaces the chest in place before confirming its opening.
                // That confirmation owns the sound even when the reward is equipment.
                if (before.ItemType != 9)
                {
                    if (item.ItemType == 0) playSound?.Invoke("weapon_unequipped");
                    else if (item.ItemType is >= 1 and <= 3) playSound?.Invoke("clothing_unequipped");
                }
                bool crate = item.ItemType == 9 && GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId, language)?.ChestKind == 0;
                crates.Enqueue(1, crate ? null : "ui.gameplay.reward.item");
            }
            if (potionOnly) playSound?.Invoke("nano_potion");
            potions.Enqueue(reward.NanoBattery - previous.NanoBattery);
            boosts.Enqueue(reward.WeaponBattery - previous.WeaponBattery);
            fusionMatter.Receive(previous.FusionMatter, reward.FusionMatter, initialized);
            taros.Receive(previous.Taros, reward.Taros, initialized);
            initialized = true;
        }

        public void SetInventoryFull(bool value) => bagIsFull = value;

        public void Reset()
        {
            questLoot.Clear();
            questNoticeRemaining = 0;
            questNotice?.RemoveFromClassList("reward-quest-notice--visible");
            bagIsFull = showingFull = false;
            nextBagCheck = fullRemaining = 0;
            inventoryFull?.RemoveFromClassList("reward-drop--visible");
            initialized = false;
            stepClock = 0;
            fusionMatter.Reset();
            taros.Reset();
            crates.Reset();
            potions.Reset();
            boosts.Reset();
            eggs.Reset();
        }

        public void QueueEgg(int skill, int buff, bool fullHealth) => eggs.EnqueuePower(skill, buff, fullHealth);
        public void RecordEggHealing(int amount) => eggs.RecordHealing(amount);

        public void QueueQuestLoot(int npc, int item, bool found) => questLoot.Enqueue((npc, item, found));

        void TickQuestLoot(float delta, bool visible)
        {
            if (questNotice == null) return;
            questNoticeRemaining = Mathf.Max(0, questNoticeRemaining - delta);
            if (questNoticeRemaining <= 0 && questLoot.Count > 0)
            {
                var (npc, item, found) = questLoot.Dequeue();
                string mob = LocalizationCatalog.Lookup("content.npc." + npc + ".name", language);
                string name = LocalizationCatalog.Lookup("content.quest_item." + item + ".name", language);
                string key = found ? "ui.gameplay.reward.quest_found" : "ui.gameplay.reward.quest_missing";
                questNotice.text = FFStyle.Caption(LocalizationCatalog.Lookup(key, language).Substitute("{mob}", mob).Substitute("{item}", name));
                questNoticeFound = found;
                questNotice.EnableInClassList("reward-quest-notice--found", found);
                questNotice.EnableInClassList("reward-quest-notice--missing", !found);
                questNoticeRemaining = 3;
            }
            questNotice.EnableInClassList("reward-quest-notice--visible", visible && questNoticeRemaining > 0);
            if (questNoticeRemaining > 0)
            {
                float height = questNotice.parent.resolvedStyle.height;
                float scale = RetrobutionLayout.HudScale(height);
                float start = height * .25f;
                float travel = Mathf.Clamp01(1 - questNoticeRemaining);
                float room = (questNotice.parent.resolvedStyle.width - questNotice.layout.width * scale) * .5f - 8;
                float dx = questNoticeFound && room > 0 ? Mathf.Min(room, 100 * scale) : 0;
                float dy = questNoticeFound ? 280 * scale - start : 150 * scale;
                questNotice.style.translate = new Translate(dx * travel, dy * travel);
                questNotice.style.opacity = Mathf.Min(1, questNoticeRemaining);
            }
        }

        public void Tick(float delta, bool visible, bool showBagWarning)
        {
            // A teammate can finish a fight while we have the chat open.
            // Keep the notification lifetime until the HUD can display it.
            if (!visible) delta = 0;
            TickQuestLoot(delta, visible);
            crates.Tick(delta, visible, language);
            fullRemaining = Mathf.Max(0, fullRemaining - delta);
            nextBagCheck += delta;
            if (!crates.Active && nextBagCheck > 1.5f)
            {
                nextBagCheck = 0;
                if (bagIsFull && !showingFull) fullRemaining = 2;
                showingFull = bagIsFull;
            }
            if (inventoryFull != null)
            {
                inventoryFull.EnableInClassList("reward-drop--visible", visible && showBagWarning && showingFull && !crates.Active);
                if (showingFull) PositionDrop(inventoryFull, fullRemaining);
            }
            potions.Tick(delta, visible, language);
            boosts.Tick(delta, visible, language);
            eggs.Tick(delta, visible, language, potions.Active);
            if (!fusionMatter.Visible && !taros.Visible) return;
            stepClock += delta;
            if (stepClock > .1f)
            {
                bool fmMoved = fusionMatter.Step(delta);
                bool tarosMoved = taros.Step(delta);
                if (fmMoved || tarosMoved) stepClock = 0;
            }
            // FFOneClient preserves the original FM timer gate on both lanes.
            bool fade = fusionMatter.Remaining < 1;
            fusionMatter.Draw(visible, fade);
            taros.Draw(visible, fade);
        }

        static void PositionDrop(VisualElement panel, float remaining)
        {
            float fraction = Mathf.Max(remaining * .5f, 0);
            // Bounce up from the resting row so the caption never crosses the currency counters.
            float bounce = Mathf.Abs(Mathf.Sin(Mathf.PI * Mathf.Pow(2 - fraction, 3))) * fraction * fraction;
            panel.style.translate = new Translate(0, Length.Percent(-30 * bounce));
        }

        sealed class DropLane
        {
            sealed class Healing
            {
                public bool StartedFull;
                public int Restored;
            }

            readonly VisualElement panel;
            readonly Label label;
            readonly string textKey;
            readonly Image powerIcon;
            readonly Queue<(int count, int skill, int buff, Healing healing, string caption)> drops = new();
            float remaining;
            string drawnLanguage;
            public bool Active => drops.Count != 0;

            public DropLane(VisualElement root, string role, string textKey)
            {
                this.textKey = textKey;
                panel = root.Q(className: "reward-drop--" + role);
                label = panel?.Q<Label>(className: "reward-drop-text");
                if (role == "egg") powerIcon = FFView.RequireClass<Image>(panel, "reward-egg-icon");
                if (label != null) FFWidgets.AutoFit(label);
            }

            public void Enqueue(int count, string caption = null)
            {
                if (count <= 0 || label == null) return;
                if (!Active) remaining = 2;
                drops.Enqueue((count, 0, 0, null, caption ?? textKey));
            }

            public void EnqueuePower(int skill, int buff, bool fullHealth)
            {
                if (!Active) remaining = 2;
                var healing = buff == ProtocolBuff.Heal ? new Healing { StartedFull = fullHealth } : null;
                drops.Enqueue((0, skill, buff, healing, null));
            }

            public void RecordHealing(int amount)
            {
                // Only the latest healing pickup owns the active effect. Its notice can
                // still be behind another egg when the server sends both healing ticks.
                Healing latest = null;
                foreach (var drop in drops)
                    if (drop.healing != null) latest = drop.healing;
                if (latest == null) return;
                latest.Restored += amount;
                if (latest == drops.Peek().healing) drawnLanguage = null;
            }

            public void Reset()
            {
                drops.Clear();
                drawnLanguage = null;
                panel?.RemoveFromClassList("reward-drop--visible");
            }

            public void Tick(float delta, bool visible, string language, bool stacked = false)
            {
                if (!Active) return;
                remaining -= delta;
                if (remaining < -2)
                {
                    drops.Dequeue();
                    drawnLanguage = null;
                    if (!Active) { panel.RemoveFromClassList("reward-drop--visible"); return; }
                    remaining = 2;
                }
                panel.EnableInClassList("reward-drop--visible", visible);
                if (!visible) return;
                if (powerIcon != null) panel.EnableInClassList("reward-drop--egg-stacked", stacked);
                if (drawnLanguage != language)
                {
                    var (count, skill, buff, healing, caption) = drops.Peek();
                    if (powerIcon != null)
                    {
                        var catalog = GameplayUiCatalog.Load();
                        powerIcon.image = FFWidgets.Texture(buff == 0 ? catalog.SkillIcon(skill) : catalog.BuffIcon(buff));
                        if (healing?.Restored > 0) label.text = "+" + healing.Restored.ToString(CultureInfo.InvariantCulture) + " HP";
                        else if (healing?.StartedFull == true) label.text = LocalizationCatalog.Lookup("ui.reward_counters.health_full", language);
                        else label.text = catalog.SkillName(skill, language);
                    }
                    else
                    {
                        label.text = LocalizationCatalog.Lookup(caption, language).TrimEnd()
                            .Substitute("{count}", count.ToString(CultureInfo.InvariantCulture));
                    }
                    FFWidgets.FitTree(panel);
                    drawnLanguage = language;
                }
                PositionDrop(panel, remaining);
                panel.style.opacity = Mathf.Clamp01(2 + remaining);
            }
        }

        sealed class Counter
        {
            readonly VisualElement panel;
            readonly Image background;
            readonly System.Collections.Generic.List<Label> digits;
            readonly string art;
            int current, target, drawn = -1;

            public Counter(VisualElement parent, string role, string art)
            {
                this.art = art;
                panel = FFView.RequireClass<VisualElement>(parent, role);
                background = FFView.RequireClass<Image>(panel, "reward-counter-art");
                digits = panel.Query<Label>(className: "reward-counter-digit").ToList();
            }

            public float Remaining { get; private set; }
            public bool Visible => current != target || Remaining > 0;

            public void SetLanguage(string language)
            {
                var localized = language == "ru" ? FFWidgets.Texture(ArtAddress("ru", art)) : null;
                background.image = localized ? localized : FFWidgets.Texture(ArtAddress("en", art));
            }

            public void Receive(int previous, int value, bool initialized)
            {
                current = initialized ? Math.Min(current, previous) : previous;
                target = value;
                if (target > previous) Remaining = 2;
            }

            public bool Step(float delta)
            {
                if (current == target)
                {
                    Remaining = Mathf.Max(0, Remaining - delta);
                    return false;
                }
                long difference = (long)target - current;
                current += Math.Sign(difference) * (int)Math.Clamp(Math.Abs(difference) / 5, 1, 10);
                return true;
            }

            public void Draw(bool visible, bool fade)
            {
                panel.EnableInClassList("reward-counter--visible", visible && Visible);
                if (!visible || !Visible) return;
                panel.style.opacity = fade ? Mathf.Clamp01(Remaining) : 1;
                if (drawn == current) return;
                drawn = current;
                int divisor = 100_000_000;
                for (int i = 0; i < digits.Count; i++, divisor /= 10)
                    digits[i].text = (i == 0 ? current / divisor : current / divisor % 10).ToString(CultureInfo.InvariantCulture);
            }

            public void Reset()
            {
                current = target = 0;
                drawn = -1;
                Remaining = 0;
                panel.RemoveFromClassList("reward-counter--visible");
            }
        }
    }
}
