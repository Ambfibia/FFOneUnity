using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    internal sealed class MediaPicker
    {
        static readonly (string Key, string Caption)[] Cues =
        {
            (NpcMediaBinding.Portrait, "Портрет"), ("Greeting", "Приветствие"),
            ("QGreeting", "Приветствие с заданием"), ("Farewell", "Прощание"),
            ("GoodLuck", "Начало задания"), ("Laugh", "Смех при выдаче задания"),
            ("NiceJob", "Завершение задания"), ("CommOut", "Вызов по NanoCom"),
            ("ClickMove", "Отправление"), ("ClickWarp", "Телепортация"),
            ("ClickStart", "Старт гонки"), ("RaceFinished", "Финиш гонки")
        };

        readonly VisualElement view;
        readonly JObject table, npc;
        readonly JArray strings, icons;
        readonly Action changed;
        readonly Button portrait, bank;
        readonly Image image;
        readonly Label hint, message;
        readonly DropdownField cueChoice;
        readonly List<Action<string>> refreshSlots = new();
        int Id => (int)npc["m_iNpcNumber"];
        bool audio;
        string Cue => audio ? Cues[cueChoice.index + 1].Key : NpcMediaBinding.Portrait;

        internal static VisualElement Create(JObject npcTable, JObject npc, Action changed) =>
            new MediaPicker(npcTable, npc, changed).view;

        MediaPicker(JObject table, JObject npc, Action changed)
        {
            this.table = table;
            this.npc = npc;
            this.changed = changed;
            strings = (JArray)table["m_pNpcStringData"];
            icons = (JArray)table["m_pNpcIconData"];
            view = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/MediaPicker.uxml").CloneTree();
            portrait = view.Q<Button>(className: "media-portrait");
            bank = view.Q<Button>(className: "media-voice");
            image = view.Q<Image>(className: "media-icon");
            hint = view.Q<Label>(className: "media-hint");
            message = view.Q<Label>(className: "media-message");
            cueChoice = view.Q<DropdownField>();
            cueChoice.choices = Cues.Skip(1).Select(c => c.Caption).ToList();
            cueChoice.index = 0;
            cueChoice.RegisterValueChangedCallback(_ => Refresh());
            var pictureTab = view.Q<Button>(className: "media-picture-tab");
            var audioTab = view.Q<Button>(className: "media-audio-tab");
            pictureTab.clicked += () => SelectTab(false);
            audioTab.clicked += () => SelectTab(true);
            void SelectTab(bool voice)
            {
                if (audio == voice) return;
                audio = voice;
                pictureTab.EnableInClassList("ff-admin-current", !audio);
                audioTab.EnableInClassList("ff-admin-current", audio);
                portrait.EnableInClassList("ff-admin-hidden", audio);
                image.EnableInClassList("ff-admin-hidden", audio);
                bank.EnableInClassList("ff-admin-hidden", !audio);
                cueChoice.EnableInClassList("ff-admin-hidden", !audio);
                Refresh();
            }
            portrait.clicked += () => AuthoringWindow.Pick(portrait, PortraitOptions(), id => Choose("m_iIcon1", id));
            bank.clicked += () => AuthoringWindow.Pick(bank, VoiceOptions(), id => Choose("m_iComment", id));
            BindSlot("en");
            BindSlot("ru");
            RefreshBank();
            Refresh();
        }

        void Choose(string key, int index)
        {
            if ((int)npc[key] == index) return;
            npc[key] = index;
            changed();
            RefreshBank();
        }

        string IconAddress(int index)
        {
            if (index <= 0 || index >= icons.Count) return null;
            return GameplayUiCatalog.IconAddress((int)icons[index]["m_iIconType"], (int)icons[index]["m_iIconNumber"]);
        }

        IEnumerable<KeyValuePair<int, string>> PortraitOptions()
        {
            yield return new(0, "Без портрета");
            var names = new Dictionary<int, string>();
            foreach (var actor in table["m_pNpcData"])
            {
                int name = (int)actor["m_iNpcName"];
                if (name > 0 && name < strings.Count) names.TryAdd((int)actor["m_iIcon1"], (string)strings[name]["m_strName"]);
            }
            for (int i = 1; i < icons.Count; ++i)
            {
                names.TryGetValue(i, out var name);
                if (IconAddress(i) is string address) yield return new(i, name + "   " + System.IO.Path.GetFileName(address));
            }
        }

        string Voice(int row) => row > 0 && row < strings.Count ? ((string)strings[row]["m_strComment2"])?.Trim() : null;

        IEnumerable<KeyValuePair<int, string>> VoiceOptions()
        {
            yield return new(0, "По умолчанию");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < strings.Count; ++i)
            {
                string owner = Voice(i);
                if (!string.IsNullOrEmpty(owner) && seen.Add(owner))
                    yield return new(i, owner + "   ·   " + strings[i]["m_strName"]);
            }
        }

        void RefreshBank()
        {
            int icon = (int)npc["m_iIcon1"], comment = (int)npc["m_iComment"];
            string key = IconAddress(icon);
            image.image = MediaAssets.Resolve(key, typeof(Texture2D)) as Texture2D;
            image.tooltip = key ?? "";
            portrait.text = icon == 0 ? "Выбрать стандартный портрет…" : $"Портрет {icon}   ·   {System.IO.Path.GetFileName(key)}";
            string owner = Voice(comment);
            if (string.IsNullOrEmpty(owner)) owner = Voice((int)npc["m_iNpcName"]);
            bank.text = "Голос   " + (string.IsNullOrEmpty(owner) ? "по умолчанию" : owner);
        }

        void Refresh(string language = null)
        {
            hint.text = audio ? "Перетащите аудиоклип из Project на строку языка."
                : "Перетащите изображение из Project на строку языка.";
            message.AddToClassList("ff-admin-hidden");
            if (audio)
            {
                var choices = Cues.Skip(1).Select(c =>
                {
                    var row = Find(table, Id, c.Key);
                    if (row == null) return c.Caption;
                    string locales = row["en"] == null ? "RU" : row["ru"] == null ? "EN" : "EN / RU";
                    return c.Caption + "   ·   " + locales;
                }).ToList();
                if (!choices.SequenceEqual(cueChoice.choices))
                {
                    int selected = Mathf.Max(0, cueChoice.index);
                    cueChoice.choices = choices;
                    cueChoice.SetValueWithoutNotify(choices[selected]);
                }
            }
            foreach (var refresh in refreshSlots) refresh(language);
        }

        void Message(string text, bool error = false)
        {
            message.text = text;
            message.EnableInClassList("error", error);
            message.RemoveFromClassList("ff-admin-hidden");
        }

        void BindSlot(string language)
        {
            var slot = view.Q(className: "media-" + language).Q(className: "media-slot");
            slot.Q<Label>(className: "media-language").text = language.ToUpperInvariant();
            var field = slot.Q<ObjectField>();
            var preview = slot.Q<Image>(className: "media-preview");
            var assign = slot.Q<Button>(className: "media-assign");
            var cancel = slot.Q<Button>(className: "media-cancel");
            var import = slot.Q<Button>(className: "media-import");
            var reset = slot.Q<Button>(className: "media-reset");
            Object current = null;
            string key = null;
            field.RegisterValueChangedCallback(evt =>
            {
                // Clearing a candidate cancels selection. Only «Снять» edits the binding.
                if (!evt.newValue) field.SetValueWithoutNotify(current);
                Preview(field.value);
            });
            slot.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                bool valid = DropCandidate(DragAndDrop.objectReferences, field.objectType);
                slot.EnableInClassList("media-drop", valid);
                DragAndDrop.visualMode = valid ? DragAndDropVisualMode.Link : DragAndDropVisualMode.Rejected;
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);
            slot.RegisterCallback<DragLeaveEvent>(_ => slot.RemoveFromClassList("media-drop"));
            slot.RegisterCallback<DragExitedEvent>(_ => slot.RemoveFromClassList("media-drop"));
            slot.RegisterCallback<DragPerformEvent>(evt =>
            {
                slot.RemoveFromClassList("media-drop");
                evt.StopPropagation();
                var candidate = DropCandidate(DragAndDrop.objectReferences, field.objectType);
                if (!candidate) return;
                DragAndDrop.AcceptDrag();
                field.value = candidate;
            }, TrickleDown.TrickleDown);
            assign.clicked += () => Apply(() => field.value);
            cancel.clicked += () => field.value = current;
            import.clicked += () => Apply(() => MediaAssets.Import(Id, language, Cue == NpcMediaBinding.Portrait));
            reset.clicked += () => Set(null);
            refreshSlots.Add(changedLanguage =>
            {
                // Assigning EN must not discard a staged RU selection, or vice versa.
                if (changedLanguage != null && changedLanguage != language) return;
                field.objectType = Cue == NpcMediaBinding.Portrait ? typeof(Texture2D) : typeof(AudioClip);
                key = (string)Find(table, Id, Cue)?[language];
                current = MediaAssets.Resolve(key, field.objectType);
                field.SetValueWithoutNotify(current);
                Preview(current);
                if (key != null && !current) Message("Не найден ресурс " + key, true);
            });

            void Preview(Object candidate)
            {
                bool pending = candidate && candidate != current;
                slot.EnableInClassList("media-pending", pending);
                assign.EnableInClassList("ff-admin-hidden", !pending);
                cancel.EnableInClassList("ff-admin-hidden", !pending);
                import.EnableInClassList("ff-admin-hidden", pending);
                reset.EnableInClassList("ff-admin-hidden", pending || key == null);
                field.tooltip = pending ? "Нажмите «Назначить», чтобы применить выбор." : key ?? hint.tooltip;
                preview.image = candidate as Texture2D;
                preview.EnableInClassList("media-preview--visible", preview.image != null);
            }

            void Apply(Func<Object> select)
            {
                try
                {
                    if (EditorApplication.isPlayingOrWillChangePlaymode)
                        throw new InvalidOperationException("Перед импортом остановите Play Mode.");
                    var asset = select();
                    if (asset) Set(MediaAssets.Publish(asset, AddressableAssetSettingsDefaultObject.GetSettings(false)));
                }
                catch (Exception ex) { Message(ex.Message, true); }
            }

            void Set(string key)
            {
                Assign(table, Id, Cue, language, key);
                changed();
                Refresh(language);
                Message(language.ToUpperInvariant() + (key == null ? " · Назначение снято." : " · Назначено. Сохраните NPC."));
            }
        }

        internal static Object DropCandidate(Object[] items, Type type) =>
            items is { Length: 1 } && items[0] && type.IsInstanceOfType(items[0]) &&
            AssetDatabase.IsMainAsset(items[0]) ? items[0] : null;

        static JObject Find(JObject table, int id, string cue) =>
            (table[NpcMediaBinding.Table] as JArray)?.OfType<JObject>()
                .FirstOrDefault(row => (int)row["m_iNpcNumber"] == id && (string)row["cue"] == cue);

        internal static void Assign(JObject table, int id, string cue, string language, string address)
        {
            if (id <= 0 || language is not ("en" or "ru") || !Cues.Any(c => c.Key == cue))
                throw new ArgumentException("Неверный ID, язык или вид ресурса NPC.");
            var row = Find(table, id, cue);
            if (address == null)
            {
                if (row == null) return;
                row.Remove(language);
                if (row["en"] == null && row["ru"] == null) row.Remove();
                if (!table[NpcMediaBinding.Table].HasValues) table.Remove(NpcMediaBinding.Table);
                return;
            }
            if (row == null)
            {
                table[NpcMediaBinding.Table] ??= new JArray();
                row = new JObject { ["m_iNpcNumber"] = id, ["cue"] = cue };
                ((JArray)table[NpcMediaBinding.Table]).Add(row);
            }
            row[language] = address;
        }
    }
}
