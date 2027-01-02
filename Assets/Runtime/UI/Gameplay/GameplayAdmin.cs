using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        internal string AdminOutputDirectory { get; set; } = System.IO.Path.GetDirectoryName(Application.dataPath);

        internal SettingsPreferences AdminPreferences { get; set; }

        bool AdminAvailable => ChatCommandCatalog.HasAdminAccess(chatUserLevel) && SocialAvailable &&
            session.Snapshot.IsActive && !session.Snapshot.IsTutorial && !rewardPreview && pendingChatReply == null;

        enum AdminPage { Items, Nanos, Npcs }

        bool CanSummonNpc => ChatCommandCatalog.Find("/summon", language).Available('/', chatUserLevel);

        void BindAdmin(VisualElement root)
        {
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(root, "ff-admin-" + role);

            root.Query<Button>(className: "ff-button--primary").ForEach(button => FFWidgets.AutoFit(button));
            var panel = Find<VisualElement>("body");
            var tabs = Find<VisualElement>("tabs");
            var status = Find<Label>("status");
            var catalog = Find<VisualElement>("catalog");
            var mapPanel = Find<VisualElement>("map");
            var switches = Find<VisualElement>("switches");
            var stats = Find<VisualElement>("stats");
            GameplayAdminMap map = null;
            var heading = Find<Label>("title");
            heading.text = T("ui.admin.admin_menu");
            FFWidgets.AutoFit(heading);
            Find<Button>("close").clicked += () => Windows.Close();
            var selectCatalog = BindAdminBrowser(catalog, Status,
                (entry, amount) => _ = Execute(() => GiveAdminItem(entry, amount)),
                (entry, amount) => _ = Execute(() => SummonAdminNpc(entry, amount)));
            var persist = Find<Button>("persist");
            var dialogue = Find<Button>("dialogues");
            BindAdminDialogues(root, dialogue);
            BindAdminWind(root, Find<Button>("wind"));
            BindProfile(Find<Button>("export"), true);
            BindProfile(Find<Button>("import"), false);

            void BindProfile(Button button, bool export)
            {
                string path = System.IO.Path.Combine(AdminOutputDirectory, "PlayerSettings.txt");
                button.text = T(export ? "ui.transfer.export" : "ui.transfer.import");
                button.tooltip = T("ui.transfer.except_graphics") + "\n" + path;
                button.SetEnabled(AdminPreferences != null);
                button.clicked += () =>
                {
                    if (chatPending || !AdminAvailable || Windows.View != root) return;
                    playSound?.Invoke("button");
                    try
                    {
                        if (export) AdminPreferences.ExportProfile(path);
                        else AdminPreferences.ImportProfile(path);
                        // Importing another language may have rebuilt this window.
                        if (Windows.Current == GameplayWindow.Admin)
                        {
                            var message = FFView.RequireClass<Label>(Windows.View, "ff-admin-status");
                            message.RemoveFromClassList("ff-admin-error");
                            message.text = T(export ? "ui.motion.exported" : "ui.transfer.loaded") + (export ? path : "");
                        }
                    }
                    catch (Exception) { Status(T("ui.transfer.error") + " " + path, true); }
                };
            }
            persist.text = T("ui.admin.make_last_summon_permanent");
            persist.clicked += () => _ = Execute(async () =>
            {
                await EditWorld(new AdminRequest { action = "persist" });
                return T("ui.admin.last_summon_saved");
            });
            var refreshStats = BindAdminStats(stats, (key, value) => Execute(() => ApplyAdminValue(key, value)));
            BindTranslationControls(root, Status);
            BindAdminSwitches(switches);
            BindLocationReport(switches, Status);

            var items = Find<Button>("items");
            var nanos = Find<Button>("nanos");
            var character = Find<Button>("character");
            var npcs = Find<Button>("npcs");
            var teleport = Find<Button>("teleport");
            var labels = Find<Button>("labels");
            var nearby = Find<Button>("nearby");
            var quests = Find<Button>("quests");
            var nearPanel = Find<VisualElement>("near-panel");
            var questPanel = Find<VisualElement>("quest-panel");
            var motion = Find<Button>("motion");
            var motionPanel = Find<VisualElement>("motion-panel");
            var routes = Find<Button>("routes");
            var routePanel = Find<VisualElement>("route-panel");
            var refreshRoutes = BindAdminRoutes(routePanel, Execute, Status);
            Action showMotion = null;
            int waypointFilter = 0;
            var achievements = Find<Button>("achievements");
            var achievementPanel = Find<VisualElement>("achievement-panel");
            var refreshAchievements = BindAdminAchievements(achievementPanel, Execute, Status);
            // Keep the persisted tab indices independent of the order in UXML.
            var pages = new[] { items, nanos, character, npcs, teleport, labels, nearby, quests, motion, routes, achievements };
            var refreshNearby = BindAdminNearby(nearPanel, Execute, Status, () => waypointFilter, () => waypointFilter = 0);
            var available = tabs.Query<Button>(className: "ff-admin-tab").ToList()
                .Where(button => CanSummonNpc || button != npcs && button != nearby).ToList();
            var left = Find<Button>("scroll-left");
            var right = Find<Button>("scroll-right");
            const int visibleTabs = 8;
            int first = 0;
            left.clicked += () => Scroll(first - 1);
            right.clicked += () => Scroll(first + 1);
            void Scroll(int index)
            {
                first = Mathf.Clamp(index, 0, Mathf.Max(0, available.Count - visibleTabs));
                for (int i = 0; i < available.Count; i++)
                    available[i].EnableInClassList("ff-admin-offscreen", i < first || i >= first + visibleTabs);
                left.SetEnabled(first > 0);
                right.SetEnabled(first + visibleTabs < available.Count);
            }

            Action refreshQuests = null;
            Tab(items, T("ui.admin.items"));
            Tab(nanos, T("ui.admin.nanos"));
            Tab(character, T("ui.admin.character"));
            if (CanSummonNpc) Tab(npcs, T("ui.admin.npc"));
            else npcs.AddToClassList("ff-admin-hidden");
            Tab(teleport, T("ui.admin.teleport"));
            Tab(labels, T("ui.admin.labels"));
            if (CanSummonNpc) Tab(nearby, T("ui.admin.nearby"));
            else nearby.AddToClassList("ff-admin-hidden");
            Tab(quests, T("ui.admin.quest"));
            Tab(motion, T("ui.motion.tab"));
            Tab(routes, T("ui.routes.tab"));
            Tab(achievements, T("ui.database.achievements"));
            refreshQuests = BindAdminQuests(questPanel, Execute, Status, type =>
            {
                waypointFilter = type;
                Select(nearby);
            });
            int lastTab = PlayerPrefs.GetInt("FFOne.Admin.Tab", 0);
            Select((uint)lastTab < pages.Length && !pages[lastTab].ClassListContains("ff-admin-hidden") ? pages[lastTab] : items);
            root.RegisterCallback<DetachFromPanelEvent>(_ => PlayerPrefs.Save());

            void Tab(Button button, string text)
            {
                var caption = FFView.RequireClass<Label>(button, "ff-admin-tab-label");
                caption.SetCopy(text);
                FFWidgets.AutoFit(caption);
                button.clicked += () =>
                {
                    if (button.ClassListContains("ff-admin-current")) return;
                    playSound?.Invoke("button");
                    Select(button);
                };
            }

            void Select(Button active)
            {
                int index = available.IndexOf(active);
                Scroll(Mathf.Clamp(first, index - visibleTabs + 1, index));
                if (active != achievements && !achievementPanel.ClassListContains("ff-admin-hidden")) closeAdminPopup?.Invoke();
                achievementPanel.EnableInClassList("ff-admin-hidden", active != achievements);
                if (active != nearby) waypointFilter = 0;
                PlayerPrefs.SetInt("FFOne.Admin.Tab", Array.IndexOf(pages, active));
                nearPanel.EnableInClassList("ff-admin-hidden", active != nearby);
                questPanel.EnableInClassList("ff-admin-hidden", active != quests);
                motionPanel.EnableInClassList("ff-admin-hidden", active != motion);
                routePanel.EnableInClassList("ff-admin-hidden", active != routes);
                foreach (var button in tabs.Children())
                    button.EnableInClassList("ff-admin-current", button == active);
                catalog.EnableInClassList("ff-admin-hidden", active != items && active != nanos && active != npcs);
                stats.EnableInClassList("ff-admin-hidden", active != character);
                persist.EnableInClassList("ff-admin-hidden", active != npcs);
                dialogue.EnableInClassList("ff-admin-hidden", active != npcs);
                mapPanel.EnableInClassList("ff-admin-hidden", active != teleport);
                switches.EnableInClassList("ff-admin-hidden", active != labels);
                if (active == achievements)
                    refreshAchievements();
                else if (active == routes)
                    Activate(refreshRoutes);
                else if (active == motion)
                {
                    showMotion ??= BindAdminMotion(motionPanel, Status);
                    showMotion();
                }
                else if (active == nearby)
                    Activate(() => _ = Execute(refreshNearby));
                else if (active == quests)
                    refreshQuests();
                else if (active == npcs && !adminTemplatesLoaded)
                {
                    selectCatalog(AdminPage.Npcs);
                    Activate(() => _ = Execute(async () =>
                    {
                        var reply = await EditWorld(new AdminRequest { action = "catalog" });
                        if (disposed || Windows.View != root) return "";
                        adminTemplates = reply.rows;
                        adminTemplatesLoaded = true;
                        adminNpcEntries = null;
                        selectCatalog(AdminPage.Npcs);
                        return T("ui.admin.choose_an_npc_monster_group_or_egg");
                    }));
                }
                else if (active == teleport)
                {
                    var state = session.Snapshot;
                    Vector3? position = state.MapNumber == 0 ? state.WorldPosition : null;
                    if (map == null) map = new GameplayAdminMap(mapPanel, language, position, command => _ = Execute(() => TeleportAdmin(command)));
                    else map.SetPlayer(position);
                    Status(T("ui.admin.click_to_mark_a_destination_drag_to"), false);
                }
                else if (active == character)
                {
                    refreshStats();
                    Status(T("ui.admin.set_your_level_and_movement_taros_and"), false);
                }
                else if (active == labels)
                    Status(T("ui.admin.changes_apply_immediately_close_the_menu_to"), false);
                else selectCatalog(active == npcs ? AdminPage.Npcs : active == nanos ? AdminPage.Nanos : AdminPage.Items);

                // The window factory binds the initial page before it attaches the root.
                void Activate(Action action)
                {
                    if (root.panel != null) action();
                    else root.schedule.Execute(() =>
                    {
                        if (Windows.View == root && active.ClassListContains("ff-admin-current")) action();
                    });
                }
            }

            void Status(string text, bool error)
            {
                status.text = text;
                status.EnableInClassList("ff-admin-error", error);
            }

            async Task Execute(Func<Task<string>> request)
            {
                if (Windows.View != root || chatPending || !AdminAvailable) return;
                chatPending = true;
                panel.SetEnabled(false);
                tabs.SetEnabled(false);
                Status(T("ui.admin.waiting_for_the_server"), false);
                try
                {
                    playSound?.Invoke("button");
                    string result = await request();
                    if (disposed || Windows.View != root) return;
                    if (result == null) Windows.Close();
                    else Status(result, false);
                }
                catch (Exception error)
                {
                    if (disposed || socialToken.IsCancellationRequested) return;
                    if (Windows.View == root) Status(error.Message, true);
                    else ShowSystemChat(error.Message);
                }
                finally
                {
                    chatPending = false;
                    if (!disposed)
                    {
                        UpdateChatSend();
                        if (Windows.View == root)
                        {
                            panel.SetEnabled(true);
                            tabs.SetEnabled(true);
                        }
                    }
                }
            }
        }

        async Task<string> GiveAdminItem(GameplayItemPresentation entry, int amount)
        {
            string command = AdminGrantCommand(entry, amount);
            if (entry.ItemType == 19)
                await AwaitChatReply(() => SendWorldChat(command), ProtocolGameplay.NanoCreate,
                    p => p.Length == 28 && Protocol0104.Read16(p, 20) == entry.ItemId, 0x31000054);
            else await SendWorldChat(command); // /item already awaits the matching inventory slot.
            var result = ChatLine.Localized("ui.hud.chat.reward.grant",
                template => template.Replace("{item}", entry.Name + (amount > 1 ? " × " + amount : "")));
            if (!disposed) ShowSystemChat(result);
            return result.Resolve(language);
        }

        async Task<string> TeleportAdmin(string command)
        {
            await AwaitChatReply(() => SendWorldChat(command), ProtocolTravel.WarpOk, _ => true, ProtocolTravel.WarpFail);
            return null;
        }

        async Task<string> SummonAdminNpc(AdminNpcEntry entry, int amount)
        {
            if (!CanSummonNpc || !locationDebugWorld || !locationDebugWorld.Player)
                throw new InvalidOperationException(T("ui.admin.summoning_unavailable"));
            await EditWorld(new AdminRequest
            {
                action = "summon", count = amount,
                row = new AdminPlacement { ty = entry.Type, kind = entry.Kind, group = entry.Group }
            });
            return T("ui.admin.summoned") + entry.Name + $" × {amount}";
        }

        Action<AdminPage> BindAdminBrowser(VisualElement root, Action<string, bool> status,
            Action<GameplayItemPresentation, int> grant, Action<AdminNpcEntry, int> summon)
        {
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(root, "ff-admin-" + role);
            var search = Find<TextField>("search");
            var typeLabel = Find<Label>("type");
            var category = Find<VisualElement>("category");
            var list = Find<ListView>("list");
            var empty = Find<Label>("empty");
            var detail = Find<VisualElement>("detail");
            var preview = Find<Image>("preview");
            var name = Find<Label>("name");
            var meta = Find<Label>("meta");
            var description = Find<ScrollView>("description");
            var copy = Find<Label>("copy");
            var quantity = Find<VisualElement>("quantity");
            var amount = Find<TextField>("amount");
            var countInput = new PadQuantity(amount, 1, 1);
            var less = Find<Button>("less");
            var more = Find<Button>("more");
            var give = Find<Button>("grant");
            int type = -1;
            AdminPage page = AdminPage.Items;
            object selected = null;
            search.textEdition.placeholder = T("ui.admin.name_or_id");
            empty.text = T("ui.admin.no_results");
            Find<Label>("amount-label").text = T("ui.admin.quantity");
            string Pref(string name) => $"FFOne.Admin.{page}.{name}";
            int LastType() => page == AdminPage.Npcs ? 3 : AdminTypeKeys.Length - 1;
            Find<Button>("prev").clicked += () => Filter(type == -1 ? LastType() : type - 1);
            Find<Button>("next").clicked += () => Filter(type == LastType() ? -1 : type + 1);
            search.RegisterValueChangedCallback(_ => Filter(type));
            list.makeItem = () =>
            {
                var row = FFView.InstantiateClass("ui/views/Retrobution/AdminRow", "ff-admin-row");
                row.userData = (FFView.RequireClass<Image>(row, "ff-admin-icon"),
                    FFView.RequireClass<Label>(row, "ff-admin-row-name"), FFView.RequireClass<Label>(row, "ff-admin-row-type"));
                return row;
            };
            list.bindItem = (row, index) =>
            {
                var (icon, title, caption) = ((Image, Label, Label))row.userData;
                var entry = list.itemsSource[index];
                icon.image = Icon(entry);
                title.text = Name(entry);
                caption.text = Caption(entry);
            };
            list.selectionChanged += selection => Show(selection.FirstOrDefault());
            amount.RegisterValueChangedCallback(_ => Validate());
            less.clicked += () => Step(-1);
            more.clicked += () => Step(1);
            give.clicked += () =>
            {
                if (!Validate()) return;
                if (selected is AdminNpcEntry npc) summon(npc, Count());
                else grant((GameplayItemPresentation)selected, Count());
            };
            root.RegisterCallback<AttachToPanelEvent>(_ => session.ContentChanged += RefreshAccess);
            root.RegisterCallback<DetachFromPanelEvent>(_ => session.ContentChanged -= RefreshAccess);
            void RefreshAccess(GameplayUiState state)
            {
                if (selected is GameplayItemPresentation item)
                    give.SetEnabled(AdminGrantError(item, Count()) == null);
            }
            return nextPage =>
            {
                page = nextPage;
                search.SetValueWithoutNotify(PlayerPrefs.GetString(Pref("Search"), ""));
                category.EnableInClassList("ff-admin-hidden", page == AdminPage.Nanos);
                detail.EnableInClassList("ff-admin-npc-detail", page == AdminPage.Npcs);
                give.text = page switch
                {
                    AdminPage.Npcs => T("ui.admin.summon"),
                    AdminPage.Nanos => T("ui.admin.give_nano"),
                    _ => T("ui.admin.give_item")
                };
                Filter(page == AdminPage.Nanos ? -1 : Mathf.Clamp(PlayerPrefs.GetInt(Pref("Type"), -1), -1, LastType()));
            };

            string Name(object entry) => entry is AdminNpcEntry npc ? npc.Name : ((GameplayItemPresentation)entry).Name;
            Texture2D Icon(object entry) => entry is AdminNpcEntry npc ? AdminNpcIcon(npc) :
                AdminCatalogIcon((GameplayItemPresentation)entry);
            int Limit() => selected is AdminNpcEntry ? 100 : AdminMaxCount((GameplayItemPresentation)selected);

            string Caption(object entry)
            {
                if (entry is AdminNpcEntry npc)
                {
                    string role = npc.Kind != 0 ? npc.Role : npc.Hostile ? T("ui.admin.monster") : string.IsNullOrEmpty(npc.Role) ? "NPC" : npc.Role;
                    return $"{role}    #{npc.Type}";
                }
                var item = (GameplayItemPresentation)entry;
                string level = item.RequiredLevel > 0 ? T("ui.admin.lv") + item.RequiredLevel : "";
                return $"{AdminTypeName(item.ItemType)}    #{item.ItemId}{level}";
            }

            void Filter(int itemType)
            {
                type = itemType;
                PlayerPrefs.SetInt(Pref("Type"), type);
                PlayerPrefs.SetString(Pref("Search"), search.value ?? "");
                bool npcs = page == AdminPage.Npcs;
                typeLabel.text = !npcs ? AdminTypeName(type) : type switch
                {
                    0 => "NPC", 1 => T("ui.admin.monsters"), 2 => T("ui.admin.eggs"),
                    3 => T("ui.admin.mob_groups"), _ => T("ui.admin.all")
                };
                IList results = npcs ? AdminNpcCatalog(search.value, type) :
                    AdminCatalog(page == AdminPage.Nanos, search.value, type);
                bool hasResults = results.Count > 0;
                empty.EnableInClassList("ff-admin-hidden", hasResults);
                list.EnableInClassList("ff-admin-hidden", !hasResults);
                list.SetSelectionWithoutNotify(Array.Empty<int>());
                list.itemsSource = results;
                if (hasResults)
                {
                    list.SetSelectionWithoutNotify(new[] { 0 });
                    list.ScrollToItem(0);
                }
                Show(hasResults ? results[0] : null);
            }

            void Show(object entry)
            {
                selected = entry;
                detail.EnableInClassList("ff-admin-hidden", entry == null);
                if (entry == null) { status("", false); return; }
                preview.image = Icon(entry);
                name.text = Name(entry);
                meta.text = Caption(entry);
                copy.text = entry is AdminNpcEntry npc
                    ? npc.Kind == 1 ? npc.Role : T("ui.admin.level_level_hp_maxhp").Substitute("{level}", npc.Level.ToString()).Substitute("{maxHp}", npc.MaxHp.ToString())
                    : ((GameplayItemPresentation)entry).Description;
                description.scrollOffset = Vector2.zero;
                amount.SetValueWithoutNotify("1");
                countInput.Maximum = Limit();
                quantity.EnableInClassList("ff-admin-hidden", countInput.Maximum <= 1);
                Validate();
            }

            int Count() => int.TryParse(amount.value, out var value) ? value : 0;

            void Step(int delta)
            {
                if (selected == null) return;
                countInput.Adjust(delta);
            }

            bool Validate()
            {
                if (selected == null) return false;
                int count = Count();
                string error = selected is AdminNpcEntry
                    ? count is >= 1 and <= 100 ? null : T("ui.admin.enter_a_quantity_from_1_to_100")
                    : AdminGrantError((GameplayItemPresentation)selected, count);
                give.SetEnabled(error == null);
                less.SetEnabled(count > 1);
                more.SetEnabled(count < Limit());
                string message = page switch
                {
                    AdminPage.Npcs => T("ui.admin.temporary_npcs_appear_at_your_position_step"),
                    AdminPage.Nanos => T("ui.admin.choose_a_nano_to_add_to_your"),
                    _ => T("ui.admin.the_item_goes_into_the_first_free")
                };
                status(error ?? message, error != null);
                return error == null;
            }
        }

        void BindAdminSwitches(VisualElement root)
        {
            FFView.RequireClass<Label>(root, "ff-admin-coordinates").text = T("ui.admin.coordinates");
            FFView.RequireClass<Label>(root, "ff-admin-debug").text = T("ui.admin.diagnostics");
            Bind("npc", T("ui.admin.npcs"));
            Bind("mob", T("ui.admin.monsters"));
            Bind("self", T("ui.admin.my_character"));
            Bind("pc", T("ui.admin.other_players"));
            Bind("nano", T("ui.admin.my_nano"));
            Bind("target", T("ui.admin.target"));
            Bind("shiny", T("ui.admin.collectibles"));
            Bind("transport", T("ui.admin.transport"));
            Bind("camera", T("ui.admin.camera"));
            Bind("viewid", T("ui.admin.entity_ids"), () => showDebugIds);
            Bind("viewcol", T("ui.admin.colliders"), () => showCollider);
            Bind("viewnetinfo", T("ui.admin.network"), () => showTraffic);
            Bind("speedometer", T("ui.admin.speedometer"), () => showSpeedometer);
            menuCamera = FFView.RequireClass<Button>(root, "ff-admin-free-camera");
            menuCamera.text = T("ui.admin.free_camera");
            menuCamera.SetEnabled(cameraWorld && cameraWorld.CanEnterDetachedCamera(false));
            menuCamera.clicked += () =>
            {
                if (!AdminAvailable || Windows.Current != GameplayWindow.Admin) return;
                playSound?.Invoke("button");
                EnterDetachedCamera(false);
            };

            void Bind(string key, string caption, Func<bool> enabled = null)
            {
                var button = FFView.RequireClass<Button>(root, "ff-admin-" + key);
                button.clicked += () =>
                {
                    if (!AdminAvailable || Windows.Current != GameplayWindow.Admin) return;
                    playSound?.Invoke("button");
                    if (enabled == null) SetLocationDebug(new[] { key });
                    else SetChatDiagnostics(key, Array.Empty<string>());
                    Refresh();
                };
                Refresh();
                void Refresh()
                {
                    bool active = enabled?.Invoke() ?? chatLocations.Includes(key);
                    button.EnableInClassList("ff-admin-current", active);
                    button.text = caption.WithSuffix("   " + (active ? T("ui.admin.on") : T("ui.admin.off")));
                }
            }
        }
    }
}
