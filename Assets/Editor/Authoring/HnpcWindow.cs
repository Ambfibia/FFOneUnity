using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed class HnpcWindow : AuthoringWindow
    {
        static readonly Dictionary<string, string> Slots = new()
        {
            ["face"] = "Лицо", ["hair"] = "Волосы", ["shirt"] = "Верх", ["pants"] = "Низ", ["shoes"] = "Обувь",
            ["hat"] = "Шапка", ["glasses"] = "Очки", ["back"] = "Спина", ["rightWeapon"] = "Оружие"
        };
        JArray appearances;
        ILookup<int, JToken> users;
        JArray names;
        JObject palette;
        HnpcWardrobe wardrobe;
        VisualTreeAsset layout, slotTemplate, swatch, listTemplate;
        bool showEquipment;
        readonly Dictionary<(string gender, string kind), JToken[]> specialParts = new();
        readonly Dictionary<(string gender, string kind), List<KeyValuePair<int, string>>> optionsBySlot = new();
        readonly Dictionary<string, string> queries = new();

        [MenuItem("FFOne/HNPC", false, 3)]
        static void Open() => OpenEditor<HnpcWindow>("Облики HNPC");

        internal static void OpenAppearance(int index)
        {
            var window = OpenEditor<HnpcWindow>("Облики HNPC");
            window.rootVisualElement.schedule.Execute(() =>
            {
                var target = window.appearances?.FirstOrDefault(a => Index(a) == index);
                if (target != null) window.RefreshRows(target);
                else window.Status($"В каталоге нет облика {index}.");
            });
        }

        static int Index(JToken item) => (int)item["index"];
        internal static string Describe(JToken item) =>
            $"{((string)item["gender"] == "male" ? "Муж." : "Жен.")} · {item["parts"].Count()} дет.";
        string Name(JToken npc) => (string)names[(int)npc["m_iNpcName"]]["m_strName"];

        protected override void LoadData()
        {
            var table = Store.Xdt("m_pNpcTable")["m_pNpcTable"];
            names = (JArray)table["m_pNpcStringData"];
            users = table["m_pNpcData"].Where(n => (int)n["m_iHNpc"] != 0).ToLookup(n => (int)n["m_iHNpcNum"]);
            appearances = (JArray)Store.Hnpc()["appearances"];
            wardrobe = new HnpcWardrobe();
            layout = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/HnpcWindow.uxml");
            slotTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/HnpcWindowSlot.uxml");
            listTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/HnpcWindowList.uxml");
            swatch = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/UI/Views/CreationSwatch.uxml");
            optionsBySlot.Clear();
            foreach (string gender in new[] { "male", "female" })
                foreach (string kind in Slots.Keys)
                    specialParts[(gender, kind)] = PartsFor(appearances, gender, kind)
                        .Where(part => part["playerItemId"] == null).Select(p => p.DeepClone()).ToArray();
            // A swatch list needs one local document, not a running Addressables session.
            palette = (JObject)AssetDatabase.LoadAssetAtPath<NativeDataDocument>(
                "Assets/Data/Tables/data/hnpc/palette.asset").ToToken();
        }

        protected override IEnumerable<AuthoringRow> Rows() =>
            appearances.Where(a => a["parts"].HasValues).Select(AppearanceRow);

        AuthoringRow AppearanceRow(JToken item)
        {
            int index = Index(item);
            var actors = users[index].Select(Name).Distinct().ToArray();
            string title = string.Join(", ", actors.Take(2));
            if (actors.Length > 2) title += $"  +{actors.Length - 2}";
            return new AuthoringRow($"{index}   {Describe(item)}   {title}", item,
                string.Join(", ", actors) + " " + string.Join(" ", users[index].Select(n => n["m_iNpcNumber"])) +
                " " + string.Join(" ", item["parts"].Select(p => p["trueName"])));
        }

        protected override void BuildToolbar(VisualElement toolbar)
        {
            toolbar.Add(ActionButton("+ Копия облика", () =>
            {
                if (Selected == null) return;
                var copy = Selected.Value.DeepClone();
                copy["index"] = appearances.Max(Index) + 1;
                appearances.Add(copy);
                Changed();
                RefreshRows(copy);
            }));
        }

        protected override void DrawRow(VisualElement body, AuthoringRow row)
        {
            var item = row.Value;
            int id = Index(item);
            var linked = users[id].ToArray();
            if (linked.Length > 1)
                body.Add(new HelpBox($"Этот облик используют {linked.Length} NPC. Для отдельного варианта создайте копию.", HelpBoxMessageType.Warning));
            if (linked.Length > 0)
            {
                var links = Group(body, "Кто использует · " + linked.Length);
                foreach (var npc in linked)
                {
                    int type = (int)npc["m_iNpcNumber"];
                    links.Add(ActionButton($"{type}   {Name(npc)}", () => NpcWindow.OpenNpc(type)));
                }
            }
            NpcPreview.Add(body, () => null, item);
            BuildConstructor(body, item);
        }

        void BuildConstructor(VisualElement body, JToken item)
        {
            var view = layout.CloneTree();
            body.Add(view);
            void Refresh()
            {
                Changed();
                UpdateSelectedRow(AppearanceRow(item));
                view.RemoveFromHierarchy();
                BuildConstructor(body, item);
                NpcPreview.Refresh(body);
            }
            var features = view.Q(className: "hnpc-features");
            var equipment = view.Q(className: "hnpc-equipment");
            var appearanceTab = view.Q<Button>(className: "hnpc-body");
            var outfitTab = view.Q<Button>(className: "hnpc-outfit");
            void Page(bool outfit)
            {
                showEquipment = outfit;
                features.EnableInClassList("hnpc-hidden", outfit);
                equipment.EnableInClassList("hnpc-hidden", !outfit);
                appearanceTab.EnableInClassList("hnpc-active", !outfit);
                outfitTab.EnableInClassList("hnpc-active", outfit);
            }
            appearanceTab.clicked += () => Page(false);
            outfitTab.clicked += () => Page(true);
            Page(showEquipment);

            foreach (string gender in new[] { "male", "female" })
            {
                var button = view.Q<Button>(className: "hnpc-" + gender);
                button.EnableInClassList("creation-gender-selected", (string)item["gender"] == gender);
                button.tooltip = "Для каждого пола сохраняется отдельный комплект деталей.";
                button.clicked += () =>
                {
                    if ((string)item["gender"] == gender) return;
                    wardrobe.SwitchGender(item, gender);
                    Refresh();
                };
            }
            var size = view.Q(className: "hnpc-size");
            Size(size, item, "height", "Рост", new[] { "Очень низкий", "Низкий", "Средний", "Высокий", "Очень высокий" }, Refresh);
            Size(size, item, "shape", "Фигура", new[] { "Крупная", "Средняя", "Стройная" }, Refresh);
            Colors(view, item, "skin", (JArray)palette["skin"], Refresh);
            Colors(view, item, "hair", (JArray)palette["hair"], Refresh);
            Colors(view, item, "eye", wardrobe.EyeColors, Refresh);
            var head = view.Q(className: "hnpc-head");
            var slots = view.Q(className: "hnpc-slots");
            foreach (var (slot, title) in Slots)
                Part(slot is "face" or "hair" ? head : slots, item, slot, title, Refresh, body, view);
        }

        void Size(VisualElement parent, JToken item, string key, string label, string[] captions, Action refresh)
        {
            var options = captions.Select((caption, i) => new KeyValuePair<int, string>(i, caption)).ToList();
            int value = (int)item[key];
            Stepper(parent, label, options, value, captions[value], chosen =>
            {
                item[key] = chosen;
                refresh();
            });
        }

        void Colors(VisualElement view, JToken item, string kind, JArray colors, Action refresh)
        {
            var host = view.Q(className: "hnpc-" + kind);
            bool eyes = kind == "eye";
            bool numbered = eyes && FFOne.Creation.CreationCatalog.UsesEyeVariants(wardrobe.FaceId(item));
            if (numbered) view.Q<Label>(className: "hnpc-eye-caption").text = "Вариант глаз";
            int current = eyes ? HnpcWardrobe.Eye(item) : (int)item[kind + "Color"];
            for (int i = eyes ? 0 : -1; i < colors.Count; i++)
            {
                int index = i;
                var cell = swatch.CloneTree();
                cell.AddToClassList("hnpc-swatch");
                cell.EnableInClassList("creation-swatch-active", current == index);
                var button = cell.Q<Button>();
                button.tooltip = index < 0 ? "Без тонировки" : $"Вариант {index + 1}";
                if (index < 0) button.text = "—";
                else if (numbered)
                {
                    button.AddToClassList("creation-eye-variant");
                    button.text = (index + 1).ToString();
                }
                else button.style.unityBackgroundImageTintColor = NativeAvatarPreview.HnpcColor(colors, index);
                button.clicked += () =>
                {
                    if (eyes)
                        Replace(item, "face", wardrobe.MakePart((string)item["gender"], "face", wardrobe.FaceId(item), index));
                    else item[kind + "Color"] = index;
                    refresh();
                };
                host.Add(cell);
            }
        }

        static void Replace(JToken item, string kind, JToken replacement)
        {
            var parts = (JArray)item["parts"];
            var current = parts.FirstOrDefault(p => (string)p["kind"] == kind);
            if (replacement == null) current?.Remove();
            else if (current == null) parts.Add(replacement);
            else current.Replace(replacement);
        }

        List<KeyValuePair<int, string>> Options(string gender, string kind)
        {
            if (optionsBySlot.TryGetValue((gender, kind), out var cached)) return cached;
            var choices = wardrobe.Choices(gender, kind);
            var special = specialParts[(gender, kind)];
            var options = new List<KeyValuePair<int, string>>(choices.Count + special.Length + 1);
            if (kind is "glasses" or "hat" or "back" or "rightWeapon" or "hair")
                options.Add(new KeyValuePair<int, string>(0, "Снять"));
            foreach (var (id, part) in choices)
                options.Add(new KeyValuePair<int, string>(id, HnpcWardrobe.Caption(part)));
            // Negative picker keys distinguish the original NPC-only bindings from player IDs.
            for (int i = 0; i < special.Length; i++)
                options.Add(new KeyValuePair<int, string>(-1 - i, "HNPC · " + PartName(special[i])));
            return optionsBySlot[(gender, kind)] = options;
        }

        void Part(VisualElement parent, JToken item, string kind, string label, Action refresh, VisualElement body, VisualElement view)
        {
            string gender = (string)item["gender"];
            var current = item["parts"].FirstOrDefault(p => (string)p["kind"] == kind);
            var choices = wardrobe.Choices(gender, kind);
            var special = specialParts[(gender, kind)];
            var options = Options(gender, kind);
            int selected = (int?)current?["playerItemId"] ?? 0;
            if (selected == 0 && current != null) selected = -1 - Array.FindIndex(special, v => PartName(v) == PartName(current));
            string caption = current == null ? "—" : selected > 0 && choices.TryGetValue(selected, out var linked)
                ? $"{selected} · {linked["name"]}" : PartName(current);
            void Apply(int chosen)
            {
                var replacement = chosen == 0 ? null : chosen < 0 ? special[-chosen - 1].DeepClone() :
                    wardrobe.MakePart(gender, kind, chosen, HnpcWardrobe.Eye(item));
                Replace(item, kind, replacement);
            }
            Stepper(parent, label, options, selected, caption, chosen => { Apply(chosen); refresh(); },
                () => Browse(body, view, kind, selected, Apply));
        }

        // Keep the list and the preview camera alive while trying on several
        // matches. Only the equipment panel needs rebuilding when leaving it.
        void Browse(VisualElement body, VisualElement view, string kind, int current, Action<int> apply)
        {
            var item = Selected.Value;
            var options = Options((string)item["gender"], kind);
            view.RemoveFromHierarchy();
            var picker = listTemplate.CloneTree();
            body.Add(picker);
            var input = picker.Q<TextField>();
            var list = picker.Q<ListView>();
            var heading = picker.Q<Label>(className: "hnpc-heading");
            var caption = picker.Q<Label>(className: "hnpc-selected");
            var found = new List<KeyValuePair<int, string>>();
            list.makeItem = () =>
            {
                var row = new Label { enableRichText = false };
                row.AddToClassList("ff-admin-map-place");
                row.AddToClassList("author-item");
                return row;
            };
            static string Title(KeyValuePair<int, string> part) => part.Key > 0 ? $"{part.Key}   {part.Value}" : part.Value;
            list.bindItem = (row, index) => ((Label)row).text = row.tooltip = Title(found[index]);
            list.itemsSource = found;
            void Filter(string text)
            {
                queries[kind] = text;
                string query = text.Trim();
                found.Clear();
                found.AddRange(options.Where(p => Title(p).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderByDescending(p => p.Key > 0 && p.Key.ToString() == query));
                heading.text = $"{Slots[kind]}   {found.Count} / {options.Count}";
                int selected = found.FindIndex(p => p.Key == current);
                list.SetSelectionWithoutNotify(Array.Empty<int>());
                list.RefreshItems();
                if (selected >= 0) list.SetSelectionWithoutNotify(new[] { selected });
                if (found.Count > 0) list.ScrollToItem(query.Length == 0 && selected >= 0 ? selected : 0);
            }
            void Choose(int index)
            {
                if (index < 0 || index >= found.Count || found[index].Key == current) return;
                current = found[index].Key;
                apply(current);
                caption.text = Title(found[index]);
                Changed();
                UpdateSelectedRow(AppearanceRow(item));
                NpcPreview.Refresh(body);
            }
            void CloseList()
            {
                picker.RemoveFromHierarchy();
                BuildConstructor(body, item);
            }
            caption.text = Title(options.FirstOrDefault(p => p.Key == current));
            input.SetValueWithoutNotify(queries.TryGetValue(kind, out string query) ? query : "");
            Filter(input.value);
            input.RegisterValueChangedCallback(evt => Filter(evt.newValue));
            input.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Return && found.Count > 0) list.selectedIndex = 0;
            });
            picker.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape) { evt.StopPropagation(); CloseList(); }
            });
            list.selectionChanged += _ => Choose(list.selectedIndex);
            picker.Q<Button>(className: "hnpc-close").clicked += CloseList;
            input.schedule.Execute(input.Focus);
        }

        void Stepper(VisualElement parent, string label, List<KeyValuePair<int, string>> options,
            int selected, string caption, Action<int> select, Action browse = null)
        {
            var line = slotTemplate.CloneTree();
            line.Q<Label>().text = label;
            var button = line.Q<Button>(className: "hnpc-choice");
            button.text = caption;
            button.tooltip = $"{caption} · вариантов {options.Count}";
            button.clicked += browse ?? (() => Pick(button, options, select));
            int index = options.FindIndex(p => p.Key == selected);
            void Step(int delta) => select(options[(index + delta + options.Count) % options.Count].Key);
            line.Q<Button>(className: "creation-body-previous").clicked += () => Step(-1);
            line.Q<Button>(className: "creation-body-next").clicked += () => Step(1);
            parent.Add(line);
        }

        static string PartName(JToken part) => (string)part["trueName"] + "  ·  " + string.Join(", ", part["textures"].Values<string>());

        // The entire binding belongs to the slot, including bone and secondary texture data.
        internal static IEnumerable<JToken> PartsFor(JArray source, string gender, string kind) =>
            source.Where(a => (string)a["gender"] == gender).SelectMany(a => a["parts"])
                .Where(p => (string)p["kind"] == kind).GroupBy(PartName).OrderBy(g => g.Key).Select(g => g.First());
    }
}
