using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class SettingsWindow
    {
        VisualElement curveShield;

        void BindSpeedEffects()
        {
            const string path = "movement.speed_curve";
            var effect = FFView.RequireClass<VisualElement>(window, "option-motion-effect");
            var template = FFView.RequireClass<TemplateContainer>(window, "option-curve-row-template").templateSource;
            curveShield = FFView.RequireClass<VisualElement>(popup, "option-curve-shield");
            var rows = FFView.RequireClass<ScrollView>(curveShield, "option-curve-rows");
            var error = FFView.RequireClass<Label>(curveShield, "option-curve-error");
            var open = B("sensation");
            var add = B("add-point");
            var keep = B("keep-curve");
            refreshers.Add(() => effect.EnableInClassList("option-effect-available",
                Preferences.Draft.SelectToken(path).Any(point => (float)point["blur"] > 0)));
            open.clicked += () =>
            {
                if (modalOpen || !window.ClassListContains("option-has-admin")) return;
                EndCapture();
                modalOpen = true;
                popupFocus = open;
                rows.Clear();
                error.text = "";
                foreach (var point in Preferences.Draft.SelectToken(path))
                    Add((int)point["speed"], (float)point["fov"], (float)point["blur"]);
                curveShield.AddToClassList("option-curve-open");
                rows.scrollOffset = Vector2.zero;
                rows.Q<TextField>()?.Focus();
            };
            B("cancel-curve").clicked += DismissPopup;
            add.clicked += () =>
            {
                int speed = 0;
                foreach (var row in rows.Children())
                    if (int.TryParse(Field(row, "speed").value, out int value)) speed = Mathf.Max(value, speed);
                var next = Add(speed > int.MaxValue - 501 ? 1 : speed + 500, 0, 0);
                rows.schedule.Execute(() => { if (next.panel != null) rows.ScrollTo(next); });
                Field(next, "speed").Focus();
            };
            keep.clicked += () =>
            {
                var curve = new JArray();
                foreach (var row in rows.Children())
                {
                    if (!int.TryParse(Field(row, "speed").value, out int speed) || speed < 1 || speed == int.MaxValue ||
                        curve.Any(p => (int)p["speed"] == speed) ||
                        !Number(Field(row, "fov").value, out float fov) || fov < -150 || fov > 150 ||
                        !Number(Field(row, "blur").value, out float blur) || blur < 0 || blur > 100)
                    {
                        error.text = T("ui.option.speed.invalid", "Use distinct positive speeds, FOV from -150 to 150 and blur from 0 to 100.");
                        rows.ScrollTo(row);
                        return;
                    }
                    curve.Add(new JObject { ["speed"] = speed, ["fov"] = fov, ["blur"] = blur });
                }
                Preferences.Set(path, new JArray(curve.OrderBy(p => (int)p["speed"])));
                DismissPopup();
                Refresh();
            };

            static TextField Field(VisualElement row, string role) =>
                FFView.RequireClass<TextField>(row, "option-curve-" + role);

            static bool Number(string text, out float value) =>
                float.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && float.IsFinite(value);

            VisualElement Add(int speed, float fov, float blur)
            {
                var row = template.Instantiate();
                Field(row, "speed").value = speed.ToString();
                Field(row, "fov").value = fov.ToString(CultureInfo.InvariantCulture);
                Field(row, "blur").value = blur.ToString(CultureInfo.InvariantCulture);
                var remove = FFView.RequireClass<Button>(row, "option-curve-remove");
                remove.clicked += () =>
                {
                    if (rows.childCount <= 1) return;
                    row.RemoveFromHierarchy();
                    if (rows.childCount == 1) rows.Q<Button>(className: "option-curve-remove").SetEnabled(false);
                    add.Focus();
                };
                rows.Add(row);
                remove.SetEnabled(rows.childCount > 1);
                if (rows.childCount == 2) rows.Q<Button>(className: "option-curve-remove").SetEnabled(true);
                return row;
            }
        }
    }
}
