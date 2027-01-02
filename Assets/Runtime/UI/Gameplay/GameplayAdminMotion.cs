using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        Action BindAdminMotion(VisualElement panel, Action<string, bool> status)
        {
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(panel, "ff-motion-" + role);
            string Text(string key) => T("ui.motion." + key);
            Button ButtonFor(string key, Action action)
            {
                var button = Find<Button>(key);
                button.text = Text(key);
                button.clicked += () =>
                {
                    if (!AdminAvailable || Windows.Current != GameplayWindow.Admin) return;
                    playSound?.Invoke("button");
                    action();
                };
                return button;
            }

            var catalog = AdminCatalog(false, "", 10);
            var options = catalog.Select(item => $"#{item.ItemId}  {item.Name}").ToList();
            var select = Find<DropdownField>("select");
            var source = Find<DropdownField>("source");
            select.choices = options;
            source.choices = new List<string>(options);
            int equipped = session.Snapshot.Equipment[ProtocolVehicle.EquipmentSlot].ItemId;
            int index = Mathf.Max(0, catalog.FindIndex(item => item.ItemId == equipped));
            select.SetValueWithoutNotify(options[index]);
            source.SetValueWithoutNotify(options[(index + 1) % options.Count]);
            var rows = Find<ScrollView>("rows");
            var tooltip = Find<Label>("tooltip");
            rows.verticalScroller.valueChanged += _ => HideTooltip();
            rows.RegisterCallback<PointerDownEvent>(_ => HideTooltip(), TrickleDown.TrickleDown);
            var chart = Find<VisualElement>("graph");
            var summary = Find<Label>("summary");
            var walkHint = Find<Label>("walk-hint");
            var vehicleOptions = Find<VisualElement>("vehicle-options");
            Find<Label>("graph-title").text = Text("graph");
            Find<Label>("from").text = Text("from");
            walkHint.text = Text("walk_hint");
            string filePath = Path.Combine(AdminOutputDirectory, "VehicleSettings.txt");
            var draft = MotionProfiles.Load();
            bool walking = false;
            var refresh = new List<Action<TextField>>();
            // Rate and duration edit the same band. Correcting or resetting
            // either representation must clear the error on its counterpart.
            var invalid = new Dictionary<MotionField, TextField>();
            var points = new List<Vector2>();
            Button vehicles = null, onFoot = null, copy = null, save = null, export = null;
            vehicles = ButtonFor("vehicles", () => Show(false));
            onFoot = ButtonFor("walking", () => Show(true));
            copy = ButtonFor("copy", Copy);
            save = ButtonFor("save", () => Persist("saved"));
            export = ButtonFor("export", () => Persist("exported"));
            var import = ButtonFor("import", () => Persist("loaded"));
            import.tooltip = export.tooltip = filePath;
            source.RegisterValueChangedCallback(_ => copy.SetEnabled(source.index != select.index));
            select.RegisterValueChangedCallback(_ => Show(false));
            chart.generateVisualContent += context => DrawAcceleration(context.painter2D, chart.contentRect, points);
            Show(false);
            return () =>
            {
                HideTooltip();
                Hint();
            };

            GameplayItemPresentation Item() => catalog[select.index];
            MotionProfile Profile() => draft.For(walking ? 0 : Item().ItemId);
            float Maximum() => Profile().Get(MotionField.TopSpeed, Item().VehicleSpeed);
            float Default(MotionField field) => MotionProfile.Default(field,
                field == MotionField.DownhillBonusClasses ? Maximum() : Item().VehicleSpeed, locationDebugWorld ? locationDebugWorld.Preferences : null);
            string Format(float value, string format = "0.0") => value == -1 ? "-1" :
                value.ToString(format, CultureInfo.InvariantCulture).Replace('.', language == "ru" ? ',' : '.');

            void Hint() => status(Text(invalid.Count == 0 ? "hint" : "invalid"), invalid.Count != 0);

            void HideTooltip() => tooltip.AddToClassList("ff-admin-hidden");

            void ShowTooltip(string help, IPointerEvent pointer)
            {
                if (pointer.pressedButtons != 0) return;
                var point = panel.WorldToLocal(pointer.position);
                tooltip.text = help;
                tooltip.style.left = point.x;
                tooltip.style.top = point.y;
                tooltip.EnableInClassList("ff-motion-tooltip-above", point.y > panel.contentRect.center.y);
                tooltip.RemoveFromClassList("ff-admin-hidden");
            }

            void Show(bool foot)
            {
                HideTooltip();
                invalid.Clear();
                copy.SetEnabled(source.index != select.index);
                if (foot == walking && refresh.Count > 0)
                {
                    Update();
                    return;
                }
                walking = foot;
                vehicles.EnableInClassList("ff-admin-current", !foot);
                onFoot.EnableInClassList("ff-admin-current", foot);
                vehicleOptions.EnableInClassList("ff-admin-hidden", foot);
                walkHint.EnableInClassList("ff-admin-hidden", !foot);
                refresh.Clear();
                rows.Clear();
                rows.scrollOffset = Vector2.zero;
                if (foot)
                {
                    Row(MotionField.WalkUphill, "walk_uphill");
                    Row(MotionField.WalkUphillAngle, "walk_uphill_angle");
                    Row(MotionField.WalkDownhill, "walk_downhill");
                    Row(MotionField.WalkDownhillAngle, "walk_downhill_angle");
                }
                else
                {
                    Row(MotionField.VehicleType, "vehicle_type");
                    Row(MotionField.VehicleClass, "vehicle_class");
                    Row(MotionField.TopSpeed, "top_speed");
                    Row(MotionField.UphillPenalty, "uphill_penalty");
                    Row(MotionField.DownhillBonusClasses, "downhill_bonus");
                    Row(MotionField.JumpPenalty, "jump_penalty");
                    Row(MotionField.RunBonus, "run_bonus");
                    Row(MotionField.Rate0, "rate");
                    Row(MotionField.Rate500, "rate");
                    Row(MotionField.Rate1000, "rate");
                    Row(MotionField.Rate1500, "rate");
                    Row(MotionField.Rate1500, "seconds");
                    Row(MotionField.Brake, "brake");
                    Row(MotionField.TurnLossPercent, "turn_loss");
                    Row(MotionField.FallAcceleration, "fall_acceleration");
                    Row(MotionField.AirSteering, "air_steering", true);
                    Row(MotionField.CanJump, "can_jump", true);
                    Row(MotionField.InstantTurn, "instant_turn", true);
                    Row(MotionField.Roughness, "roughness");
                    Row(MotionField.SlopeAngle, "slope_angle");
                    Row(MotionField.Drift, "drift");
                    Row(MotionField.Resistance, "resistance");
                    Row(MotionField.CollisionReaction, "collision_reaction");
                    Row(MotionField.CollisionPenalty, "collision_penalty");
                    Row(MotionField.PostCollisionDuration, "post_collision_duration");
                    Row(MotionField.PostCollisionPenalty, "post_collision_penalty");
                    Row(MotionField.AirActivation, "air_activation", true);
                }
                Update();
            }

            void Row(MotionField field, string key, bool checkbox = false)
            {
                var row = FFView.InstantiateClass("ui/views/Retrobution/AdminMotionRow", "ff-motion-row");
                string help = Text("help_" + key);
                row.RegisterCallback<PointerEnterEvent>(e => ShowTooltip(help, e));
                row.RegisterCallback<PointerMoveEvent>(e => ShowTooltip(help, e), TrickleDown.TrickleDown);
                row.RegisterCallback<PointerLeaveEvent>(_ => HideTooltip());
                var label = FFView.RequireClass<Label>(row, "ff-motion-label");
                var number = FFView.RequireClass<TextField>(row, "ff-motion-number");
                var toggle = FFView.RequireClass<Toggle>(row, "ff-motion-check");
                var dropdown = FFView.RequireClass<DropdownField>(row, "ff-motion-option");
                var reset = FFView.RequireClass<Button>(row, "ff-motion-reset");
                int ordinal = refresh.Count + 1;
                reset.text = Text("reset");
                reset.clicked += () =>
                {
                    Profile().Reset(field);
                    invalid.Remove(field);
                    Update();
                };
                toggle.EnableInClassList("ff-admin-hidden", !checkbox);
                bool choice = field is MotionField.VehicleType or MotionField.VehicleClass or MotionField.CollisionReaction;
                number.EnableInClassList("ff-admin-hidden", checkbox || choice);
                if (choice)
                {
                    var (role, keys) = field switch
                    {
                        MotionField.VehicleType => ("type", new[] { "type_board", "type_scooter", "type_glider", "type_car" }),
                        MotionField.VehicleClass => ("class", new[] { "class_normal", "class_racing", "class_offroad", "class_road", "class_turbo" }),
                        _ => ("reaction", new[] { "collision_stop", "collision_dismount", "collision_reflect", "collision_reflect_turn" })
                    };
                    dropdown.AddToClassList("ff-motion-" + role);
                    dropdown.choices = keys.Select(Text).ToList();
                    dropdown.RegisterValueChangedCallback(_ =>
                    {
                        Profile().Set(field, dropdown.index);
                        Update();
                    });
                }
                else dropdown.RemoveFromHierarchy();
                toggle.RegisterValueChangedCallback(change =>
                {
                    Profile().Set(field, change.newValue ? 1 : 0);
                    Update();
                });
                number.RegisterValueChangedCallback(change =>
                {
                    if (!number.enabledSelf) return;
                    bool valid = float.TryParse(change.newValue.Replace(',', '.'), NumberStyles.AllowDecimalPoint |
                        NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value);
                    if (valid) value = Mathf.Round(value * 10) / 10;
                    if (key == "seconds" && value != -1)
                    {
                        valid &= value > 0;
                        if (valid) value = MotionProfile.LastBandSpan(Maximum()) / value;
                    }
                    if (valid && MotionProfile.Valid(field, value))
                    {
                        Profile().Set(field, value);
                        invalid.Remove(field);
                    }
                    else invalid[field] = number;
                    Update(number);
                });
                number.RegisterCallback<FocusOutEvent>(_ =>
                {
                    if (!invalid.ContainsKey(field)) Update();
                });
                refresh.Add(editing =>
                {
                    var profile = Profile();
                    float value = profile.Get(field, Default(field));
                    string caption = Text(key);
                    if (field == MotionField.CollisionPenalty)
                    {
                        bool active = profile.CollisionReaction is VehicleCollisionReaction.Reflect or VehicleCollisionReaction.ReflectAndTurn;
                        number.SetEnabled(active);
                        reset.SetEnabled(active);
                        if (!active) invalid.Remove(field);
                    }
                    if (field >= MotionField.Rate0 && field <= MotionField.Rate1500)
                    {
                        int start = (field - MotionField.Rate0) * 500;
                        float maximum = Maximum();
                        bool active = maximum > start;
                        number.SetEnabled(active);
                        if (!active)
                        {
                            value = -1;
                            invalid.Remove(field);
                        }
                        else if (key == "seconds" && value > 0)
                            value = MotionProfile.LastBandSpan(maximum) / value;
                        float end = active ? Mathf.Min(start + 500, maximum) : start + 500;
                        caption = caption.Replace("{from}", start.ToString()).Replace("{to}", Format(end, "0.#"));
                    }
                    label.text = ordinal + ". " + caption;
                    bool error = invalid.TryGetValue(field, out var input) && input == number;
                    if (choice)
                    {
                        int selected = field switch
                        {
                            MotionField.VehicleType => (int)profile.VehicleType,
                            MotionField.VehicleClass => (int)profile.Class,
                            _ => (int)profile.CollisionReaction
                        };
                        dropdown.SetValueWithoutNotify(dropdown.choices[selected]);
                    }
                    else if (checkbox)
                        toggle.SetValueWithoutNotify(profile.Get(field, field == MotionField.InstantTurn ? 0 : 1) > 0);
                    else if (number != editing && !error)
                        number.SetValueWithoutNotify(Format(value));
                    row.EnableInClassList("ff-motion-invalid", error);
                });
                rows.Add(row);
            }

            void Update(TextField editing = null)
            {
                foreach (var update in refresh) update(editing);
                // Switching rows while typing an invalid number would silently
                // save the last valid prefix (e.g. 10 from a drift of 101).
                bool valid = invalid.Count == 0;
                select.SetEnabled(valid);
                vehicles.SetEnabled(valid);
                onFoot.SetEnabled(valid);
                save.SetEnabled(valid);
                export.SetEnabled(valid);
                Hint();
                if (walking) return;
                float maximum = Maximum();
                points.Clear();
                points.Add(Vector2.zero);
                float elapsed = 0;
                for (int band = 0; band * 500 < maximum; band++)
                {
                    float speed = Mathf.Min(maximum, (band + 1) * 500);
                    elapsed += (speed - band * 500) / Profile().BandRate(band, maximum);
                    points.Add(new Vector2(elapsed, speed));
                }
                summary.text = Text("duration").Replace("{speed}", Format(maximum, "0.#"))
                    .Replace("{time}", Format(elapsed));
                chart.MarkDirtyRepaint();
            }

            void Copy()
            {
                if (walking || source.index < 0 || source.index == select.index) return;
                var donor = catalog[source.index];
                var profile = draft.For(donor.ItemId);
                Profile().CopyFrom(profile);
                Profile().Set(MotionField.VehicleType, (int)profile.VehicleType);
                Profile().Set(MotionField.TopSpeed, profile.Get(MotionField.TopSpeed, donor.VehicleSpeed));
                invalid.Clear();
                Update();
            }

            void Persist(string operation)
            {
                try
                {
                    if (operation == "loaded")
                    {
                        draft = MotionProfiles.Import(filePath, catalog.Select(item => item.ItemId));
                        Show(walking);
                    }
                    else if (invalid.Count != 0) return;
                    else if (operation == "exported")
                        draft.Export(filePath);
                    else
                    {
                        draft.Save();
                        // Further edits stay in the window until the next Save.
                        if (locationDebugWorld) locationDebugWorld.ApplyMotionProfiles(MotionProfiles.Load());
                    }
                    status(Text(operation) + (operation == "exported" ? filePath : ""), false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                    or Newtonsoft.Json.JsonException or OverflowException or PlayerPrefsException)
                {
                    Debug.LogWarning("Motion settings: " + error.Message);
                    status(Text("failed"), true);
                }
            }
        }

        static void DrawAcceleration(Painter2D painter, Rect rect, List<Vector2> points)
        {
            if (points.Count < 2 || rect.width <= 0 || rect.height <= 0) return;
            Vector2 limit = points[points.Count - 1];
            Vector2 Plot(Vector2 point) => new(rect.xMin + rect.width * point.x / limit.x,
                rect.yMax - rect.height * point.y / limit.y);
            painter.lineWidth = 1;
            painter.strokeColor = new Color(.15f, .4f, .5f);
            painter.BeginPath();
            foreach (var point in points)
            {
                Vector2 pos = Plot(point);
                painter.MoveTo(new Vector2(rect.xMin, pos.y));
                painter.LineTo(pos);
                painter.LineTo(new Vector2(pos.x, rect.yMax));
            }
            painter.Stroke();
            painter.strokeColor = Color.cyan;
            painter.lineWidth = 2;
            painter.BeginPath();
            painter.MoveTo(Plot(points[0]));
            for (int i = 1; i < points.Count; i++) painter.LineTo(Plot(points[i]));
            painter.Stroke();
        }
    }
}
