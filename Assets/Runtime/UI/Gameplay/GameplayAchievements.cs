using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        [Serializable, JsonObject(ItemRequired = Required.Always)]
        sealed class Achievement
        {
            public string key, title, description;
            public bool secret, defeat;
            public int icon, npc, comparison, value;
        }

        [Serializable]
        sealed class AchievementRequest : AdminRequest
        {
            public Achievement achievement;
        }

        [Serializable]
        sealed class AchievementState
        {
            public Achievement achievement = null;
            public int count = 0;
            public bool unlocked = false, notify = false;
        }

        readonly Dictionary<string, AchievementState> achievements = new();
        readonly Queue<Achievement> unlocks = new();
        event Action AchievementsChanged;
        float achievementTime;
        VisualElement achievementToast;
        Label achievementHeading, achievementName;
        Image achievementIcon;

        void ReceiveAchievement(byte[] payload)
        {
            var state = JsonUtility.FromJson<AchievementState>(Encoding.UTF8.GetString(payload));
            var item = state?.achievement;
            if (item == null || !Guid.TryParseExact(item.key, "N", out _) || state.count < 0 ||
                item.value <= 0 || item.comparison is < -1 or > 1 || string.IsNullOrWhiteSpace(item.title))
                throw new ProtocolException("Invalid achievement update.");
            if (state.notify && state.unlocked && (!achievements.TryGetValue(item.key, out var previous) || !previous.unlocked))
                unlocks.Enqueue(item);
            achievements[item.key] = state;
            AchievementsChanged?.Invoke();
        }

        void TickAchievements(float delta)
        {
            if (achievementTime <= 0 && unlocks.Count == 0) return;
            if (Windows.IsOpen || nanoComSlide?.Visible == true || OverlayBlocksInput || interactionSuspended ||
                hideHud || !session.Snapshot.IsActive)
            {
                minimap.View.RemoveFromClassList("ff-achievement-visible");
                return;
            }

            if (achievementTime <= 0)
            {
                var item = unlocks.Dequeue();
                if (achievementToast == null)
                {
                    achievementToast = FFView.RequireClass<VisualElement>(minimap.View, "ff-achievement-toast");
                    achievementHeading = FFView.RequireClass<Label>(achievementToast, "ff-achievement-unlocked");
                    achievementName = FFView.RequireClass<Label>(achievementToast, "ff-achievement-name");
                    achievementIcon = FFView.RequireClass<Image>(achievementToast, "ff-achievement-icon");
                    FFWidgets.AutoFit(achievementName);
                }
                achievementHeading.text = T("ui.achievement.unlocked");
                achievementName.text = item.title;
                SetAchievementIcon(achievementIcon, item.icon);
                achievementTime = 4;
                playSound?.Invoke("wineffect");
            }
            achievementTime -= delta;
            minimap.View.EnableInClassList("ff-achievement-visible", achievementTime > 0);
            achievementToast.style.opacity = Mathf.Clamp01(achievementTime * 2);
        }

        void SetAchievementIcon(Image image, int id)
        {
            var item = id == 0 ? null : GameplayUiCatalog.Load().Item(19, id, language);
            var icon = item == null ? null : AdminCatalogIcon(item);
            image.image = icon;
            image.EnableInClassList("ff-achievement-has-icon", icon);
        }

        Action BindAchievementList(VisualElement panel, bool admin, Action<Achievement> reset = null)
        {
            var template = GuideTemplate(panel, "ff-achievement-template");
            var list = FFView.RequireClass<ListView>(panel, "ff-achievement-list");
            var empty = FFView.RequireClass<Label>(panel, "ff-achievement-empty");
            empty.text = T("ui.achievement.empty");
            var rows = new List<AchievementState>();
            list.makeItem = () =>
            {
                var element = template.Instantiate();
                var button = FFView.RequireClass<Button>(element, "ff-achievement-reset");
                if (admin)
                {
                    button.text = T("ui.achievement.reset");
                    button.clicked += () => reset((Achievement)button.userData);
                }
                else button.RemoveFromHierarchy();
                return element;
            };
            list.bindItem = (element, i) =>
            {
                var state = rows[i];
                var item = state.achievement;
                Label Field(string role) => FFView.RequireClass<Label>(element, "ff-achievement-" + role);
                SetAchievementIcon(FFView.RequireClass<Image>(element, "ff-achievement-icon"), item.icon);
                Field("name").text = item.title;
                var copy = Field("description");
                copy.text = copy.tooltip = item.description;
                var npc = WorldNpcCatalog.Load().Find(item.npc);
                string target = GameplayWorldAnnotations.NpcName(item.npc, language, npc);
                string action = T(item.defeat ? "ui.achievement.defeat" : "ui.achievement.talk");
                string comparison = item.comparison == 0 ? "=" : item.comparison < 0 ? "<" : ">";
                Field("rule").text = $"{action} · {target}  {comparison} {item.value}";
                Field("progress").text = (item.secret ? T("ui.achievement.secret") + "\n" : "") +
                    (state.unlocked ? T("ui.achievement.earned") : $"{state.count} / {(item.comparison < 0 ? 1 : item.value + item.comparison)}");
                element.EnableInClassList("ff-achievement-earned", state.unlocked);
                if (admin)
                {
                    var button = FFView.RequireClass<Button>(element, "ff-achievement-reset");
                    button.userData = item;
                    button.SetEnabled(state.unlocked);
                }
            };
            list.itemsSource = rows;
            panel.RegisterCallback<AttachToPanelEvent>(_ => AchievementsChanged += Refresh);
            panel.RegisterCallback<DetachFromPanelEvent>(_ => AchievementsChanged -= Refresh);
            return Refresh;

            void Refresh()
            {
                rows.Clear();
                rows.AddRange(achievements.Values.Where(entry => admin || !entry.achievement.secret || entry.unlocked)
                    .OrderBy(entry => entry.achievement.title, StringComparer.CurrentCultureIgnoreCase));
                empty.EnableInClassList("ff-achievement-populated", rows.Count > 0);
                list.RefreshItems();
            }
        }

        Action BindAdminAchievements(VisualElement panel, Func<Func<Task<string>>, Task> execute, Action<string, bool> status)
        {
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(panel, "ff-achievement-" + role);
            string Text(string key) => T("ui.achievement." + key);
            var table = Find<VisualElement>("table");
            var editor = Find<VisualElement>("editor");
            var refresh = BindAchievementList(table, true, item => _ = execute(async () =>
            {
                await EditWorld(new AchievementRequest { action = "resetAchievement", achievement = item });
                return Text("reset_done");
            }));
            var add = Find<Button>("add");
            var save = Find<Button>("save");
            var cancel = Find<Button>("cancel");
            var export = Find<Button>("export");
            var import = Find<Button>("import");
            add.text = save.text = Text("add");
            cancel.text = T("ui.prompt.cancel");
            string file = Path.Combine(AdminOutputDirectory, "Achievements.txt");
            import.tooltip = export.tooltip = file;
            export.text = T("ui.motion.export");
            import.text = T("ui.motion.import");
            export.clicked += () =>
            {
                if (!AdminAvailable || chatPending) return;
                try
                {
                    File.WriteAllText(file, JsonConvert.SerializeObject(achievements.Values.Select(row => row.achievement),
                        Formatting.Indented));
                    status(Text("exported") + file, false);
                }
                catch (Exception) { status(T("ui.transfer.error") + " " + file, true); }
            };
            import.clicked += () => _ = execute(async () =>
            {
                Achievement[] items;
                try
                {
                    if (new FileInfo(file).Length > 4 * 1024 * 1024) throw new InvalidDataException();
                    items = JsonConvert.DeserializeObject<Achievement[]>(File.ReadAllText(file));
                    var keys = new HashSet<string>();
                    if (items == null || items.Any(item => !Valid(item) || !keys.Add(item.key)))
                        throw new InvalidDataException();
                }
                catch (Exception) { throw new InvalidDataException(T("ui.transfer.error") + " " + file); }

                foreach (var item in items)
                {
                    if (disposed || Windows.Current != GameplayWindow.Admin || panel.panel == null) return "";
                    await Create(item);
                }
                return Text("imported") + items.Length;
            });
            var title = Find<TextField>("title");
            var description = Find<TextField>("copy");
            var secret = Find<DropdownField>("secrecy");
            var icon = Find<DropdownField>("icon-choice");
            var preview = Find<Image>("icon");
            var condition = Find<DropdownField>("event");
            var npc = Find<DropdownField>("npc");
            var compare = Find<DropdownField>("compare");
            var value = Find<DropdownField>("value");
            foreach (string role in new[] { "title", "copy", "secrecy", "event", "npc", "compare", "value" })
                Find<Label>(role + "-caption").text = Text(role);
            Find<Label>("conditions").text = Text("conditions");
            secret.choices = new() { Text("known"), Text("secret") };
            condition.choices = new() { Text("talk"), Text("defeat") };
            compare.choices = new() { Text("less"), Text("equal"), Text("greater") };
            value.choices = Enumerable.Range(1, 100).Concat(new[] { 150, 200, 250, 500, 1000, 2500, 5000, 9999 })
                .Select(number => number.ToString()).ToList();
            List<AdminNpcEntry> targets = null;
            List<GameplayItemPresentation> icons = null;
            condition.RegisterValueChangedCallback(_ => Targets());
            icon.RegisterValueChangedCallback(_ => SetAchievementIcon(preview, IconId()));
            add.clicked += () =>
            {
                icons ??= AdminCatalog(true, "");
                icon.choices = new[] { Text("no_icon") }.Concat(icons.Select(entry => $"#{entry.ItemId}  {entry.Name}")).ToList();
                icon.index = secret.index = condition.index = value.index = 0;
                compare.index = 1;
                title.value = description.value = "";
                SetAchievementIcon(preview, 0);
                Targets();
                ShowEditor(true);
                title.Focus();
                status(Text("hint"), false);
            };
            cancel.clicked += CloseEditor;
            panel.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                if (closeAdminPopup == CloseEditor) closeAdminPopup = null;
            });
            save.clicked += () =>
            {
                if (npc.index < 0 || npc.index >= targets.Count) return;
                var item = new Achievement
                {
                    key = Guid.NewGuid().ToString("N"), title = title.value.Trim(), description = description.value.Trim(),
                    icon = IconId(), secret = secret.index == 1, npc = targets[npc.index].Type, defeat = condition.index == 1,
                    comparison = compare.index - 1, value = int.Parse(value.value)
                };
                if (!Valid(item)) { status(Text("invalid"), true); return; }
                _ = execute(async () =>
                {
                    await Create(item);
                    if (!disposed && panel.panel != null) ShowEditor(false);
                    return Text("created");
                });
            };
            return () =>
            {
                ShowEditor(false);
                refresh();
                status(Text("hint"), false);
            };

            bool Valid(Achievement item)
            {
                if (item == null || !Guid.TryParseExact(item.key, "N", out _) || string.IsNullOrWhiteSpace(item.title) ||
                    item.title.Length > 64 || item.title.Any(char.IsControl) || item.description == null ||
                    item.description.Length > 256 || item.description.Contains('\0') || item.value is < 1 or > 9999 ||
                    item.comparison is < -1 or > 1 || item.comparison < 0 && item.value == 1 ||
                    item.icon != 0 && GameplayUiCatalog.Load().Item(19, item.icon, language) == null) return false;
                var target = WorldNpcCatalog.Load().Find(item.npc);
                return target != null && target.Team == (item.defeat ? 2 : 1) &&
                    (!achievements.TryGetValue(item.key, out var existing) ||
                     JsonUtility.ToJson(existing.achievement) == JsonUtility.ToJson(item));
            }
            Task Create(Achievement item) => EditWorld(new AchievementRequest { action = "achievement", achievement = item });
            int IconId() => icon.index <= 0 ? 0 : icons[icon.index - 1].ItemId;
            void Targets()
            {
                targets = AdminNpcCatalog("", condition.index == 1 ? 1 : 0)
                    .Where(entry => entry.Kind == 0 && entry.Definition.Team == (condition.index == 1 ? 2 : 1)).ToList();
                npc.choices = targets.Select(entry => $"#{entry.Type}  {entry.Name}").ToList();
                npc.index = 0;
            }
            void CloseEditor()
            {
                if (chatPending) return;
                ShowEditor(false);
                add.Focus();
                status(Text("hint"), false);
            }
            void ShowEditor(bool visible)
            {
                editor.EnableInClassList("ff-admin-hidden", !visible);
                table.EnableInClassList("ff-admin-hidden", visible);
                if (visible) closeAdminPopup = CloseEditor;
                else if (closeAdminPopup == CloseEditor) closeAdminPopup = null;
            }
        }
    }
}
