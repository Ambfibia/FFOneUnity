using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class LocalizationDialog
    {
        readonly VisualElement view, edit, history, actions, confirmation;
        readonly Label title, keyLabel, tokens, status, empty;
        readonly TextField english, russian, search;
        readonly ListView records;
        readonly Button original, list, save, reset, undo, keep;
        readonly string language;
        readonly LocalizationPatch patch;
        readonly Action<string> changed;
        readonly Action close;
        readonly IVisualElementScheduledItem filter;
        string key, initialEn, initialRu;
        bool returnToList, confirming;

        internal LocalizationDialog(VisualElement view, string language, LocalizationPatch patch, string path,
            Action<string> changed, Action close)
        {
            this.view = view;
            this.language = language;
            this.patch = patch;
            this.changed = changed;
            this.close = close;

            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(view, "ff-l10n-" + role);
            Button Bind(string role, string caption, Action clicked)
            {
                var button = Find<Button>(role);
                button.text = caption;
                button.clicked += clicked;
                FFWidgets.AutoFit(button);
                return button;
            }

            title = Find<Label>("title");
            status = Find<Label>("status");
            var window = Find<VisualElement>("window");
            view.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                var size = evt.newRect.size;
                if (size.x <= 0 || size.y <= 0 || window.layout.width <= 0 || window.layout.height <= 0) return;
                float scale = Mathf.Min(RetrobutionLayout.Scale(size.y),
                    Mathf.Min(size.x / window.layout.width, size.y / window.layout.height));
                window.style.scale = new Scale(new Vector3(scale, scale, 1));
            });
            edit = Find<VisualElement>("edit");
            history = Find<VisualElement>("history");
            actions = Find<VisualElement>("actions");
            confirmation = Find<VisualElement>("confirm");
            keyLabel = Find<Label>("key");
            tokens = Find<Label>("tokens");
            english = Find<TextField>("en");
            russian = Find<TextField>("ru");
            search = Find<TextField>("search");
            records = Find<ListView>("records");
            empty = Find<Label>("empty");
            var file = Find<Label>("path");
            file.text = Path.Combine(Path.GetFileName(Path.GetDirectoryName(path)), Path.GetFileName(path));
            file.tooltip = path;
            Find<Button>("close").clicked += close;
            original = Bind("original", T("ui.localization_dialog.restore_original"), () =>
                Apply(() => patch.Reset(key), key));
            list = Bind("list", T("ui.localization_dialog.changes"), ShowChanges);
            Bind("cancel", T("ui.localization_dialog.cancel"), Cancel);
            save = Bind("save", T("ui.localization_dialog.save"), Save);
            Bind("folder", T("ui.localization_dialog.open_folder"), () =>
            {
                try
                {
                    var folder = Directory.CreateDirectory(Path.GetDirectoryName(path));
                    Application.OpenURL(new Uri(folder.FullName).AbsoluteUri);
                }
                catch (Exception error) { Status(error.Message, true); }
            });
            undo = Bind("undo", T("ui.localization_dialog.undo_last"), () => Apply(patch.Undo, null));
            reset = Bind("reset", T("ui.localization_dialog.reset_all"), () => ConfirmReset(true));
            Bind("done", T("ui.localization_dialog.close"), close);
            Bind("confirm-reset", T("ui.localization_dialog.delete_all_changes"), () => Apply(patch.ResetAll, null));
            keep = Bind("keep", T("ui.localization_dialog.keep_changes"), () => ConfirmReset(false));

            english.RegisterValueChangedCallback(_ => CheckDraft());
            russian.RegisterValueChangedCallback(_ => CheckDraft());
            search.textEdition.placeholder = T("ui.localization_dialog.search_all_keys_english_or_russian_text");
            filter = view.schedule.Execute(Filter);
            filter.Pause();
            search.RegisterValueChangedCallback(_ => filter.ExecuteLater(200));
            view.RegisterCallback<DetachFromPanelEvent>(_ => filter.Pause());
            view.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            records.makeItem = () =>
            {
                var row = new Label { enableRichText = false };
                row.AddToClassList("ff-admin-map-place");
                return row;
            };
            records.bindItem = (row, index) =>
            {
                var id = (string)records.itemsSource[index];
                string text = patch.Lookup(id, language) ?? "";
                ((Label)row).text = id + "   " + text.Replace('\r', ' ').Replace('\n', ' ');
            };
            records.selectionChanged += rows =>
            {
                if (!confirming && key == null && rows.OfType<string>().FirstOrDefault() is string id)
                    OpenEntry(id, true);
            };
        }

        string T(string key) => LocalizationCatalog.Lookup(key, language);

        internal void Edit(string id) => OpenEntry(id, false);

        void OpenEntry(string id, bool fromList)
        {
            filter.Pause();
            key = id;
            confirming = false;
            returnToList = fromList;
            view.RemoveFromClassList("ff-admin-hidden");
            edit.RemoveFromClassList("ff-admin-hidden");
            history.AddToClassList("ff-admin-hidden");
            title.text = T("ui.localization_dialog.text_editor");
            keyLabel.text = key;
            bool modified = patch.Keys.Contains(key);
            original.SetEnabled(modified);
            string en = LocalizationCatalog.Original(key, "en") ?? "";
            string ru = LocalizationCatalog.Original(key, "ru") ?? "";
            english.SetValueWithoutNotify(initialEn = modified ? patch.Lookup(key, "en") : en);
            russian.SetValueWithoutNotify(initialRu = modified ? patch.Lookup(key, "ru") : ru);
            var placeholders = LocalizationPatch.Tokens(en).Union(LocalizationPatch.Tokens(ru)).ToArray();
            tokens.text = placeholders.Length == 0 ? "" : T("ui.localization_dialog.keep_placeholders")
                + string.Join("   ", placeholders);
            tokens.EnableInClassList("ff-admin-hidden", placeholders.Length == 0);
            CheckDraft();
            var field = language == "ru" ? russian : english;
            field.schedule.Execute(() => field.Focus());
        }

        void CheckDraft()
        {
            bool dirty = english.value != initialEn || russian.value != initialRu;
            save.SetEnabled(dirty);
            list.SetEnabled(!dirty);
            Status(T("ui.localization_dialog.ctrl_s_saves_both_translations_to_the"));
        }

        internal void ShowChanges()
        {
            search.SetValueWithoutNotify("");
            ShowList();
        }

        void ShowList()
        {
            key = null;
            returnToList = false;
            view.RemoveFromClassList("ff-admin-hidden");
            edit.AddToClassList("ff-admin-hidden");
            history.RemoveFromClassList("ff-admin-hidden");
            int count = patch.Keys.Count();
            title.text = T("ui.localization_dialog.changes_2") + " (" + count + ")";
            reset.SetEnabled(count > 0);
            undo.SetEnabled(patch.CanUndo);
            ConfirmReset(false);
            Filter();
        }

        void Filter()
        {
            string query = search.value?.Trim() ?? "";
            List<string> rows = query.Length >= 2 ? LocalizationCatalog.Search(query).ToList()
                : query.Length == 0 ? patch.Keys.OrderBy(id => id, StringComparer.Ordinal).ToList() : new();
            records.SetSelectionWithoutNotify(Array.Empty<int>());
            records.itemsSource = rows;
            records.EnableInClassList("ff-admin-hidden", rows.Count == 0);
            empty.EnableInClassList("ff-admin-hidden", rows.Count > 0);
            empty.text = query.Length switch
            {
                0 => T("ui.localization_dialog.no_changes_yet_use_shift_click_on"),
                1 => T("ui.localization_dialog.enter_at_least_two_characters"),
                _ => T("ui.localization_dialog.no_matches")
            };
            if (rows.Count > 0) records.ScrollToItem(0);
        }

        void ConfirmReset(bool show)
        {
            confirming = show;
            actions.EnableInClassList("ff-admin-hidden", show);
            confirmation.EnableInClassList("ff-admin-hidden", !show);
            search.SetEnabled(!show);
            records.SetEnabled(!show);
            Status(show ? T("ui.localization_dialog.remove_all_changes_from_the_json_file") :
                T("ui.localization_dialog.select_a_line_to_edit_search_shows"));
            VisualElement target = show ? keep : search;
            target.schedule.Execute(() => target.Focus());
        }

        internal void Cancel()
        {
            if (confirming) ConfirmReset(false);
            else if (returnToList) ShowList();
            else close();
        }

        void Save()
        {
            if (key != null && save.enabledSelf)
                Apply(() => patch.Save(key, english.value, russian.value), key);
        }

        void Apply(Action write, string id)
        {
            try { write(); }
            catch (Exception error) { Status(error.Message, true); return; }
            changed(id);
            if (returnToList || key == null) ShowList();
            else close();
        }

        void OnKey(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape) Cancel();
            else if (evt.actionKey && evt.keyCode == KeyCode.S) Save();
            else if (evt.keyCode == KeyCode.Tab && key != null)
            {
                var focused = view.focusController.focusedElement as VisualElement;
                if (focused == english || english.Contains(focused)) russian.Focus();
                else english.Focus();
            }
            else return;
            evt.StopImmediatePropagation();
        }

        void Status(string text, bool error = false)
        {
            status.text = text;
            status.EnableInClassList("ff-admin-error", error);
        }
    }
}
