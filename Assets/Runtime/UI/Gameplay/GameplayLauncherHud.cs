using System;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class GameplayLauncherHud : IDisposable
    {
        readonly VisualElement viewport, hud, view, band, cross, bar;
        readonly Label title, tip;

        internal GameplayLauncherHud(VisualElement viewport, UiLayers layers, string language)
        {
            this.viewport = viewport;
            hud = layers.Host(UiLayer.Hud);
            view = FFView.InstantiateRoot("ui/views/Retrobution/WorldLauncher");
            band = FFView.RequireClass<VisualElement>(view, "world-launcher-band");
            cross = FFView.RequireClass<VisualElement>(view, "world-launcher-cross");
            bar = FFView.RequireClass<VisualElement>(view, "world-launcher-power");
            title = FFView.RequireClass<Label>(view, "world-launcher-title");
            tip = FFView.RequireClass<Label>(view, "world-launcher-tip");
            FFWidgets.AutoFit(title);
            FFWidgets.AutoFit(tip);
            SetLanguage(language);
            Layout();
            if (viewport.panel?.focusController.focusedElement is VisualElement focused && hud.Contains(focused))
                focused.Blur();
            hud.AddToClassList("ff-hud--launcher");
            layers.Add(view, UiLayer.Window);
        }

        internal void SetCharge(float charge)
        {
            // CnGuiLauncher moves a 31px marker inside a 500px track, starting 30px below the top.
            bar.style.top = Length.Percent(Mathf.Lerp(499, 30, charge) * 100 / 595);
        }

        internal void SetLanguage(string language)
        {
            title.text = LocalizationCatalog.Lookup("ui.launcher.power", language);
            tip.text = LocalizationCatalog.Lookup("ui.launcher.tip", language);
            FFWidgets.FitTree(view);
        }

        internal void Layout()
        {
            float width = viewport.resolvedStyle.width;
            float height = viewport.resolvedStyle.height;
            if (!(width > 0 && height > 0)) return;
            // Keep the sight centred, with room on the left for the gauge and below for wrapped text.
            float size = Mathf.Min(660, Mathf.Min((width - 16) * 660 / 1018, height - 40));
            band.style.height = cross.style.width = Mathf.Max(0, Mathf.Floor(size));
        }

        public void Dispose()
        {
            view.RemoveFromHierarchy();
            hud.RemoveFromClassList("ff-hud--launcher");
        }
    }
}
