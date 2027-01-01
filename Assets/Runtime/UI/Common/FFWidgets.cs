using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal static class FFWidgets
    {
        internal static void AppearanceSwatch(Button button, Color color, int index, bool numbered)
        {
            button.EnableInClassList("creation-eye-variant", numbered);
            button.text = numbered ? (index + 1).ToString() : "";
            if (numbered) button.style.unityBackgroundImageTintColor = StyleKeyword.Null;
            else button.style.unityBackgroundImageTintColor = color;
        }

        // Opening a dialog should not paint its default action as hovered. Keep
        // the keyboard shortcut until navigation explicitly focuses a control.
        internal static void FocusWindow(VisualElement window, Button defaultAction = null)
        {
            window.focusable = true;
            window.tabIndex = -1;
            window.Focus();
            if (defaultAction == null) return;
            window.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                if (evt.target != window || !defaultAction.enabledInHierarchy) return;
                evt.StopPropagation();
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = defaultAction;
                defaultAction.SendEvent(submit);
            });
        }

        internal static void BindTextEditing(TextField field)
        {
            field.RegisterCallback<KeyDownEvent>(evt => {
                if (evt.altKey) return;
                if (evt.ctrlKey || evt.commandKey)
                {
                    if (evt.keyCode != KeyCode.A) return;
                    field.SelectRange(0, field.value.Length);
                }
                else
                {
                    if (evt.keyCode is not (KeyCode.LeftArrow or KeyCode.RightArrow)) return;
                    bool left = evt.keyCode == KeyCode.LeftArrow;
                    int cursor = field.cursorIndex, anchor = field.selectIndex;
                    int next;
                    if (!evt.shiftKey && cursor != anchor)
                        next = left ? Math.Min(cursor, anchor) : Math.Max(cursor, anchor);
                    else
                    {
                        var boundaries = System.Globalization.StringInfo.ParseCombiningCharacters(field.value);
                        int index = Array.BinarySearch(boundaries, cursor);
                        int step = index >= 0 ? index + (left ? -1 : 1) : ~index - (left ? 1 : 0);
                        next = step < 0 ? 0 : step >= boundaries.Length ? field.value.Length : boundaries[step];
                    }
                    field.SelectRange(next, evt.shiftKey ? anchor : next);
                }
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);
        }
        sealed class TextFit
        {
            public float BaseSize, Width, Desired;
            public Button Button;
            public TextElement Caption;
        }
        static readonly ConditionalWeakTable<TextElement, TextFit> TextFits = new ConditionalWeakTable<TextElement, TextFit>();
        static readonly ConditionalWeakTable<Button, TextFit> ButtonCaptions = new();
        internal const string Controls = "ui/en/character/selection/controls/";
        internal static Texture2D Texture(string path) => string.IsNullOrEmpty(path) ? null : FFOne.Content.ContentAssets.Load<Texture2D>(path);

        internal static void Rect(VisualElement element, float x, float y, float width, float height)
        {
            element.style.position = Position.Absolute;
            element.style.left = x;
            element.style.top = y;
            element.style.width = width;
            element.style.height = height;
        }

        internal static void Rect(VisualElement element, UnityEngine.Rect rect) => Rect(element, rect.x, rect.y, rect.width, rect.height);

        internal static void Font(VisualElement element, bool chalet = false, int size = 14)
        {
            string path = "fonts/" + (chalet ? "chaletbook-regular" : "jeffe");
            var fontAsset = FFOne.Content.ContentAssets.Load<UnityEngine.TextCore.Text.FontAsset>(path + "-sdf");
            if (fontAsset != null) element.style.unityFontDefinition = FontDefinition.FromSDFFont(fontAsset);
            else
            {
                var font = FFOne.Content.ContentAssets.Load<Font>(path);
                if (font != null) element.style.unityFontDefinition = FontDefinition.FromFont(font);
            }
            element.style.unityFontStyleAndWeight = FontStyle.Normal;
            element.style.fontSize = size;
            if (element is TextElement text && TextFits.TryGetValue(text, out var fit)) fit.BaseSize = size;
        }

        internal static VisualElement Group(VisualElement parent, string name)
        {
            var result = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
            parent.Add(result);
            return result;
        }

        internal static Image Image(VisualElement parent, string name, string path, float x, float y, float w, float h)
        {
            var image = new Image { name = name, image = string.IsNullOrEmpty(path) ? null : Texture(path),
                scaleMode = ScaleMode.StretchToFill, pickingMode = PickingMode.Ignore };
            Rect(image, x, y, w, h);
            parent.Add(image);
            return image;
        }

        internal static Label Label(VisualElement parent, string name, string text, float x, float y, float w, float h,
            bool chalet = false, int size = 14, bool centered = true)
        {
            var label = new Label(chalet ? text : FFStyle.Caption(text)) { name = name, pickingMode = PickingMode.Ignore };
            label.AddToClassList("ff-label");
            Font(label, chalet, size);
            label.style.unityTextAlign = centered ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            Rect(label, x, y, w, h);
            parent.Add(label);
            AutoFit(label);
            return label;
        }

        internal static TextField Field(VisualElement parent, string name, float x, float y, float w, float h, bool password = false)
        {
            var field = new TextField { name = name, isPasswordField = password, maxLength = 32, maskChar = '*' };
            field.AddToClassList("ff-input");
            Font(field, true);
            FFStyle.Background(field, "ui/en/launcher/login/ff-textfield-normal");
            Rect(field, x, y, w, h);
            parent.Add(field);
            return field;
        }

        internal static Button Button(VisualElement parent, string name, string text, float x, float y, float w, float h,
            string normal, string hover, Action clicked, int fontSize = 12, bool chalet = false)
        {
            var button = new Button(clicked) { name = name, text = FFStyle.Caption(text) };
            button.AddToClassList("ff-button");
            Font(button, chalet, fontSize);
            Rect(button, x, y, w, h);
            Skin(button, normal, hover);
            parent.Add(button);
            AutoFit(button);
            return button;
        }

        // Authored controls keep their geometry. A wrapping label can use multiple lines.
        internal static void AutoFit(TextElement element, float width = 0, bool buttonLabel = false)
        {
            if (TextFits.TryGetValue(element, out var existing)) { existing.Width = width; return; }
            var fit = new TextFit { Width = width };
            TextFits.Add(element, fit);
            var button = buttonLabel ? element.parent as Button : element as Button;
            if (button != null)
            {
                fit.Button = button;
                fit.Caption = element;
                ButtonCaptions.Add(button, fit);
                void UpdateCaption() => element.EnableInClassList("ff-action-caption", element.text?.Length > 1);
                UpdateCaption();
                element.RegisterValueChangedCallback(_ =>
                {
                    UpdateCaption();
                    element.schedule.Execute(() => FitText(element));
                });
            }
            element.RegisterCallback<GeometryChangedEvent>(_ => FitText(element));
            element.RegisterCallback<AttachToPanelEvent>(_ => element.schedule.Execute(() => FitText(element)));
        }
        internal static void FitTree(VisualElement root)
        {
            root.schedule.Execute(() => root.Query<TextElement>().ForEach(FitText));
        }
        static void FitText(TextElement element)
        {
            if (!TextFits.TryGetValue(element, out var fit) || element.panel == null) return;
            var style = element.resolvedStyle;
            if (style.fontSize <= 0 || float.IsNaN(element.contentRect.width) || element.contentRect.width <= 0) return;
            if (fit.BaseSize == 0) fit.BaseSize = style.fontSize;
            float width = fit.Width > 0 ? fit.Width : element.contentRect.width;
            var size = element.MeasureTextSize(element.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
            float desired = Mathf.Max(6, Mathf.Min(fit.BaseSize, size.x > 0 ? style.fontSize * width / size.x : fit.BaseSize));
            if (style.whiteSpace == WhiteSpace.Normal && desired < fit.BaseSize && element.contentRect.height > 0)
            {
                // Measure in the current font size and scale both axes to the candidate size.
                float low = desired, high = fit.BaseSize;
                for (int i = 0; i < 8; i++)
                {
                    float candidate = i == 0 ? high : (low + high) * .5f;
                    float ratio = candidate / style.fontSize;
                    var wrapped = element.MeasureTextSize(element.text, width / ratio, VisualElement.MeasureMode.AtMost,
                        0, VisualElement.MeasureMode.Undefined);
                    if (wrapped.y * ratio <= element.contentRect.height + .5f)
                    {
                        low = candidate;
                        if (candidate == high) break;
                    }
                    else high = candidate;
                }
                desired = low;
            }
            if (fit.Button != null && fit.Button.parent != null && element.ClassListContains("ff-action-caption"))
            {
                fit.Desired = desired;
                FitButtonGroup(fit);
            }
            else SetSize(element, desired);
        }

        // Sibling actions of the same authored size share the most restrictive caption.
        // Store their independent measurements so a shorter translation can grow back.
        static void FitButtonGroup(TextFit current)
        {
            var parent = current.Button.parent;
            float height = current.Button.layout.height;
            float size = current.Desired;
            bool Matches(TextFit other) => other.BaseSize == current.BaseSize && other.Desired > 0 &&
                Mathf.Abs(other.Button.layout.height - height) < 1 && other.Button.resolvedStyle.display != DisplayStyle.None &&
                other.Caption.ClassListContains("ff-action-caption");
            for (int i = 0; i < parent.childCount; i++)
                if (parent[i] is Button button && ButtonCaptions.TryGetValue(button, out var fit) && Matches(fit))
                    size = Mathf.Min(size, fit.Desired);
            for (int i = 0; i < parent.childCount; i++)
                if (parent[i] is Button button && ButtonCaptions.TryGetValue(button, out var fit) && Matches(fit))
                    SetSize(fit.Caption, size);
        }

        static void SetSize(TextElement element, float desired)
        {
            if (Mathf.Abs(element.resolvedStyle.fontSize - desired) > .05f) element.style.fontSize = desired;
        }
        internal static void Padding(VisualElement element, float left = 10, float right = 6, float top = 4, float bottom = 6)
        {
            element.style.paddingLeft = left; element.style.paddingRight = right;
            element.style.paddingTop = top; element.style.paddingBottom = bottom;
        }
        internal static void ScaledRect(VisualElement element, UnityEngine.Rect rect, float scale, Vector2 pivot)
        {
            Rect(element, pivot.x + (rect.x - pivot.x) * scale, pivot.y + (rect.y - pivot.y) * scale, rect.width, rect.height);
            element.style.transformOrigin = new TransformOrigin(0, 0);
            element.style.scale = new Scale(new Vector3(scale, scale, 1));
        }

        internal static void LayoutPrompt(VisualElement panel, float width, float height)
        {
            if (!(width > 0 && height > 0)) return;
            const int PanelWidth = 600, PanelHeight = 164;
            var rect = new UnityEngine.Rect(((int)width - PanelWidth) / 2, ((int)height - PanelHeight) / 2, PanelWidth, PanelHeight);
            float scale = Mathf.Min(RetrobutionLayout.Scale(height), width / PanelWidth);
            ScaledRect(panel, rect, scale, new Vector2((int)width / 2, (int)height / 2));
        }

        internal static void Skin(Button button, string normal, string hover)
        {
            FFStyle.Button(button, normal, hover);
        }

        // Spread a tap over several frames, including after an early release.
        internal static void Hold(Button button, Action<float> advance, float tapDuration = 0)
        {
            bool held = false;
            float remaining = 0;
            double previous = 0;
            IVisualElementScheduledItem timer = null;
            timer = button.schedule.Execute(Tick).Every(0);
            timer.Pause();
            void Begin(float duration)
            {
                previous = Time.unscaledTimeAsDouble;
                remaining = duration;
                timer.Resume();
            }
            void Stop()
            {
                held = false;
                remaining = 0;
                timer.Pause();
            }
            void Tick()
            {
                if (!button.enabledInHierarchy || !held && remaining <= 0)
                {
                    Stop();
                    return;
                }
                double now = Time.unscaledTimeAsDouble;
                float elapsed = Mathf.Min((float)(now - previous), 1f / 30);
                previous = now;
                if (!held) elapsed = Mathf.Min(elapsed, remaining);
                if (elapsed <= 0) return;
                remaining = Mathf.Max(0, remaining - elapsed);
                advance(elapsed);
            }
            button.RegisterCallback<PointerDownEvent>(evt => {
                if (evt.button != 0 || !button.enabledInHierarchy) return;
                held = true;
                Begin(tapDuration);
                button.CapturePointer(evt.pointerId);
            }, TrickleDown.TrickleDown);
            button.RegisterCallback<PointerUpEvent>(evt => {
                if (evt.button != 0) return;
                held = false;
                button.ReleasePointer(evt.pointerId);
            }, TrickleDown.TrickleDown);
            button.RegisterCallback<PointerCaptureOutEvent>(_ => { if (held) Stop(); });
            button.RegisterCallback<PointerCancelEvent>(_ => Stop());
            button.RegisterCallback<DetachFromPanelEvent>(_ => Stop());
            button.RegisterCallback<NavigationSubmitEvent>(_ => Begin(tapDuration > 0 ? tapDuration : .1f), TrickleDown.TrickleDown);
        }
    }
}
