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
            Bind("level", T("Level", "Уровень"), T("1–36, no Nano rewards", "1–36, без выдачи Нано"), 1);
            Bind("speed", T("Run speed", "Скорость бега"), T("cm/s  ·  Default 800", "см/с  ·  Обычно 800"), 100);
            Bind("jump", T("Jump height", "Высота прыжка"), "", 50);
            Bind("fly", T("Flight", "Полёт"), T("Space up, Shift down", "Пробел вверх, Shift вниз"), 1);
            bool allowInvisibility = ChatCommandCatalog.Find("/invisible", language).Available('/', chatUserLevel);
            panel.EnableInClassList("ff-admin-stats--gm", allowInvisibility);
            if (allowInvisibility)
                Bind("invisible", T("Invisible to mobs", "Невидимость для Мобов"),
                    T("Other players can see you", "Другие игроки вас видят"), 1);
            else FFView.RequireClass<VisualElement>(panel, "ff-admin-stat-invisible").AddToClassList("ff-admin-hidden");
            Bind("taro", T("Taros", "Таро"), T("Add to balance", "Добавить к балансу"), 100, 1000);
            Bind("fm", T("Fusion Matter", "Материя слияния"), T("Add to balance", "Добавить к балансу"), 100, 500);
            Bind("batteryW", T("Weapon boosts", "Бусты оружия"), T("Up to 9999", "До 9999"), 100, 100);
            Bind("batteryN", T("Nano potions", "Зелья Нано"), T("Up to 9999", "До 9999"), 100, 100);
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
                bool toggle = key is "fly" or "invisible";
                int minimum = key == "level" || grant > 0 ? 1 : 0;
                int previous = int.MinValue;
                int Maximum(int value) => key switch
                {
                    "level" => 36,
                    "batteryW" or "batteryN" => 9999 - value,
                    "taro" or "fm" => AdminBalanceLimit - value,
                    _ => NetworkWorldController.MaxChatMovementValue
                };
                help.text = hint;
                apply.text = grant > 0 ? T("GIVE", "ВЫДАТЬ") : T("SET", "ЗАДАТЬ");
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
                    int.TryParse(field.value, out int amount);
                    field.value = Mathf.Clamp(amount + delta, minimum, Maximum(CurrentAdminValue(key))).ToString();
                }

                async void Apply()
                {
                    if (!apply.enabledInHierarchy || panel.ClassListContains("ff-admin-hidden")) return;
                    int value = CurrentAdminValue(key);
                    int amount = value == 0 ? 1 : 0;
                    if (!toggle && !int.TryParse(field.value, out amount)) return;
                    await execute(key, amount);
                    if (panel.panel != null && !disposed) Refresh();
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
                        current.text = on ? T("ON", "ВКЛ") : T("OFF", "ВЫКЛ");
                        apply.text = on ? T("DISABLE", "ВЫКЛЮЧИТЬ") : T("ENABLE", "ВКЛЮЧИТЬ");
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
                    bool valid = int.TryParse(field.value, out int amount) && amount >= minimum && amount <= max;
                    apply.SetEnabled(valid);
                    more.SetEnabled(amount < max && max >= minimum);
                    less.SetEnabled(amount > minimum && max >= minimum);
                    if (!valid)
                        help.text = max < minimum ? T("Balance limit reached", "Достигнут предел") :
                            T($"Enter {minimum}–{max}", $"Введите {minimum}–{max}");
                    else if (key == "jump")
                    {
                        float height = AdminJumpHeight(amount);
                        help.text = T($"cm/s  ·  about {height:0.00} m", $"см/с  ·  около {height:0.00} м");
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
