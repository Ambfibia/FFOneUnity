using System;
using System.Collections.Generic;
using FFOne.Content;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal static class GameplayJournalView
    {
        static readonly string[] MissionBanners = {
            "mission/guide-banners/edd", "mission/guide-banners/dexter", "mission/guide-banners/mojo",
            "mission/guide-banners/ben", "mission/guide-banners/computress", "journal/nano_banner", "journal/world_banner"
        };

        static void BindPlacement(VisualElement root)
        {
            var panel = FFView.RequireClass<VisualElement>(root, "ff-journal-window");
            root.RegisterCallback<GeometryChangedEvent>(_ => Place(root, panel));
            panel.RegisterCallback<GeometryChangedEvent>(_ => Place(root, panel));
        }

        internal static void Place(VisualElement root, VisualElement panel)
        {
            float viewportWidth = root.layout.width, viewportHeight = root.layout.height;
            float width = panel.layout.width, height = panel.layout.height;
            if (!(viewportWidth > 0 && viewportHeight > 0 && width > 0 && height > 0)) return;
            float scale = Mathf.Min(RetrobutionLayout.HudScale(viewportHeight),
                Mathf.Min(viewportWidth / (width + 24), viewportHeight / (height + 24)));
            var center = new Vector2(viewportWidth / 2, viewportHeight / 2);
            FFWidgets.ScaledRect(panel, new Rect(center.x - width / 2, center.y - height / 2, width, height), scale, center);
        }

        internal static void Localize(VisualElement root, string language)
        {
            BindPlacement(root);
            root.EnableInClassList("ff-journal-root--russian", language == "ru");
            root.Query<TextElement>().ForEach(text => text.enableRichText = false);
            root.Query<ScrollView>().ForEach(scroll => scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden);
            FFView.RequireClass<Button>(root, "ff-journal-action-close").tooltip = LocalizationCatalog.Lookup("ui.journal_view.close", language);
            FFView.RequireClass<Button>(root, "ff-journal-action-help").tooltip = LocalizationCatalog.Lookup("ui.journal_view.help", language);
            var active = FFView.RequireClass<Label>(root, "ff-tab-active-label");
            var completed = FFView.RequireClass<Label>(root, "ff-tab-completed-label");
            FFWidgets.AutoFit(active);
            FFWidgets.AutoFit(completed);

            FFView.RequireClass<Label>(root, "ff-journal-frame-label").SetCopy(LocalizationCatalog.Lookup("ui.journal.caption.mission_journal", language));
            FFView.RequireClass<Label>(root, "ff-journal-empty-label").SetCopy(LocalizationCatalog.Lookup("ui.journal.caption.no_mission_selected", language));
            FFView.RequireClass<Label>(root, "ff-journal-active-background-label").SetCopy(LocalizationCatalog.Lookup("ui.journal.caption.active_mission_list", language));
            active.SetCopy(LocalizationCatalog.Lookup("ui.journal.caption.active", language));
            string completedCaption = LocalizationCatalog.Lookup("ui.journal.caption.completed", language);
            completed.SetCopy(completedCaption);
            FFView.RequireClass<Label>(root, "ff-journal-completed-background-label").SetCopy(completedCaption);
        }

        internal static void SetArchive(VisualElement root, bool archived)
        {
            root.EnableInClassList("ff-journal-root--archive", archived);
            var active = FFView.RequireClass<Button>(root, "ff-tab-active");
            var completed = FFView.RequireClass<Button>(root, "ff-tab-completed");
            active.EnableInClassList("retro-on", !archived);
            completed.EnableInClassList("retro-on", archived);
            // Only the inactive tab is a toggle in DoWindowRight. Its hit area
            // overlaps the selected caption by 17 logical pixels.
            active.pickingMode = archived ? PickingMode.Position : PickingMode.Ignore;
            completed.pickingMode = archived ? PickingMode.Ignore : PickingMode.Position;
            active.focusable = archived;
            completed.focusable = !archived;

            // The selected shape is part of the full list frame. Its edge covers the
            // inactive texture's overlap while the buttons retain their original hit rectangles.
            var frame = FFView.RequireClass<VisualElement>(root,
                archived ? "ff-journal-completed-state" : "ff-journal-active-background");
            (archived ? active : completed).PlaceBehind(frame);
            (archived ? completed : active).PlaceInFront(frame);
        }

        internal sealed class MissionList
        {
            readonly Dictionary<int, Category> categories = new();
            readonly ScrollView scroll;

            internal MissionList(VisualElement root, string language, Action<string> playSound,
                bool includeTechnical = false, bool tutorial = false)
            {
                scroll = FFView.RequireClass<ScrollView>(root, "ff-journal-list");
                if (!tutorial) scroll.AddToClassList("ff-journal-list--grouped");
                var groups = FFView.RequireClass<VisualElement>(scroll, "ff-tutorial-mission-groups");
                bool ru = language == "ru";
                Add(WorldMissionDefinition.Nano, "nano");
                Add(WorldMissionDefinition.Guide, "guide");
                Add(WorldMissionDefinition.World, "world");
                if (tutorial) return;
                Add(WorldMissionDefinition.WorldEvent, "event", LocalizationCatalog.Lookup("ui.journal_view.world_events", language));
                Add(WorldMissionDefinition.Temporary, "temporary", LocalizationCatalog.Lookup("ui.journal_view.temporary_missions", language));
                Add(WorldMissionDefinition.Secret, "secret", LocalizationCatalog.Lookup("ui.journal_view.secret_missions", language));
                if (includeTechnical)
                    Add(WorldMissionDefinition.Technical, "technical", LocalizationCatalog.Lookup("ui.journal_view.technical_missions", language));

                void Add(int type, string role, string title = null)
                {
                    title ??= LocalizationCatalog.Lookup("ui.mission.journal.category." + role, language);
                    categories.Add(type, new Category(groups, role, title, WorldMissionDefinition.Capacity(type), playSound));
                }
            }

            internal bool Includes(WorldMissionDefinition rule) => rule != null && categories.ContainsKey(rule.MissionType);

            internal VisualElement Rows(WorldMissionDefinition rule) => categories[rule.MissionType].Rows;
            internal string Caption(WorldMissionDefinition rule) => categories[rule.MissionType].Caption;

            internal void Clear()
            {
                foreach (var category in categories.Values) category.Rows.Clear();
            }

            internal void ChangeTab()
            {
                scroll.scrollOffset = Vector2.zero;
                foreach (var category in categories.Values) category.SetExpanded(true);
            }

            internal void ShowCounts(bool archive)
            {
                foreach (var category in categories.Values) category.ShowCount(archive);
            }

            sealed class Category
            {
                internal readonly VisualElement Rows;
                internal readonly string Caption;
                readonly Button toggle;
                readonly Label count;
                readonly int? capacity;

                internal Category(VisualElement list, string role, string caption, int? capacity, Action<string> playSound)
                {
                    Caption = caption;
                    this.capacity = capacity;
                    var group = FFView.InstantiateClass("ui/views/Retrobution/MissionRow", "ff-tutorial-mission-category");
                    group.AddToClassList("ff-tutorial-mission-category--" + role);
                    list.Add(group);
                    var title = FFView.RequireClass<Label>(group, "ff-tutorial-mission-category-title");
                    title.text = caption;
                    FFWidgets.AutoFit(title);
                    Rows = FFView.RequireClass<VisualElement>(group, "ff-tutorial-mission-category-rows");
                    count = FFView.RequireClass<Label>(group, "ff-tutorial-mission-category-count");
                    toggle = FFView.RequireClass<Button>(group, "ff-journal-expand");
                    toggle.clicked += () =>
                    {
                        playSound?.Invoke("button");
                        SetExpanded(!toggle.ClassListContains("retro-on"));
                    };
                }

                internal void SetExpanded(bool expanded)
                {
                    toggle.EnableInClassList("retro-on", expanded);
                    Rows.EnableInClassList("ff-journal-rows--collapsed", !expanded);
                }

                internal void ShowCount(bool archive)
                {
                    int used = Rows.childCount;
                    count.text = archive || !capacity.HasValue ? used.ToString() : $"{used}/{capacity}";
                    if (!archive && used == 0)
                        Rows.Add(FFView.InstantiateClass("ui/views/Retrobution/MissionRow", "ff-journal-empty-slot"));
                }
            }
        }

        internal static Texture2D MissionIcon(WorldMissionDefinition rule) => FFWidgets.Texture("ui/en/gameplay/journal/" +
            (rule?.MissionType == 2 ? "nrnanoicon" : rule?.MissionType == 1 ? "nrcomicon" : "world_icon"));

        internal static VisualElement AddRow(VisualElement root, string title, string objective, Action select = null, Action track = null,
            bool tracked = false, WorldMissionDefinition rule = null, VisualElement destination = null,
            string language = "en")
        {
            var row = FFView.InstantiateClass("ui/views/Retrobution/MissionRow", "ff-mission-row");
            row.Query<TextElement>().ForEach(text => text.enableRichText = false);
            var titleLabel = FFView.RequireClass<Label>(row, "ff-row-title-label");
            var objectiveLabel = FFView.RequireClass<Label>(row, "ff-row-objective-label");
            titleLabel.text = title;
            objectiveLabel.text = objective;
            // The archive can contain hundreds of compact entries. Only the
            // expanded task needs its contact portrait.
            var icon = FFView.RequireClass<Image>(row, "ff-mission-row-icon");
            icon.image = MissionIcon(rule);
            row.userData = (icon, rule?.JournalNpc ?? 0, language);
            var selection = FFView.RequireClass<Button>(row, "ff-select-mission");
            selection.SetEnabled(select != null);
            var tracking = FFView.RequireClass<Button>(row, "ff-track-mission");
            tracking.SetEnabled(track != null);
            tracking.style.display = track != null ? DisplayStyle.Flex : DisplayStyle.None;
            tracking.EnableInClassList("retro-on", tracked);
            tracking.tooltip = LocalizationCatalog.Lookup("ui.journal_view.track_mission", language);
            row.EnableInClassList("ff-mission-row--tracked", tracked && track == null);
            row.EnableInClassList("ff-mission-row--current", tracked);
            row.EnableInClassList("ff-mission-row--russian", language == "ru");
            FFView.RequireClass<Label>(row, "ff-mission-row-current-caption").SetCopy(
                LocalizationCatalog.Lookup("ui.mission.journal.current", language));
            if (track != null)
            {
                tracking.clicked += track;
                if (!tracked) selection.userData = tracking;
            }
            if (select != null)
            {
                selection.clickable.clickedWithEventInfo += evt =>
                {
                    // Reuse the tracking action only on the second click of the same expanded row.
                    if (evt is IPointerEvent pointer && pointer.pointerType == UnityEngine.UIElements.PointerType.mouse &&
                        pointer.button == 0 && pointer.clickCount == 2 && row.ClassListContains("ff-mission-row--selected") &&
                        !tracked && track != null && tracking.enabledInHierarchy)
                        track();
                    else select();
                };
            }
            (destination ?? FFView.RequireClass<ScrollView>(root, "ff-journal-list")).Add(row);
            return row;
        }

        internal static void SelectRow(VisualElement root, VisualElement row)
        {
            root.Q(className: "ff-mission-row--selected")?.RemoveFromClassList("ff-mission-row--selected");
            row.AddToClassList("ff-mission-row--selected");
            if (row.userData is ValueTuple<Image, int, string> contact)
            {
                var (icon, npc, language) = contact;
                var portrait = ContactPortrait(npc, language);
                if (portrait) icon.image = portrait;
                row.EnableInClassList("ff-mission-row--no-icon", icon.image == null);
                row.userData = null;
            }
        }

        internal static string LevelText(WorldMissionDefinition rule, string language)
        {
            if (rule == null) return "";
            string difficulty = rule.Difficulty switch
            {
                0 => LocalizationCatalog.Lookup("ui.journal_view.easy", language),
                2 => LocalizationCatalog.Lookup("ui.journal_view.hard", language),
                _ => LocalizationCatalog.Lookup("ui.journal_view.normal", language)
            };
            return LocalizationCatalog.Lookup("ui.journal.caption.level", language)
                .Substitute("{level}", rule.MinimumLevel.ToString()).Substitute("{difficulty}", difficulty);
        }

        internal static void ShowDetails(VisualElement root, WorldMissionDefinition rule, string title,
            string description, string language, bool offered = false, bool completed = false, GameplayMissionRewards rewards = null,
            bool archived = false)
        {
            FFView.RequireClass<VisualElement>(root, "ff-journal-empty").style.display = DisplayStyle.None;
            var details = FFView.RequireClass<VisualElement>(root, "ff-journal-details");
            details.style.display = DisplayStyle.Flex;
            var titleLabel = FFView.RequireClass<Label>(details, "ff-mission-title-label");
            bool turnIn = completed && !archived;
            bool dialog = offered || turnIn;
            // Keep a trailing chapter number such as "(Part 1 of 5)" on one line.
            titleLabel.text = !dialog || title == null ? title : LocalizedText.Transform(title, text =>
            {
                int suffix = text.EndsWith(")", StringComparison.Ordinal) ? text.LastIndexOf(" (", StringComparison.Ordinal) : -1;
                return suffix < 0 ? text : text.Substring(0, suffix + 1) + text.Substring(suffix + 1).Replace(' ', '\u00a0');
            });
            FFWidgets.AutoFit(titleLabel);
            string heading = LocalizationCatalog.Lookup("ui.journal.caption." + (archived ? "notes" :
                offered ? "offer" : completed ? "completion" : "details"), language);
            FFView.RequireClass<Label>(details, "ff-mission-details-heading-label").SetCopy(heading);
            var banner = SetBanner(details, rule);
            var icon = FFView.RequireClass<Image>(details, "ff-mission-detail-icon");
            icon.image = MissionIcon(rule);
            // The loaded banner contains its own category emblem.
            icon.style.display = banner || !icon.image ? DisplayStyle.None : DisplayStyle.Flex;
            FFView.RequireClass<Label>(details, "ff-mission-level-label").text = LevelText(rule, language);
            var scroll = details.Q<ScrollView>(className: "mission-description");
            scroll.Q<Label>(className: "mission-description-copy").text = description;
            // Progress and tracking updates can rebind the page while it is being read.
            var page = (rule?.TaskId, offered, completed, archived);
            bool pageChanged = !page.Equals(details.userData);
            if (pageChanged)
            {
                details.userData = page;
                scroll.scrollOffset = Vector2.zero;
            }
            details.Q<Label>(className: "mission-clock").style.display = DisplayStyle.None;
            BindRewards(details, rewards, rule, language, pageChanged);
            root.EnableInClassList("ff-journal-root--offer", offered);
            root.EnableInClassList("ff-journal-root--dialog", dialog);
            details.EnableInClassList("ff-journal-details--offer", offered);
            details.EnableInClassList("ff-journal-details--dialog", dialog);
            details.EnableInClassList("ff-journal-details--complete", archived);
            if (dialog)
                FFView.RequireClass<Label>(details, "ff-mission-dialog-caption").SetCopy(
                    LocalizationCatalog.Lookup(turnIn ? "ui.journal.caption.completion_dialog" : "ui.journal.caption.offer_dialog", language));
        }

        static void BindRewards(VisualElement details, GameplayMissionRewards rewards, WorldMissionDefinition rule, string language, bool pageChanged)
        {
            var panel = FFView.RequireClass<VisualElement>(details, "ff-mission-reward");
            var itemCards = FFView.RequireClass<VisualElement>(panel, "ff-mission-reward-items");
            var currencyCards = FFView.RequireClass<VisualElement>(panel, "ff-mission-reward-currencies");
            var intro = FFView.RequireClass<Label>(panel, "ff-mission-reward-intro");
            var scroll = FFView.RequireClass<ScrollView>(panel, "ff-mission-reward-scroll");
            itemCards.Clear();
            currencyCards.Clear();
            if (pageChanged) scroll.scrollOffset = Vector2.zero;
            intro.text = LocalizationCatalog.Lookup("ui.journal_view.you_will_receive_the_following_items", language);
            intro.EnableInClassList("ff-mission-reward-intro--visible", rewards?.Items.Count > 0);
            var catalog = GameplayUiCatalog.Load();
            var nano = rule?.MissionType == 2 && rule.GrantedNanoId > 0 ? catalog.Nano(rule.GrantedNanoId, language) : null;
            var heading = FFView.RequireClass<Label>(panel, "ff-mission-reward-heading");
            heading.SetCopy(LocalizationCatalog.Lookup(nano != null && rewards?.HasAny != true
                ? "ui.journal_view.nano" : "ui.journal_view.reward", language));
            var nanoPanel = FFView.RequireClass<VisualElement>(panel, "ff-mission-nano-reward");
            nanoPanel.EnableInClassList("ff-mission-nano-reward--visible", nano != null);
            panel.EnableInClassList("ff-mission-reward--nano", nano != null);
            var image = FFView.RequireClass<Image>(nanoPanel, "ff-mission-nano-icon");
            if (image.userData is not NanoPortrait portrait)
                image.userData = portrait = new NanoPortrait(image);
            portrait.Bind(nano?.NanoModelResource, FFWidgets.Texture(nano?.IconAddress));

            var powers = FFView.RequireClass<VisualElement>(nanoPanel, "ff-mission-nano-powers");
            powers.Clear();
            if (nano != null)
            {
                var copy = catalog.JournalNanoCopy(nano.ItemId, nano.Name, language);
                FFView.RequireClass<Label>(nanoPanel, "ff-mission-nano-name").text = copy.name;
                FFView.RequireClass<Label>(nanoPanel, "ff-mission-nano-attribute").text = copy.attribute;
                FFView.RequireClass<Label>(nanoPanel, "ff-mission-nano-requirement").text = copy.requirement.Substitute(": ", ":\n");
                foreach (var tune in catalog.Tunes(nano.ItemId))
                {
                    var power = FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "ff-mission-nano-power");
                    FFView.RequireClass<Image>(power, "ff-mission-nano-power-icon").image = FFWidgets.Texture(catalog.SkillIcon(tune.Skill));
                    var powerCopy = catalog.JournalNanoPower(nano.ItemId, tune, language);
                    FFView.RequireClass<Label>(power, "ff-mission-nano-power-name").text = powerCopy.name;
                    FFView.RequireClass<Label>(power, "ff-mission-nano-power-kind").text = powerCopy.kind;
                    FFView.RequireClass<Label>(power, "ff-mission-nano-power-description").text = powerCopy.description;
                    powers.Add(power);
                }
            }
            if (rewards != null)
            {
                foreach (var item in rewards.Items)
                    AddCard(itemCards, item.Name, item.RequiredLevel > 0 ? LocalizationCatalog.Lookup("ui.journal_view.level", language).WithSuffix(item.RequiredLevel.ToString()) : "",
                        item.IconAddress);
                AddCurrency(rewards.FusionMatter, LocalizationCatalog.Lookup("ui.journal_view.fusion_matter", language), "ui/en/gameplay/mission/journal/fmicon");
                AddCurrency(rewards.Taros, LocalizationCatalog.Lookup("ui.journal_view.taros", language), "ui/en/gameplay/journal/tarosicon");
            }
            panel.style.display = nano != null || rewards?.HasAny == true ? DisplayStyle.Flex : DisplayStyle.None;

            void AddCurrency(int amount, string name, string icon)
            {
                if (amount > 0) AddCard(currencyCards, name, amount.ToString(), icon, currency: true);
            }

            static void AddCard(VisualElement list, string name, string detail, string address, bool currency = false)
            {
                var card = FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "ff-mission-reward-card");
                card.EnableInClassList("ff-mission-reward-card--currency", currency);
                FFView.RequireClass<Image>(card, "ff-mission-reward-icon").image = FFWidgets.Texture(address);
                FFView.RequireClass<Label>(card, "ff-mission-reward-name").text = name;
                FFView.RequireClass<Label>(card, "ff-mission-reward-detail").text = detail;
                card.tooltip = string.IsNullOrEmpty(detail) ? name : name + "\n" + detail;
                list.Add(card);
            }
        }

        sealed class NanoPortrait
        {
            readonly Image image;
            string resource;
            Texture fallback;
            GameplayNanoRenderStage stage;
#if UNITY_EDITOR
            IVisualElementScheduledItem editorRender;
#endif
            internal NanoPortrait(Image image)
            {
                this.image = image;
                image.RegisterCallback<AttachToPanelEvent>(_ => Start());
                image.RegisterCallback<DetachFromPanelEvent>(_ => Stop());
            }

            internal void Bind(string model, Texture icon)
            {
                fallback = icon;
                if (resource == model && stage) return;
                Stop();
                resource = model;
                Start();
            }

            void Start()
            {
                if (stage) return;
                image.image = fallback;
                if (image.panel == null || string.IsNullOrEmpty(resource)) return;
                stage = GameplayNanoRenderStage.CreateJournalStage();
                stage.Bind(0, image, resource, 0);
#if UNITY_EDITOR
                if (!Application.isPlaying)
                    editorRender = image.schedule.Execute(() => { if (stage) stage.RenderEditorFrame(); }).Every(64);
#endif
            }

            void Stop()
            {
#if UNITY_EDITOR
                editorRender?.Pause();
                editorRender = null;
#endif
                if (stage) stage.Dispose();
                stage = null;
                image.image = fallback;
            }
        }

        static Texture2D ContactPortrait(int npc, string language) => npc > 0 ? FFWidgets.Texture(GameplayUiCatalog.Load().NpcPortrait(npc, language)) : null;

        internal static void BindContact(VisualElement root, int npc, string location, string language)
        {
            var contact = root.Q(className: "mission-journal-contact");
            if (contact == null) return;
            contact.style.display = npc > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (npc <= 0) return;
            string key = "content.npc." + npc + ".name";
            string speaker = LocalizationCatalog.Lookup(key, language);
            if (speaker == key) speaker = WorldNpcCatalog.Load().Find(npc)?.Name ?? "";
            var nameLabel = FFView.RequireClass<Label>(contact, "mission-contact-name");
            var locationLabel = FFView.RequireClass<Label>(contact, "mission-contact-location");
            nameLabel.text = speaker;
            locationLabel.text = location;
            FFWidgets.AutoFit(nameLabel);
            FFWidgets.AutoFit(locationLabel);
            var portrait = ContactPortrait(npc, language);
            contact.EnableInClassList("mission-journal-contact--no-portrait", portrait == null);
            FFView.RequireClass<Image>(contact, "mission-contact-portrait").image = portrait;
        }

        // cnMissionJournal.DoWindowLeft, primary component 1618, GuideBannerTex[0..6].
        // Slot 3 uses the accepted earlier Ben banner from the native retention recipe.
        static Texture SetBanner(VisualElement details, WorldMissionDefinition rule)
        {
            var banner = details.Q<Image>(className: "mission-banner");
            int index = rule == null ? -1 : rule.MissionType == 1 ? rule.RequiredGuide - 1 : rule.MissionType == 2 ? 5 : 6;
            banner.image = index >= 0 && index < MissionBanners.Length ? FFWidgets.Texture("ui/en/gameplay/" + MissionBanners[index]) : null;
            return banner.image;
        }

        internal static string CompletionCaption(string language) =>
            LocalizationCatalog.Lookup("ui.journal_view.complete_mission", language);

        internal static Button PrimaryAction(VisualElement root, string caption, Action action, bool completion = false)
        {
            var button = root.Q<Button>(className: "mission-primary");
            button.style.display = DisplayStyle.Flex;
            button.EnableInClassList("mission-primary--complete", completion);
            var label = button.Q<Label>(className: "mission-primary-copy");
            label.text = caption;
            FFWidgets.AutoFit(label);
            if (button.userData is Action previous) button.clicked -= previous;
            button.userData = action;
            button.clicked += action;
            return button;
        }
    }
}
