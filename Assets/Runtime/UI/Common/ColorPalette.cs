using System;
using System.Collections.Generic;
using System.Globalization;
using FFOne.Creation;
using FFOne.Network;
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
        readonly RgbEditor rgb;
        Button opener;
        Action<int> select;
        internal Action Dismissed;
        internal VisualElement ActiveView => select != null ? host : null;

        internal static bool IsCustom(int code) => CharacterStyle.IsRgb(code) || code >= FirstCustom && code < FirstCustom + Count;

        internal static Color Tint(int code) => CharacterStyle.IsRgb(code)
            ? (Color)new Color32((byte)((code >> 16) & 255), (byte)((code >> 8) & 255), (byte)(code & 255), 255)
            : Shade(code - FirstCustom);

        internal static Color Resolve(int code, Color[] defaults) => IsCustom(code) ? Tint(code) : defaults[code - 1];

        internal static Color FromHsl(float hue, float saturation, float lightness)
        {
            var pure = Color.HSVToRGB(hue, 1, 1);
            var vivid = lightness <= .5f
                ? Color.Lerp(Color.black, pure, lightness * 2)
                : Color.Lerp(pure, Color.white, lightness * 2 - 1);
            return Color.Lerp(new Color(lightness, lightness, lightness), vivid, saturation);
        }

        internal static void ToHsl(Color color, ref float hue, ref float saturation, out float lightness)
        {
            Color.RGBToHSV(color, out float h, out float s, out float value);
            float chroma = s * value;
            lightness = value - chroma * .5f;
            // Neutral colors have no hue. At white and black saturation is also
            // undefined, so keep the previous setting when crossing either edge.
            if (chroma > 0) hue = h;
            if (lightness > 0 && lightness < 1)
                saturation = Mathf.Clamp01(chroma / (1 - Mathf.Abs(2 * lightness - 1)));
        }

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
            host = FFView.RequireClass<VisualElement>(parent, "ff-palette-host");
            caption = FFView.RequireClass<Label>(host, "ff-palette-caption");
            if (chat)
            {
                colors = host.Query<Button>(className: "option-swatch").ToList();
                for (int i = 0; i < colors.Count; i++)
                {
                    int code = i;
                    var button = colors[i];
                    var color = GameplayChatPresentation.PaletteColor(code);
                    button.style.backgroundColor = color;
                    button.text = "";
                    button.tooltip = "#" + ColorUtility.ToHtmlStringRGB(color);
                    button.clicked += () => Accept(code);
                }
            }
            else rgb = new RgbEditor(host, Accept);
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

        void Accept(int code)
        {
            var accept = select;
            Close(accepted: true);
            accept?.Invoke(code);
        }

        internal void Open(Button trigger, string title, int code, Action<int> onSelect, Color[] defaults = null,
            Action<int> onPreview = null)
        {
            opener = trigger;
            caption.text = title;
            select = onSelect;
            if (rgb != null) rgb.Reset(code, Resolve(code, defaults), onPreview);
            else for (int i = 0; i < colors.Count; i++) colors[i].EnableInClassList("selected", i == code);
            host.AddToClassList("ff-palette-open");
            host.BringToFront();
            host.schedule.Execute(() =>
            {
                if (select == null) return;
                if (rgb != null) rgb.Focus();
                else colors[Mathf.Clamp(code, 0, colors.Count - 1)].Focus();
            });
        }

        internal bool Close() => Close(accepted: false);

        bool Close(bool accepted)
        {
            if (select == null) return false;
            select = null;
            rgb?.Finish(accepted);
            host.RemoveFromClassList("ff-palette-open");
            opener.Focus();
            opener = null;
            Dismissed?.Invoke();
            return true;
        }

        sealed class RgbEditor
        {
            readonly VisualElement spectrum, saturationBar, point, level, before, after;
            readonly TextField hex;
            readonly TextField[] channels = new TextField[3];
            readonly Button apply;
            Color32 color, initial;
            int original, displayed;
            Action<int> preview;
            float hue, saturation, lightness;

            public RgbEditor(VisualElement host, Action<int> accept)
            {
                VisualElement Part(string role) => FFView.RequireClass<VisualElement>(host, "ff-rgb-" + role);
                spectrum = Part("spectrum");
                saturationBar = Part("saturation");
                point = Part("point");
                level = Part("level");
                before = Part("before");
                after = Part("after");
                apply = FFView.RequireClass<Button>(host, "ff-rgb-apply");
                hex = FFView.RequireClass<TextField>(host, "ff-rgb-hex");
                var rows = host.Query<VisualElement>(className: "ff-rgb-channel").ToList();
                for (int i = 0; i < channels.Length; i++)
                {
                    int channel = i;
                    var row = rows[i];
                    var input = channels[i] = FFView.RequireClass<TextField>(row, "ff-rgb-value");
                    new PadQuantity(input, 0, byte.MaxValue);
                    input.RegisterValueChangedCallback(_ => ReadChannels(input));
                    FFView.RequireClass<Button>(row, "ff-rgb-less").clicked += () => Step(channel, -1);
                    FFView.RequireClass<Button>(row, "ff-rgb-more").clicked += () => Step(channel, 1);
                }
                hex.RegisterValueChangedCallback(evt =>
                {
                    string digits = evt.newValue.Trim();
                    if (digits.StartsWith("#", StringComparison.Ordinal)) digits = digits.Substring(1);
                    if (digits.Length == 6 && int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
                        SetColor(Tint(CharacterStyle.RgbTag | rgb), hex);
                    else
                    {
                        hex.AddToClassList("ff-rgb-invalid");
                        apply.SetEnabled(false);
                    }
                });
                spectrum.generateVisualContent += context => Paint(context, true);
                saturationBar.generateVisualContent += context => Paint(context, false);
                BindDrag(spectrum);
                BindDrag(saturationBar);
                apply.clicked += Commit;
                host.RegisterCallback<KeyDownEvent>(evt =>
                {
                    if (evt.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter)) return;
                    if (evt.target is not VisualElement target || target is Button) return;
                    evt.StopPropagation();
                    Commit();
                }, TrickleDown.TrickleDown);

                void Commit()
                {
                    if (!apply.enabledInHierarchy) return;
                    accept(displayed);
                }
            }

            public void Reset(int code, Color32 start, Action<int> onPreview)
            {
                original = displayed = code;
                preview = onPreview;
                initial = start;
                before.style.backgroundColor = (Color)start;
                hue = 0;
                saturation = 1;
                SetColor(start);
            }

            public void Finish(bool accepted)
            {
                if (!accepted && displayed != original) preview?.Invoke(original);
                preview = null;
            }

            public void Focus() => apply.Focus();

            void ReadChannels(TextField input)
            {
                var next = color;
                bool valid = true;
                for (int i = 0; i < channels.Length; i++)
                {
                    bool parsed = byte.TryParse(channels[i].value, NumberStyles.None, CultureInfo.InvariantCulture, out byte component);
                    channels[i].EnableInClassList("ff-rgb-invalid", !parsed);
                    valid &= parsed;
                    next[i] = component;
                }
                if (valid) SetColor(next, input);
                else apply.SetEnabled(false);
            }

            void Step(int channel, int delta)
            {
                var next = color;
                next[channel] = (byte)Mathf.Clamp(next[channel] + delta, 0, 255);
                SetColor(next);
            }

            void SetColor(Color32 next, TextField input = null)
            {
                color = next;
                ToHsl(color, ref hue, ref saturation, out lightness);
                Refresh(input);
            }

            void Refresh(TextField input = null)
            {
                after.style.backgroundColor = (Color)color;
                point.style.backgroundColor = (Color)color;
                point.style.left = Length.Percent((1 - lightness) * 100);
                point.style.top = Length.Percent(hue * 100);
                level.style.top = Length.Percent((1 - saturation) * 100);
                saturationBar.MarkDirtyRepaint();
                hex.RemoveFromClassList("ff-rgb-invalid");
                if (input != hex) hex.SetValueWithoutNotify("#" + ColorUtility.ToHtmlStringRGB(color));
                for (int i = 0; i < channels.Length; i++)
                {
                    channels[i].RemoveFromClassList("ff-rgb-invalid");
                    if (input == null || input == hex) channels[i].SetValueWithoutNotify(color[i].ToString());
                }
                apply.SetEnabled(true);
                // Preserve the original code when returning to the same RGB, including free barber colours.
                int code = color.r == initial.r && color.g == initial.g && color.b == initial.b ? original :
                    CharacterStyle.RgbTag | (color.r << 16) | (color.g << 8) | color.b;
                if (displayed == code) return;
                displayed = code;
                preview?.Invoke(code);
            }

            void BindDrag(VisualElement area)
            {
                area.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0) return;
                    area.CapturePointer(evt.pointerId);
                    Drag(evt.localPosition);
                    evt.StopPropagation();
                });
                area.RegisterCallback<PointerMoveEvent>(evt =>
                {
                    if (area.HasPointerCapture(evt.pointerId)) Drag(evt.localPosition);
                });
                area.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (area.HasPointerCapture(evt.pointerId)) area.ReleasePointer(evt.pointerId);
                });

                void Drag(Vector2 position)
                {
                    var rect = area.contentRect;
                    float y = Mathf.InverseLerp(rect.yMin, rect.yMax, position.y);
                    if (area == saturationBar) saturation = 1 - y;
                    else
                    {
                        hue = y;
                        lightness = 1 - Mathf.InverseLerp(rect.xMin, rect.xMax, position.x);
                    }
                    color = FromHsl(hue, saturation, lightness);
                    Refresh();
                }
            }

            void Paint(MeshGenerationContext context, bool gradient)
            {
                // UI Toolkit interpolates vertex tints in linear light. Sample the
                // sRGB ramps in both directions so the pointer matches the HEX value.
                int strips = gradient ? 144 : 32, columns = gradient ? 49 : 2;
                var rect = context.visualElement.contentRect;
                var mesh = context.Allocate((strips + 1) * columns, strips * (columns - 1) * 6);
                for (int i = 0; i <= strips; i++)
                {
                    float t = (float)i / strips, y = rect.yMin + t * rect.height;
                    Color row = gradient ? Color.HSVToRGB(t, 1, 1) : FromHsl(hue, 1 - t, lightness);
                    for (int j = 0; j < columns; j++)
                    {
                        float u = (float)j / (columns - 1);
                        var tint = row;
                        if (gradient)
                            tint = u < .5f ? Color.Lerp(Color.white, row, u * 2) : Color.Lerp(row, Color.black, u * 2 - 1);
                        mesh.SetNextVertex(new Vertex
                        {
                            position = new Vector3(rect.xMin + rect.width * u, y, Vertex.nearZ),
                            tint = tint
                        });
                        if (i == 0 || j == 0) continue;
                        ushort a = (ushort)((i - 1) * columns + j - 1), b = (ushort)(a + columns);
                        mesh.SetNextIndex(a); mesh.SetNextIndex((ushort)(a + 1)); mesh.SetNextIndex(b);
                        mesh.SetNextIndex(b); mesh.SetNextIndex((ushort)(a + 1)); mesh.SetNextIndex((ushort)(b + 1));
                    }
                }
            }
        }
    }
}
