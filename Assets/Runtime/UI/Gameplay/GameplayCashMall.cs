using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        VisualElement BuildCashMall()
        {
            const string art = "ui/en/cashmall/", vendor = "ui/en/vendor/";
            const string inventoryView = "ui/views/Retrobution/Inventory";
            var root = FFView.InstantiateClass(inventoryView, "inventory-screen");
            BindInventory(root, false, () => Windows.Close(), true);
            FFView.RequireClass<VisualElement>(root, "inventory-character").RemoveFromHierarchy();
            var shell = FFView.RequireClass<VisualElement>(root, "inventory-window");
            var panel = Group(shell, "cashmall-panel"); Rect(panel, 0, 0, 498, 653);
            string Copy(string key) => LocalizationCatalog.Lookup("ui.cashmall." + key, language);
            Image(panel, "cashmall-frame", vendor + "vendor-panel", 0, 0, 498, 653);
            Image(panel, "cash-info", vendor + "info", 3, 9, 481, 87);
            Label(panel, "cash-title", Copy("title"), 14, 10, 150, 20, false, 12);
            var list = Group(panel, "cash-list"); Rect(list, 11, 132, 486, 528);
            var skin = FFView.InstantiateClass(inventoryView, "ff-cashmall-list-skin");
            FFView.RequireClass<Label>(skin, "ff-cashmall-status").text = T("The shop is currently unavailable.", "Магазин сейчас недоступен.");
            list.Add(skin);
            Image(list, "cash-divider", art + "back-bar", 0, 20, 486, 13);
            string[] keys = { "new", "scroll", "potion", "equipment", "etc" };
            int[] x = {1,40,120,200,300}, w = {80,130,130,150,130};
            var tabs = new VisualElement[keys.Length];
            var buttons = new Button[keys.Length];
            int selected = 0;
            void SetTab(int index, bool hover)
            {
                string tab = index == 0 ? "first-tab" : "second-tab";
                string state = index == selected ? "" : hover ? "-button-hover" : "-button";
                FFStyle.Background(tabs[index], art + tab + state);
            }
            void Select(int index)
            {
                selected = index;
                for (int i = 0; i < tabs.Length; i++) SetTab(i, false);
                tabs[index].BringToFront();
                foreach (var button in buttons) button.BringToFront();
            }
            for (int i = 0; i < tabs.Length; i++)
            {
                tabs[i] = Group(list, "cash-tab-art-" + i);
                Rect(tabs[i], x[i], 2, w[i], 27);
            }
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i;
                // The curved ends of the art overlap the adjoining tabs. Keep the text and hit area inside each tab.
                int left = i == 0 ? 6 : 30;
                int right = i == 0 ? 31 : 36;
                var hit = Button(list, "cash-tab-" + i, Copy("tab."+keys[i]), x[i] + left, 5, w[i] - left - right, 15,
                    null, null, () => { if (selected != index) { Select(index); playSound?.Invoke("tab_click01"); } }, 11, chalet: true);
                hit.style.backgroundColor = Color.clear;
                buttons[i] = hit;
                hit.RegisterCallback<PointerEnterEvent>(_ => SetTab(index, true));
                hit.RegisterCallback<PointerLeaveEvent>(_ => SetTab(index, false));
            }
            Select(0);
            Button(panel, "cash-stuff", Copy("go_to_my_stuff"), 313, 595, 161, 25, vendor + "button-normal", vendor + "button-hover",
                () => { playSound?.Invoke("button"); Windows.Open(GameplayWindow.Inventory); });
            float elapsed = 0;
            var animation = panel.schedule.Execute(() => {
                elapsed = Mathf.Min(1, elapsed + Time.unscaledDeltaTime);
                float offset = (shell.worldBound.xMin / Mathf.Max(.1f, shell.resolvedStyle.scale.value.x) + 498);
                panel.style.left = -offset * (1-elapsed) * (1-elapsed);
            }).Every(16);
            panel.schedule.Execute(() => { animation.Pause(); panel.style.left = 0; }).StartingIn(1000);
            return root;
        }
    }
}
