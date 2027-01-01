using System;
using System.Runtime.CompilerServices;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal static class LocalizationTarget
    {
        static readonly ConditionalWeakTable<TextElement, LocalizedText> Bindings = new();
        static readonly LocalizedText Excluded = new(null, null);

        internal static void Bind(TextElement element, string key, Func<string, string> render = null)
        {
            Bindings.Remove(element);
            Bindings.Add(element, new LocalizedText(key, render));
        }

        internal static void Exclude(TextElement element)
        {
            Bindings.Remove(element);
            Bindings.Add(element, Excluded);
        }

        internal static bool IsExcluded(TextElement element) =>
            Bindings.TryGetValue(element, out var value) && value == Excluded;

        static LocalizedText Source(TextElement element)
        {
            if (Bindings.TryGetValue(element, out var bound)) return bound;
            return LocalizedText.Source(element.text);
        }

        // TextElement can keep the previous string when two keys have the same caption.
        internal static void SetCopy(this TextElement element, string text)
        {
            Bindings.Remove(element);
            var source = LocalizedText.Source(text);
            element.text = text;
            if (source != null && !ReferenceEquals(element.text, text)) Bindings.Add(element, source);
        }

        internal static string Substitute(this string template, string token, string value) =>
            LocalizedText.Transform(template, text => text.Replace(token, value));

        internal static string WithSuffix(this string template, string suffix) =>
            string.IsNullOrEmpty(suffix) ? template : LocalizedText.Transform(template, text => text + suffix);

        internal static string WithPrefix(this string template, string prefix) =>
            string.IsNullOrEmpty(prefix) ? template : LocalizedText.Transform(template, text => prefix + text);

        internal static string MessagePart(this string message, int index, string fallback = "") =>
            LocalizedText.Transform(message, text =>
            {
                int split = text.IndexOf('\n');
                if (split < 0) return index == 0 ? text : fallback;
                return index == 0 ? text.Substring(0, split) : text.Substring(split + 1);
            });

        internal static string Key(TextElement element)
        {
            var field = element.GetFirstAncestorOfType<TextField>();
            if (field == null || element == field.labelElement) return Source(element)?.Key;
            if (!ReferenceEquals(element, field.textEdition) || !string.IsNullOrEmpty(field.value)) return null;
            return LocalizedText.Source(field.textEdition.placeholder)?.Key;
        }

        internal static void Refresh(VisualElement root, string changed, string language)
        {
            root.Query<TextElement>().ForEach(element =>
            {
                var field = element.GetFirstAncestorOfType<TextField>();
                bool placeholder = field != null && ReferenceEquals(field.textEdition, element);
                if (field != null && !placeholder && field.labelElement != element) return;
                var source = placeholder ? LocalizedText.Source(field.textEdition.placeholder) : Source(element);
                if (source?.Key == null || changed != null && changed != source.Key) return;
                var text = LocalizationCatalog.Lookup(source.Key, language);
                if (text == source.Key) return;
                if (placeholder)
                    field.textEdition.placeholder = text;
                else if (Bindings.TryGetValue(element, out _))
                    element.text = source.Render == null ? text : source.Render(text);
                else
                    element.SetCopy(source.Render == null ? text : LocalizedText.Transform(text, source.Render));
            });
            FFWidgets.FitTree(root);
        }

        internal static TextElement Pick(VisualElement root, Vector2 position, VisualElement picked)
        {
            // Many painted labels deliberately ignore picking. Walk their visual order,
            // stopping at the first real pointer target so modal windows occlude the HUD.
            TextElement result = null;
            Visit(root);
            return result;

            bool Visit(VisualElement view)
            {
                var style = view.resolvedStyle;
                if (style.display == DisplayStyle.None || style.opacity <= 0 ||
                    style.overflow == Overflow.Hidden && !view.worldBound.Contains(position)) return false;
                if (view is TextField field)
                {
                    if (field.labelElement?.parent != null && Visit(field.labelElement)) return true;
                    if (field.textEdition is TextElement input && input.worldBound.Contains(position) &&
                        input.resolvedStyle.visibility == Visibility.Visible && Key(input) != null)
                    {
                        result = input;
                        return true;
                    }
                    return view == picked || picked != null && view.Contains(picked);
                }
                var children = view.hierarchy;
                for (int i = children.childCount - 1; i >= 0; i--)
                    if (Visit(children[i])) return true;
                if (view is TextElement text && style.visibility == Visibility.Visible &&
                    view.worldBound.Contains(position) && !string.IsNullOrWhiteSpace(text.text))
                {
                    if (Key(text) != null) result = text;
                    return true;
                }
                // A transparent dialogue backdrop captures normal input while leaving
                // the speaker's words visible. Its panel and controls still occlude text.
                return view == picked && !view.ClassListContains("ff-l10n-pass-through");
            }
        }
    }
}
