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
        bool AdminAvailable => chatUserLevel <= ChatCommandCatalog.Developer && SocialAvailable &&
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
            Find<Label>("title").text = T("ADMIN MENU", "МЕНЮ АДМИНИСТРАТОРА");
            Find<Button>("close").clicked += () => Windows.Close();
            var selectCatalog = BindAdminBrowser(catalog, Status,
                (entry, amount) => _ = Execute(() => GiveAdminItem(entry, amount)),
                (entry, amount) => _ = Execute(() => SummonAdminNpc(entry, amount)));
            var persist = Find<Button>("persist");
            persist.text = T("Make last summon permanent", "Сделать последний призыв постоянным");
            persist.clicked += () => _ = Execute(async () =>
            {
                await EditWorld(new AdminRequest { action = "persist" });
                return T("Last summon saved.", "Последний призыв сохранён.");
            });
            var refreshStats = BindAdminStats(stats, (key, value) => Execute(() => ApplyAdminValue(key, value)));
            BindAdminSwitches(switches);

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
            int waypointFilter = 0;
            var pages = new[] { items, nanos, character, npcs, teleport, labels, nearby, quests };
            var refreshNearby = BindAdminNearby(nearPanel, Execute, Status, () => waypointFilter, () => waypointFilter = 0);
            Action refreshQuests = null;
            refreshQuests = BindAdminQuests(questPanel, Execute, Status, type =>
            {
                waypointFilter = type;
                Select(nearby);
            });
            Tab(items, T("ITEMS", "ПРЕДМЕТЫ"));
            Tab(nanos, T("NANOS", "НАНО"));
            Tab(character, T("CHARACTER", "ПЕРСОНАЖ"));
            if (CanSummonNpc) Tab(npcs, "NPC");
            else npcs.AddToClassList("ff-admin-hidden");
            Tab(teleport, T("TELEPORT", "ТЕЛЕПОРТ"));
            Tab(labels, T("LABELS", "МЕТКИ"));
            if (CanSummonNpc) Tab(nearby, T("NEARBY", "РЯДОМ"));
            else nearby.AddToClassList("ff-admin-hidden");
            Tab(quests, T("QUEST", "КВЕСТ"));
            int lastTab = PlayerPrefs.GetInt("FFOne.Admin.Tab", 0);
            Select((uint)lastTab < pages.Length && !pages[lastTab].ClassListContains("ff-admin-hidden") ? pages[lastTab] : items);
            root.RegisterCallback<DetachFromPanelEvent>(_ => PlayerPrefs.Save());

            void Tab(Button button, string text)
            {
                FFView.RequireClass<Label>(button, "ff-admin-tab-label").text = text;
                button.clicked += () =>
                {
                    if (button.ClassListContains("ff-admin-current")) return;
                    playSound?.Invoke("button");
                    Select(button);
                };
            }

            void Select(Button active)
            {
                if (active != nearby) waypointFilter = 0;
                PlayerPrefs.SetInt("FFOne.Admin.Tab", Array.IndexOf(pages, active));
                nearPanel.EnableInClassList("ff-admin-hidden", active != nearby);
                questPanel.EnableInClassList("ff-admin-hidden", active != quests);
                foreach (var button in tabs.Children())
                    button.EnableInClassList("ff-admin-current", button == active);
                catalog.EnableInClassList("ff-admin-hidden", active != items && active != nanos && active != npcs);
                stats.EnableInClassList("ff-admin-hidden", active != character);
                persist.EnableInClassList("ff-admin-hidden", active != npcs);
                mapPanel.EnableInClassList("ff-admin-hidden", active != teleport);
                switches.EnableInClassList("ff-admin-hidden", active != labels);
                if (active == nearby)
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
                        return T("Choose an NPC, monster, group or egg.", "Выберите NPC, моба, группу или яйцо.");
                    }));
                }
                else if (active == teleport)
                {
                    var state = session.Snapshot;
                    Vector3? position = state.MapNumber == 0 ? state.WorldPosition : null;
                    if (map == null) map = new GameplayAdminMap(mapPanel, language, position, command => _ = Execute(() => TeleportAdmin(command)));
                    else map.SetPlayer(position);
                    Status(T("Click to mark a destination. Drag to pan and scroll to zoom.",
                        "Выберите точку щелчком. Перетаскивайте карту мышью, меняйте масштаб колесом."), false);
                }
                else if (active == character)
                {
                    refreshStats();
                    Status(T("Set your level and movement. Taros and Fusion Matter are added to your balance.",
                        "Таро и материя слияния прибавляются к текущему балансу."), false);
                }
                else if (active == labels)
                    Status(T("Changes apply immediately. Close the menu to see the labels.",
                        "Настройки применяются сразу. Закройте меню, чтобы увидеть метки."), false);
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
                Status(T("Waiting for the server...", "Ожидаем ответ сервера..."), false);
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
            var result = T("Received — ", "Получено — ") + entry.Name + (amount > 1 ? " × " + amount : "");
            if (!disposed) ShowSystemChat(result);
            return result;
        }

        async Task<string> TeleportAdmin(string command)
        {
            await AwaitChatReply(() => SendWorldChat(command), ProtocolTravel.WarpOk, _ => true, ProtocolTravel.WarpFail);
            return null;
        }

        async Task<string> SummonAdminNpc(AdminNpcEntry entry, int amount)
        {
            if (!CanSummonNpc || !locationDebugWorld || !locationDebugWorld.Player)
                throw new InvalidOperationException(T("Summoning unavailable.", "Призыв недоступен."));
            await EditWorld(new AdminRequest
            {
                action = "summon", count = amount,
                row = new AdminPlacement { ty = entry.Type, kind = entry.Kind, group = entry.Group }
            });
            return T("Summoned — ", "Призвано — ") + entry.Name + $" × {amount}";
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
            var less = Find<Button>("less");
            var more = Find<Button>("more");
            var give = Find<Button>("grant");
            int type = -1;
            AdminPage page = AdminPage.Items;
            object selected = null;
            search.textEdition.placeholder = T("Name or ID", "Название или ID");
            empty.text = T("No results", "Ничего не найдено");
            Find<Label>("amount-label").text = T("Quantity", "Количество");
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
                    AdminPage.Npcs => T("SUMMON", "ПРИЗВАТЬ"),
                    AdminPage.Nanos => T("GIVE NANO", "ВЫДАТЬ НАНО"),
                    _ => T("GIVE ITEM", "ВЫДАТЬ СЕБЕ")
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
                    string role = npc.Kind != 0 ? npc.Role : npc.Hostile ? T("Monster", "Моб") : string.IsNullOrEmpty(npc.Role) ? "NPC" : npc.Role;
                    return $"{role}    #{npc.Type}";
                }
                var item = (GameplayItemPresentation)entry;
                string level = item.RequiredLevel > 0 ? T("  ·  Lv. ", "  ·  Ур. ") + item.RequiredLevel : "";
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
                    0 => "NPC", 1 => T("Monsters", "Мобы"), 2 => T("Eggs", "Яйца"),
                    3 => T("Mob groups", "Группы мобов"), _ => T("All", "Все")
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
                    ? npc.Kind == 1 ? npc.Role : T($"Level {npc.Level}    HP {npc.MaxHp}", $"Уровень {npc.Level}    ОЗ {npc.MaxHp}")
                    : ((GameplayItemPresentation)entry).Description;
                description.scrollOffset = Vector2.zero;
                amount.SetValueWithoutNotify("1");
                quantity.EnableInClassList("ff-admin-hidden", Limit() <= 1);
                Validate();
            }

            int Count() => int.TryParse(amount.value, out var value) ? value : 0;

            void Step(int delta)
            {
                if (selected == null) return;
                amount.value = Mathf.Clamp(Count() + delta, 1, Limit()).ToString();
            }

            bool Validate()
            {
                if (selected == null) return false;
                int count = Count();
                string error = selected is AdminNpcEntry
                    ? count is >= 1 and <= 100 ? null : T("Enter a quantity from 1 to 100.", "Укажите количество от 1 до 100.")
                    : AdminGrantError((GameplayItemPresentation)selected, count);
                give.SetEnabled(error == null);
                less.SetEnabled(count > 1);
                more.SetEnabled(count < Limit());
                string message = page switch
                {
                    AdminPage.Npcs => T("Temporary NPCs appear at your position. Step away to see them.",
                        "Временные NPC появятся на вашем месте. Отойдите на пару шагов, чтобы их увидеть."),
                    AdminPage.Nanos => T("Choose a Nano to add to your collection.", "Выберите Нано для своей коллекции."),
                    _ => T("The item goes into the first free inventory slot.", "Предмет попадёт в первую свободную ячейку инвентаря.")
                };
                status(error ?? message, error != null);
                return error == null;
            }
        }

        void BindAdminSwitches(VisualElement root)
        {
            FFView.RequireClass<Label>(root, "ff-admin-coordinates").text = T("COORDINATES", "КООРДИНАТЫ");
            FFView.RequireClass<Label>(root, "ff-admin-debug").text = T("DIAGNOSTICS", "ДИАГНОСТИКА");
            Bind("npc", T("NPCs", "NPC"));
            Bind("mob", T("Monsters", "Мобы"));
            Bind("self", T("My character", "Мой персонаж"));
            Bind("pc", T("Other players", "Другие игроки"));
            Bind("nano", T("My Nano", "Мой Нано"));
            Bind("target", T("Target", "Цель"));
            Bind("shiny", T("Collectibles", "Собираемые объекты"));
            Bind("transport", T("Transport", "Транспорт"));
            Bind("camera", T("Camera", "Камера"));
            Bind("viewid", T("Entity IDs", "ID сущностей"), () => showDebugIds);
            Bind("viewcol", T("Colliders", "Коллайдеры"), () => showCollider);
            Bind("viewnetinfo", T("Network", "Сеть"), () => showTraffic);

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
                    button.text = caption + "   " + (active ? T("ON", "ВКЛ") : T("OFF", "ВЫКЛ"));
                }
            }
        }
    }
}
