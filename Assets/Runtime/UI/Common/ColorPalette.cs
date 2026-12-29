using System;
using System.Collections.Generic;
using FFOne.Creation;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class ColorPalette
    {
        internal const int FirstCustom = 55, Count = 72, ChatDefaults = 18;
        readonly VisualElement host;
        readonly Label caption;
        readonly List<Button> colors;
        readonly bool chat;
        Button opener;
        Action<int> select;
        internal Action Dismissed;
        internal VisualElement ActiveView => select != null ? host : null;

        internal static bool IsCustom(int code) => code >= FirstCustom && code < FirstCustom + Count;

        internal static int EyeColorForFace(int faceStyle, int current, ref int savedCustomColor)
        {
            // Variant faces use the eye byte for a numbered texture. Keep the tint in the draft.
            if (CreationCatalog.UsesEyeVariants(faceStyle))
            {
                if (!IsCustom(current)) return current;
                savedCustomColor = current;
                return 1;
            }
            if (!IsCustom(savedCustomColor)) return current;
            int restored = savedCustomColor;
            savedCustomColor = 0;
            return restored;
        }

        internal static Color Shade(int index)
        {
            if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            float hue = index % 12 / 12f;
            return (index / 12) switch
            {
                0 => Color.HSVToRGB(hue, .35f, 1),
                1 => Color.HSVToRGB(hue, .68f, 1),
                2 => Color.HSVToRGB(hue, 1, 1),
                3 => Color.HSVToRGB(hue, .9f, .73f),
                4 => Color.HSVToRGB(hue, .85f, .45f),
                _ => Color.Lerp(Color.white, Color.black, index % 12 / 11f)
            };
        }

        internal ColorPalette(VisualElement parent, bool chat = false)
        {
            this.chat = chat;
            host = FFView.RequireClass<VisualElement>(parent, "ff-palette-host");
            caption = FFView.RequireClass<Label>(host, "ff-palette-caption");
            var defaults = FFView.RequireClass<VisualElement>(host, "ff-palette-defaults");
            if (!chat) defaults.RemoveFromHierarchy();
            colors = host.Query<Button>(className: "option-swatch").ToList();
            for (int i = 0; i < colors.Count; i++)
            {
                var button = colors[i];
                int code = chat ? i : FirstCustom + i;
                var color = chat ? GameplayChatPresentation.PaletteColor(code) : Shade(i);
                button.style.backgroundColor = color;
                button.text = "";
                button.tooltip = "#" + ColorUtility.ToHtmlStringRGB(color);
                button.clicked += () =>
                {
                    var accept = select;
                    Close();
                    accept?.Invoke(code);
                };
            }
            FFView.RequireClass<Button>(host, "ff-palette-close").clicked += () => Close();
            var shield = FFView.RequireClass<VisualElement>(host, "ff-palette-shield");
            shield.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.target != shield) return;
                evt.StopPropagation();
                Close();
            });
            host.RegisterCallback<NavigationCancelEvent>(evt =>
            {
                evt.StopPropagation();
                Close();
            });
        }

        internal static void Preview(Button button, string label, Color color)
        {
            button.text = label;
            FFView.RequireClass<VisualElement>(button, "ff-color-sample").style.backgroundColor = color;
        }

        internal void Open(Button trigger, string title, int code, Action<int> onSelect)
        {
            opener = trigger;
            caption.text = title;
            select = onSelect;
            int slot = chat ? code : code - FirstCustom;
            for (int i = 0; i < colors.Count; i++) colors[i].EnableInClassList("selected", i == slot);
            host.AddToClassList("ff-palette-open");
            host.BringToFront();
            host.schedule.Execute(() =>
            {
                if (select != null) colors[Mathf.Clamp(slot, 0, colors.Count - 1)].Focus();
            });
        }

        internal bool Close()
        {
            if (select == null) return false;
            select = null;
            host.RemoveFromClassList("ff-palette-open");
            opener.Focus();
            opener = null;
            Dismissed?.Invoke();
            return true;
        }
    }
}
