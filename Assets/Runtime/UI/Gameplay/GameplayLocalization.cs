using System;
using System.IO;
using System.Linq;
using FFOne.Content;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        internal string LocalizationFile { get; set; } = Path.GetFullPath(Path.Combine(Application.dataPath,
            "..", "ToSer", "FFOne_Localization_Patch.json"));
        LocalizationPatch translations;
        VisualElement translationView, translationFocus;
        TextElement translationHover;
        LocalizationDialog translationDialog;
        bool editTranslations, selectingTranslation;
        int translationClosedFrame = -1;

        internal bool EditingTranslation => translationView?.parent != null;
        internal bool TranslationConsumesInput => EditingTranslation || translationClosedFrame == Time.frameCount;
        bool CanEditTranslations => !disposed && session.Snapshot.IsActive && socialClient != null &&
            !socialToken.IsCancellationRequested && chatUserLevel <= ChatCommandCatalog.Developer &&
            (socialClient.World == null || socialClient.World.UserLevel <= ChatCommandCatalog.Developer);

        void BindTranslationControls(VisualElement root, Action<string, bool> status)
        {
            CloseTranslation();
            var toggle = FFView.RequireClass<Button>(root, "ff-l10n-toggle");
            var changes = FFView.RequireClass<Button>(root, "ff-l10n-changes");
            var view = FFView.RequireClass<VisualElement>(root, "ff-l10n-dialog");
            view.RemoveFromHierarchy();
            for (int i = 0; i < root.styleSheets.count; ++i)
                if (!view.styleSheets.Contains(root.styleSheets[i])) view.styleSheets.Add(root.styleSheets[i]);
            translationView = view;
            translationDialog = null;
            toggle.clicked += () =>
            {
                if (!Prepare()) return;
                SetTranslationMode(!editTranslations);
                Refresh();
                status(editTranslations ? T("ui.localization.hold_shift_and_click_a_caption_to")
                    : T("ui.localization.text_editing_disabled"), false);
            };
            changes.clicked += () => { if (Prepare()) OpenTranslation(null); };
            Refresh();

            void Refresh()
            {
                toggle.text = editTranslations ? T("ui.localization.text_editor_on") : T("ui.localization.text_editor_off");
                toggle.EnableInClassList("ff-admin-current", editTranslations);
                changes.text = T("ui.localization.changes_json");
            }

            bool Prepare()
            {
                if (!CanEditTranslations || Windows.View != root) return false;
                try { LoadTranslations(); return true; }
                catch (Exception error) { status(error.Message, true); return false; }
            }
        }

        internal void LoadTranslations()
        {
            if (translations != null || !CanEditTranslations) return;
            translations = new LocalizationPatch(LocalizationFile, LocalizationCatalog.Original, language);
            LocalizationCatalog.Preview = translations;
            if (translations.Keys.Any()) RefreshTranslations(null);
        }

        void SetTranslationMode(bool value)
        {
            if (editTranslations == value) return;
            editTranslations = value;
            if (value)
            {
                parent.RegisterCallback<PointerDownEvent>(PickTranslation, TrickleDown.TrickleDown);
                parent.RegisterCallback<PointerMoveEvent>(HoverTranslation, TrickleDown.TrickleDown);
            }
            else
            {
                parent.UnregisterCallback<PointerDownEvent>(PickTranslation, TrickleDown.TrickleDown);
                parent.UnregisterCallback<PointerMoveEvent>(HoverTranslation, TrickleDown.TrickleDown);
                UpdateTranslationSelection();
            }
        }

        // The world camera normally captures the pointer. Release it before the
        // first hover, even when there is no menu open to receive key events.
        void UpdateTranslationSelection()
        {
            bool held = editTranslations && !EditingTranslation && Application.isFocused &&
                Keyboard.current?.shiftKey.isPressed == true;
            if (!held || translationHover?.panel == null) Highlight(null);
            if (held == selectingTranslation) return;
            selectingTranslation = held;
            if (!disposed) InputGateChanged?.Invoke();
            if (!held || Mouse.current == null || parent.panel == null) return;
            var point = Mouse.current.position.ReadValue();
            point.y = Screen.height - point.y;
            point = RuntimePanelUtils.ScreenToPanel(parent.panel, point);
            Highlight(LocalizationTarget.Pick(parent, point, parent.panel.Pick(point)));
        }

        void HoverTranslation(PointerMoveEvent evt) =>
            Highlight(evt.shiftKey && !EditingTranslation && CanEditTranslations
                ? LocalizationTarget.Pick(parent, evt.position, evt.target as VisualElement) : null);

        void Highlight(TextElement element)
        {
            if (element == translationHover) return;
            translationHover?.RemoveFromClassList("ff-l10n-hover");
            translationHover = element;
            element?.AddToClassList("ff-l10n-hover");
        }

        void PickTranslation(PointerDownEvent evt)
        {
            if (!evt.shiftKey || evt.button != 0 || EditingTranslation || !CanEditTranslations) return;
            var element = LocalizationTarget.Pick(parent, evt.position, evt.target as VisualElement);
            if (element == null) return;
            evt.StopImmediatePropagation();
            OpenTranslation(LocalizationTarget.Key(element));
        }

        void OpenTranslation(string key)
        {
            if (EditingTranslation || !CanEditTranslations || translations == null) return;
            Highlight(null);
            translationFocus = parent.panel?.focusController.focusedElement as VisualElement;
            translations.Language = language;
            translationDialog ??= new LocalizationDialog(translationView, language, translations,
                LocalizationFile, RefreshTranslations, CloseTranslation);
            layers.Add(translationView, UiLayer.Status);
            if (key == null) translationDialog.ShowChanges();
            else translationDialog.Edit(key);
            CancelItemDrag();
            InputGateChanged?.Invoke();
        }

        void RefreshTranslations(string key)
        {
            if (key == null || key.StartsWith("ui.command.", StringComparison.Ordinal))
            {
                ChatCommandCatalog.RefreshTranslations();
                if (!disposed) RefreshCommandHints();
            }
            LocalizationTarget.Refresh(parent, key, language);
            if (nanoComSlide != null && nanoComSlide.Root.parent == null)
                LocalizationTarget.Refresh(nanoComSlide.Root, key, language);
            worldAnnotations?.RefreshSpeech(key, language);
            if (!disposed && guideMails.Count > 0)
            {
                guideMails = BuildGuideMail();
                if (mailGuideFolder && mailDraft == null) RefreshMail();
            }
            if (!disposed && Windows.Current == GameplayWindow.Journal) RefreshJournal();
            objectiveLanguage = null;
            districtHud.InvalidateLanguage();
        }

        void CloseTranslation()
        {
            if (!EditingTranslation) return;
            translationView.RemoveFromHierarchy();
            translationClosedFrame = Time.frameCount;
            if (!disposed)
            {
                InputGateChanged?.Invoke();
                if (translationFocus?.panel == parent.panel && translationFocus?.enabledInHierarchy == true)
                    translationFocus.Focus();
            }
            translationFocus = null;
        }

        void DisposeTranslations()
        {
            SetTranslationMode(false);
            CloseTranslation();
            if (translations != null && LocalizationCatalog.Preview == translations)
            {
                LocalizationCatalog.Preview = null;
                if (translations.Keys.Any()) RefreshTranslations(null);
            }
            translations = null;
            translationView = null;
            translationDialog = null;
        }
    }
}
