using System;
using System.Collections.Generic;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal static class GameplayNanoComView
    {
        // cnGUINanocom.RenderMenu slides only the menu group. The map stays on its own pivot.
        internal sealed class Slide
        {
            internal readonly VisualElement Root;
            readonly VisualElement panel, drawer, zoomControls;
            readonly List<VisualElement> pickable;
            readonly IVisualElementScheduledItem animation;
            float started;
            bool closing;
            internal bool Visible => Root.parent != null || closing;

            internal Slide(VisualElement root)
            {
                Root = root;
                panel = Panel(root);
                drawer = FFView.RequireClass<VisualElement>(root, "nanocom-drawer");
                zoomControls = FFView.RequireClass<VisualElement>(root, "nanocom-zoom-controls");
                pickable = drawer.Query<VisualElement>().Where(item => item.pickingMode == PickingMode.Position).ToList();
                animation = drawer.schedule.Execute(Update).Every(16);
                animation.Pause();
            }

            internal void Open()
            {
                drawer.SetEnabled(false);
                // The slide gates the group, preserving each button's own zoom limit.
                zoomControls.SetEnabled(false);
                started = Time.time;
                animation.Resume();
                Update();
            }

            internal void Close(VisualElement minimap)
            {
                // The host has already detached the window. Finish beside the still-live HUD.
                if (!drawer.enabledSelf) return;
                closing = true;
                drawer.SetEnabled(false);
                foreach (var item in pickable) item.pickingMode = PickingMode.Ignore;
                for (int i = 0; i < Root.styleSheets.count; i++)
                    drawer.styleSheets.Add(Root.styleSheets[i]);
                minimap.Insert(0, drawer);
                started = Time.time;
                animation.Resume();
            }

            internal void Cancel()
            {
                animation.Pause();
                if (!closing) return;
                closing = false;
                panel.Insert(0, drawer);
                for (int i = 0; i < Root.styleSheets.count; i++)
                    drawer.styleSheets.Remove(Root.styleSheets[i]);
                foreach (var item in pickable) item.pickingMode = PickingMode.Position;
            }

            void Update()
            {
                float remaining = Mathf.Clamp01(1 - 2 * (Time.time - started));
                float phase = remaining * remaining;
                float offset = Mathf.Sin((closing ? 1 - phase : phase) * Mathf.PI * .5f);
                drawer.style.translate = new Translate(Length.Percent(100 * offset * offset), 0);
                if (remaining > 0) return;
                if (closing) { Cancel(); return; }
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

        static readonly string[] CaptionRoles =
        {
            "leave", "warp-away", "vehicle", "inventory", "journal", "mail", "map", "settings", "guide", "quit"
        };

        internal static VisualElement Instantiate() =>
            FFView.InstantiateClass("ui/views/Retrobution/NanoCom", "nanocom-view");

        internal static VisualElement Panel(VisualElement root) => FFView.RequireClass<VisualElement>(root, "nanocom-window");

        internal static Button Action(VisualElement root, string role) => FFView.RequireClass<Button>(root, "nanocom-action-" + role);

        internal static void Localize(VisualElement root, string language)
        {
            foreach (string role in CaptionRoles)
            {
                var caption = FFView.RequireClass<Label>(root, "nanocom-label-" + role);
                caption.SetCopy(LocalizationCatalog.Lookup("ui.nanocom.action." + role, language));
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
