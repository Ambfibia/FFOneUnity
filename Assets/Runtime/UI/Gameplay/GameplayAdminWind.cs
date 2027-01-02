using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FFOne.World;
using UnityEngine.UIElements;
using Location = FFOne.UI.CharacterLocations.Location;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        void BindAdminWind(VisualElement root, Button open)
        {
            var popup = FFView.RequireClass<VisualElement>(root, "ff-wind-editor");
            var window = FFView.RequireClass<VisualElement>(root, "ff-admin-window");
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(popup, "ff-wind-" + role);
            var search = Find<TextField>("search");
            var list = Find<ListView>("list");
            var table = Find<VisualElement>("table");
            var total = Find<Label>("total");
            var status = Find<Label>("status");
            var save = Find<Button>("save");
            var defaults = Find<Button>("defaults");
            var inputs = table.Query<TextField>(className: "ff-wind-percent").ToList();
            var fills = table.Query<VisualElement>(className: "ff-wind-fill").ToList();
            var levels = table.Query<Label>(className: "ff-wind-level").ToList();
            var culture = CultureInfo.GetCultureInfo(language == "ru" ? "ru-RU" : "en-US");
            var values = new decimal[WindDistribution.Levels];
            var drafts = new Dictionary<Location, string[]>();
            Dictionary<Location, string> names = null;
            Location selected = null;
            string Format(decimal percent) => percent.ToString("0.#", culture);
            open.text = Find<Label>("title").text = T("ui.wind.title");
            Find<Label>("strength").text = T("ui.wind.strength");
            Find<Label>("chance").text = T("ui.wind.chance");
            Find<Label>("total-label").text = T("ui.wind.total");
            search.textEdition.placeholder = T("ui.wind.search");
            save.text = T("ui.admin_quests.save");
            defaults.text = T("ui.wind.defaults");
            for (int i = 0; i < inputs.Count; i++)
            {
                levels[i].text = i.ToString();
                inputs[i].RegisterValueChangedCallback(_ => UpdateTotal());
            }
            ConfigureEditorList<Location>(list, place => names[place], Select);
            open.clicked += () =>
            {
                if (chatPending || !AdminAvailable) return;
                names ??= WindDistribution.Locations().ToDictionary(place => place, Name);
                var here = locationDebugWorld && locationDebugWorld.Player
                    ? WindDistribution.Resolve(locationDebugWorld.MapNumber, locationDebugWorld.Player.position)
                    : WindDistribution.Resolve(session.Snapshot.MapNumber, session.Snapshot.WorldPosition);
                closeAdminPopup = Close;
                window.SetEnabled(false);
                popup.RemoveFromClassList("ff-admin-hidden");
                search.SetValueWithoutNotify("");
                Filter(here);
                search.Focus();
            };
            root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                if (closeAdminPopup == Close) closeAdminPopup = null;
            });
            Find<Button>("close").clicked += Close;
            search.RegisterValueChangedCallback(_ => Filter(selected));
            defaults.clicked += () => Display(WindDistribution.Default);
            save.clicked += Save;

            string Name(Location place)
            {
                if (place.Map == 0) return CharacterLocations.JournalLocation(place, language);
                string key = $"content.tabledata.instance.warp_name.{place.Map}.str_name_string";
                string name = T(key);
                if (name == key || string.IsNullOrWhiteSpace(name)) name = place.District;
                string zone = T("content.location.infected_zone");
                return name.IndexOf(zone, StringComparison.OrdinalIgnoreCase) >= 0
                    ? $"#{place.Map}   {name}" : $"#{place.Map}   {name} — {zone}";
            }

            void Close()
            {
                closeAdminPopup = null;
                selected = null;
                drafts.Clear();
                popup.AddToClassList("ff-admin-hidden");
                window.SetEnabled(true);
                open.Focus();
            }

            void Filter(Location preferred)
            {
                string query = search.value.Trim();
                var rows = names.Keys.Where(place => names[place].IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    place.District.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(place => names[place]).ToList();
                ShowEditorRows(list, rows, rows.FindIndex(place => place.Key == preferred?.Key), Select);
            }

            void Select(Location place)
            {
                selected = place;
                table.SetEnabled(place != null);
                defaults.SetEnabled(place != null);
                if (place == null)
                {
                    save.SetEnabled(false);
                    Status(T("ui.wind.empty"));
                    return;
                }
                string path = WindDistribution.FilePath(AdminOutputDirectory, place);
                save.tooltip = path;
                if (drafts.TryGetValue(place, out var draft))
                {
                    for (int i = 0; i < inputs.Count; i++) inputs[i].SetValueWithoutNotify(draft[i]);
                    UpdateTotal();
                    return;
                }
                Display(WindDistribution.Load(path, out var error));
                if (error != null) Status(T("ui.wind.load_error"), true);
            }

            void Display(WindDistribution distribution)
            {
                for (int i = 0; i < inputs.Count; i++) inputs[i].SetValueWithoutNotify(Format(distribution[i]));
                UpdateTotal();
            }

            void UpdateTotal()
            {
                if (selected == null) return;
                if (!drafts.TryGetValue(selected, out var draft))
                    drafts[selected] = draft = new string[inputs.Count];
                bool valid = true;
                decimal sum = 0;
                for (int i = 0; i < inputs.Count; i++)
                {
                    draft[i] = inputs[i].value;
                    bool ok = WindDistribution.TryPercent(draft[i], out values[i]);
                    inputs[i].EnableInClassList("ff-wind-invalid", !ok);
                    fills[i].style.width = Length.Percent(ok ? (float)values[i] : 0);
                    if (ok) sum += values[i];
                    valid &= ok;
                }
                total.text = valid ? Format(sum) + " / 100 %" : "— / 100 %";
                bool complete = valid && sum == 100;
                total.EnableInClassList("ff-wind-invalid", !complete);
                save.SetEnabled(complete);
                Status(T(valid ? "ui.wind.hint" : "ui.wind.invalid"), !valid);
            }

            void Save()
            {
                if (!AdminAvailable || Windows.View != root || selected == null || !save.enabledInHierarchy) return;
                try
                {
                    var distribution = new WindDistribution(values);
                    distribution.Save(WindDistribution.FilePath(AdminOutputDirectory, selected));
                    if (locationDebugWorld && locationDebugWorld.Wind)
                        locationDebugWorld.Wind.ApplyDistribution(selected, distribution);
                    Status(T("ui.wind.saved").Replace("{place}", names[selected]));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Status(ex.Message, true);
                }
            }

            void Status(string text, bool error = false)
            {
                status.text = text;
                status.EnableInClassList("ff-admin-error", error);
            }
        }
    }
}
