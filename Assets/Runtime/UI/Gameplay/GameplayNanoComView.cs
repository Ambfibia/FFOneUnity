using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal static class GameplayNanoComView
    {
        // cnGUINanocom.RenderMenu slides only the menu group. The map stays on its own pivot.
        internal sealed class Slide
        {
            readonly VisualElement root, drawer, zoomControls;
            readonly IVisualElementScheduledItem animation;
            float started;
            Action onClosed;

            internal Slide(VisualElement root)
            {
                this.root = root;
                drawer = FFView.RequireClass<VisualElement>(root, "nanocom-drawer");
                zoomControls = FFView.RequireClass<VisualElement>(root, "nanocom-zoom-controls");
                drawer.SetEnabled(false);
                // The slide gates the group, preserving each button's own zoom limit.
                zoomControls.SetEnabled(false);
                started = Time.time;
                animation = drawer.schedule.Execute(Update).Every(16);
                Update();
            }

            internal void Close(VisualElement minimap, Action finished)
            {
                // The host has already detached the window. Finish beside the still-live HUD.
                if (!drawer.enabledSelf)
                {
                    finished();
                    return;
                }
                onClosed = finished;
                drawer.SetEnabled(false);
                drawer.Query<VisualElement>().ForEach(item => item.pickingMode = PickingMode.Ignore);
                for (int i = 0; i < root.styleSheets.count; i++)
                    drawer.styleSheets.Add(root.styleSheets[i]);
                minimap.Insert(0, drawer);
                started = Time.time;
                animation.Resume();
            }

            internal void Cancel()
            {
                animation.Pause();
                if (onClosed == null) return;
                drawer.RemoveFromHierarchy();
                onClosed();
                onClosed = null;
            }

            void Update()
            {
                float remaining = Mathf.Clamp01(1 - 2 * (Time.time - started));
                float phase = remaining * remaining;
                float offset = Mathf.Sin((onClosed != null ? 1 - phase : phase) * Mathf.PI * .5f);
                drawer.style.translate = new Translate(Length.Percent(100 * offset * offset), 0);
                if (remaining > 0) return;
                if (onClosed != null) { Cancel(); return; }
                animation.Pause();
                drawer.SetEnabled(true);
                zoomControls.SetEnabled(true);
            }
        }

        internal static void BindFullscreen(VisualElement root, Action toggle)
        {
            if (toggle == null) return;
            var button = Action(root, "fullscreen");
            button.AddToClassList("nanocom-has-fullscreen");
            void UpdateIcon()
            {
                button.EnableInClassList("retro-style-95d9e009aa074dfb", !Screen.fullScreen);
                button.EnableInClassList("retro-style-582d260bb82c200e", Screen.fullScreen);
            }
            UpdateIcon();
            button.clicked += toggle;
            button.schedule.Execute(UpdateIcon).Every(250);
        }

        static readonly (string Role, string Text)[] RussianCaptions =
        {
            ("leave", "ПОКИНУТЬ ГРУППУ"), ("warp-away", "ТЕЛЕПОРТАЦИЯ"), ("vehicle", "НА ТРАНСПОРТ"),
            ("inventory", "МОИ ВЕЩИ"), ("journal", "ЖУРНАЛ"), ("mail", "ПОЧТА"),
            ("map", "КАРТА"), ("settings", "НАСТРОЙКИ"), ("guide", "РУКОВОДСТВО"), ("quit", "ВЫХОД")
        };

        internal static VisualElement Instantiate() =>
            FFView.InstantiateClass("ui/views/Retrobution/NanoCom", "nanocom-view");

        internal static VisualElement Panel(VisualElement root) => FFView.RequireClass<VisualElement>(root, "nanocom-window");

        internal static Button Action(VisualElement root, string role) => FFView.RequireClass<Button>(root, "nanocom-action-" + role);

        internal static void Localize(VisualElement root, string language)
        {
            foreach (var (role, text) in RussianCaptions)
            {
                var caption = FFView.RequireClass<Label>(root, "nanocom-label-" + role);
                if (language == "ru") caption.text = text;
                FFWidgets.AutoFit(caption, buttonLabel: true);
            }
        }

        internal static void BindZoom(VisualElement root, Func<float> getRatio, Action<float> setRatio, bool enabled = true)
        {
            var closer = FFView.RequireClass<Button>(root, "nanocom-zoom-in");
            var farther = FFView.RequireClass<Button>(root, "nanocom-zoom-out");
            closer.clicked += () => Change(-1);
            farther.clicked += () => Change(1);
            Refresh();

            void Refresh()
            {
                float ratio = getRatio();
                closer.SetEnabled(enabled && ratio > GameplayMinimap.MinRatio);
                farther.SetEnabled(enabled && ratio < GameplayMinimap.MaxRatio);
            }

            void Change(int delta)
            {
                float ratio = getRatio();
                float next = Mathf.Clamp(ratio + delta, GameplayMinimap.MinRatio, GameplayMinimap.MaxRatio);
                if (!enabled || next == ratio) return;
                setRatio(next);
                Refresh();
            }
        }

        internal static void AttachMinimap(VisualElement root, VisualElement minimap)
        {
            var panel = Panel(root);
            panel.Insert(1, minimap);
            minimap.style.left = minimap.style.top = 0;
            minimap.style.scale = new Scale(Vector3.one);
        }

        internal static void Place(VisualElement root, float width, float height)
        {
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            GameplayMinimap.Layout(Panel(root), width, height);
            var shortcuts = FFView.RequireClass<VisualElement>(root, "nanocom-shortcuts");
            float scale = RetrobutionLayout.HudScale(height);
            shortcuts.style.bottom = 257 * scale;
            shortcuts.style.scale = new Scale(new Vector3(scale, scale, 1));
        }
    }
}
