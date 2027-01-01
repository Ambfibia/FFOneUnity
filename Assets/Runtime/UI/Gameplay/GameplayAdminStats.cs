using System;
using System.Threading.Tasks;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        Action BindAdminStats(VisualElement panel, Func<string, int, Task> execute)
        {
            Action refresh = null;
            Bind("level", T("ui.admin_stats.level"), T("ui.admin_stats.1_36_no_nano_rewards"), 1);
            Bind("speed", T("ui.admin_stats.run_speed"), T("ui.admin_stats.cm_s_default_800"), 100);
            Bind("jump", T("ui.admin_stats.jump_height"), "", 50);
            Bind("fly", T("ui.admin_stats.flight"), T("ui.admin_stats.space_up_shift_down"), 1);
            Bind("noclip", T("ui.admin_stats.noclip"), T("ui.admin_stats.noclip_hint"), 1);
            bool allowInvisibility = ChatCommandCatalog.Find("/invisible", language).Available('/', chatUserLevel);
            panel.EnableInClassList("ff-admin-stats--gm", allowInvisibility);
            if (allowInvisibility)
                Bind("invisible", T("ui.admin_stats.invisible_to_mobs"),
                    T("ui.admin_stats.other_players_can_see_you"), 1);
            else FFView.RequireClass<VisualElement>(panel, "ff-admin-stat-invisible").AddToClassList("ff-admin-hidden");
            Bind("taro", T("ui.admin_stats.taros"), T("ui.admin_stats.add_to_balance"), 100, 1000);
            Bind("fm", T("ui.admin_stats.fusion_matter"), T("ui.admin_stats.add_to_balance"), 100, 500);
            Bind("batteryW", T("ui.admin_stats.weapon_boosts"), T("ui.admin_stats.up_to_9999"), 100, 100);
            Bind("batteryN", T("ui.admin_stats.nano_potions"), T("ui.admin_stats.up_to_9999"), 100, 100);
            panel.RegisterCallback<AttachToPanelEvent>(_ => session.ContentChanged += OnChange);
            panel.RegisterCallback<DetachFromPanelEvent>(_ => session.ContentChanged -= OnChange);
            return refresh;

            void OnChange(GameplayUiState state)
            {
                if (!panel.ClassListContains("ff-admin-hidden")) refresh();
            }

            void Bind(string key, string title, string hint, int step, int grant = 0)
            {
                var row = FFView.RequireClass<VisualElement>(panel, "ff-admin-stat-" + key);
                TElement Find<TElement>(string role) where TElement : VisualElement =>
                    FFView.RequireClass<TElement>(row, "ff-admin-stat-" + role);
                Find<Label>("name").text = title;
                var help = Find<Label>("hint");
                var current = Find<Label>("current");
                var apply = Find<Button>("apply");
                var field = Find<TextField>("value");
                var less = Find<Button>("less");
                var more = Find<Button>("more");
                bool toggle = key is "fly" or "noclip" or "invisible";
                int minimum = key == "level" || grant > 0 ? 1 : 0;
                var amountInput = toggle ? null : new PadQuantity(field, minimum, minimum);
                int previous = int.MinValue;
                int Maximum(int value) => key switch
                {
                    "level" => 36,
                    "batteryW" or "batteryN" => 9999 - value,
                    "taro" or "fm" => AdminBalanceLimit - value,
                    _ => NetworkWorldController.MaxChatMovementValue
                };
                help.text = hint;
                apply.text = grant > 0 ? T("ui.admin_stats.give") : T("ui.admin_stats.set");
                less.clicked += () => Step(-step);
                more.clicked += () => Step(step);
                field.RegisterValueChangedCallback(_ => Validate());
                field.RegisterCallback<KeyDownEvent>(e =>
                {
                    if (e.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter)) return;
                    e.StopPropagation();
                    Apply();
                });
                apply.clicked += Apply;
                refresh += Refresh;

                void Step(int delta)
                {
                    amountInput?.Adjust(delta);
                }

                async void Apply()
                {
                    if (!apply.enabledInHierarchy || panel.ClassListContains("ff-admin-hidden")) return;
                    int value = CurrentAdminValue(key);
                    int amount = value == 0 ? 1 : 0;
                    if (!toggle && !int.TryParse(field.value, out amount)) return;
                    await execute(key, amount);
                    if (panel.panel != null && !disposed) refresh();
                }

                void Refresh()
                {
                    int value = CurrentAdminValue(key);
                    if (value == previous) return;
                    previous = value;
                    row.SetEnabled(value >= 0);
                    if (value < 0) { current.text = "—"; return; }
                    if (toggle)
                    {
                        bool on = value != 0;
                        current.text = on ? T("ui.admin_stats.on") : T("ui.admin_stats.off");
                        apply.text = on ? T("ui.admin_stats.disable") : T("ui.admin_stats.enable");
                        apply.EnableInClassList("ff-admin-current", on);
                        return;
                    }
                    current.text = value.ToString();
                    if (grant == 0 || string.IsNullOrEmpty(field.value))
                        field.SetValueWithoutNotify((grant == 0 ? value : grant).ToString());
                    Validate();
                }

                void Validate()
                {
                    int max = Maximum(CurrentAdminValue(key));
                    if (amountInput != null) amountInput.Maximum = max;
                    bool valid = int.TryParse(field.value, out int amount) && amount >= minimum && amount <= max;
                    apply.SetEnabled(valid);
                    more.SetEnabled(amount < max && max >= minimum);
                    less.SetEnabled(amount > minimum && max >= minimum);
                    if (!valid)
                        help.text = max < minimum ? T("ui.admin_stats.balance_limit_reached") :
                            T("ui.admin_stats.enter_minimum_max").Substitute("{minimum}", minimum.ToString()).Substitute("{max}", max.ToString());
                    else if (key == "jump")
                    {
                        float height = AdminJumpHeight(amount);
                        help.text = T("ui.admin_stats.cm_s_about_height_m").Substitute("{height}", height.ToString("0.00"));
                    }
                    else help.text = hint;
                    help.EnableInClassList("ff-admin-invalid", !valid);
                }
            }
        }

        // Preview a jump from level ground at the motor's 60 Hz step, before buffs and collisions.
        internal static float AdminJumpHeight(int speed)
        {
            const float dt = 1f / 60;
            float velocity = speed * .01f;
            float height = 0;
            while (velocity > 0)
            {
                height += velocity * dt;
                velocity = NativePlayerMotor.AdvanceJump(velocity, dt);
            }
            return height;
        }
    }
}
