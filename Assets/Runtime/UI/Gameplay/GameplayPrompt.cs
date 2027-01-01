using System;
using System.Threading.Tasks;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class PadQuantity
    {
        internal readonly TextField Field;
        internal readonly bool DecimalSteps;
        readonly int minimum;
        internal int Maximum { get; set; }
        int direction;
        float started, next;

        internal PadQuantity(TextField field, int minimum, int maximum, bool decimalSteps = false)
        {
            Field = field;
            DecimalSteps = decimalSteps;
            this.minimum = minimum;
            Maximum = maximum;
            field.AddToClassList("ff-pad-quantity");
            field.userData = this;
        }

        internal void Adjust(int delta)
        {
            if (Maximum < minimum) return;
            int.TryParse(Field.value, out int value);
            Field.value = Math.Clamp((long)value + delta, minimum, Maximum).ToString();
        }

        internal void Tick(float axis, float now)
        {
            int sign = axis > .4f ? 1 : axis < -.4f ? -1 : 0;
            if (sign != direction)
            {
                direction = sign;
                started = now;
                next = now + .35f;
                if (sign != 0) Adjust(sign);
                return;
            }
            if (sign == 0 || now < next) return;
            next = now + .12f;
            int step = DecimalSteps ? DecimalStep(now - started) : (now - started) switch
            {
                < .8f => 1,
                < 1.4f => 5,
                < 2f => 10,
                < 2.6f => 25,
                < 3.2f => 50,
                _ => 100
            };
            Adjust(direction * step);
        }

        static int DecimalStep(float seconds)
        {
            int step = 1;
            while (seconds-- >= 1 && step < 1000000000) step *= 10;
            return step;
        }

        internal static void BindKeypad(VisualElement keypad, TextField field, string language)
        {
            var clear = FFView.RequireClass<Button>(keypad, "vendor-clear");
            clear.text = LocalizationCatalog.Lookup("ui.inventory.popup.clear_short", language);
            clear.clicked += () => field.value = "";
            bool replace = true;
            field.RegisterValueChangedCallback(_ => replace = false);
            keypad.Query<Button>(className: "vendor-digit").ForEach(button =>
                button.clicked += () =>
                {
                    field.value = replace || field.value == "0" ? button.text : field.value + button.text;
                    replace = false;
                });
        }
    }

    /// <summary>Runtime presentation of cnSystemMessageManager's shared confirmation dialog.</summary>
    public sealed class GameplayPrompt : IDisposable
    {
        public VisualElement View { get; }
        public event Action Closed;
        bool disposed;
        bool running;
        Action cancelAction;
        public GameplayPrompt(VisualElement parent, string title, string body, bool russian, string initialValue,
            Func<string, Task> confirm, Func<Task> cancel, Action<string> error, Action<string> sound = null,
            string icon = "ui/en/gameplay/journal/messicon_warning", bool deleteMission = false, bool deleteItem = false, int quantity = 0,
            bool acknowledgementOnly = false, bool confirmOnSubmit = false)
        {
            View = FFView.InstantiateClass("ui/views/GameplayPrompt", "gameplay-prompt");
            View.EnableInClassList("gameplay-prompt--mission", deleteMission);
            View.EnableInClassList("gameplay-prompt--destructive", deleteMission || deleteItem);
            View.EnableInClassList("gameplay-prompt--input", initialValue != null);
            var panel = FFView.RequireClass<VisualElement>(View, "gameplay-prompt-panel");
            View.RegisterCallback<GeometryChangedEvent>(evt =>
                FFWidgets.LayoutPrompt(panel, evt.newRect.width, evt.newRect.height));
            FFView.RequireClass<Label>(View, "gameplay-prompt-title").text = title;
            var description = FFView.RequireClass<Label>(View, "gameplay-prompt-body");
            description.text = body;
            FFView.RequireClass<Image>(View, "gameplay-prompt-icon").image = FFWidgets.Texture(icon);
            if (deleteItem && quantity > 1)
                FFView.RequireClass<Label>(View, "gameplay-prompt-stack").text = quantity.ToString();
            var value = FFView.RequireClass<TextField>(View, "gameplay-prompt-value");
            if (initialValue != null)
            {
                value.value = initialValue;
                value.RegisterValueChangedCallback(_ =>
                {
                    description.text = body;
                    description.RemoveFromClassList("gameplay-prompt-body--error");
                });
                error = message =>
                {
                    description.text = message;
                    description.AddToClassList("gameplay-prompt-body--error");
                    value.Focus();
                };
            }
            var yes = FFView.RequireClass<Button>(View, "gameplay-prompt-confirm");
            var no = FFView.RequireClass<Button>(View, "gameplay-prompt-cancel");
            string confirmKey = deleteMission ? "ui.prompt.delete_mission" : deleteItem ? "ui.prompt.delete" : "ui.prompt.okay";
            yes.SetCopy(LocalizationCatalog.Lookup(confirmKey, russian ? "ru" : "en"));
            no.SetCopy(LocalizationCatalog.Lookup("ui.prompt.cancel", russian ? "ru" : "en"));
            View.EnableInClassList("gameplay-prompt--waiting", confirm == null);
            BindActions(parent, value, yes, no, confirm, cancel, error, sound, deleteMission);
            if (acknowledgementOnly)
            {
                no.style.display = DisplayStyle.None;
                FFWidgets.FocusWindow(View, yes);
            }
            else if (initialValue != null) value.Focus();
            else if (confirmOnSubmit)
            {
                yes.AddToClassList("ff-pad-default");
                FFWidgets.FocusWindow(View, yes);
                int opened = Time.frameCount;
                View.RegisterCallback<KeyDownEvent>(evt =>
                {
                    if (evt.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter)) return;
                    evt.StopImmediatePropagation();
                    if (opened == Time.frameCount || running || disposed || !View.enabledInHierarchy) return;
                    using var submit = NavigationSubmitEvent.GetPooled();
                    submit.target = evt.target == no ? no : yes;
                    submit.target.SendEvent(submit);
                }, TrickleDown.TrickleDown);
            }
            else FFWidgets.FocusWindow(View, no);
        }

        internal GameplayPrompt(VisualElement parent, VisualElement view, Func<string, Task> confirm,
            Action<string> error, Action<string> sound)
        {
            View = view;
            BindActions(parent, FFView.RequireClass<TextField>(view, "gameplay-prompt-value"),
                FFView.RequireClass<Button>(view, "gameplay-prompt-confirm"),
                FFView.RequireClass<Button>(view, "gameplay-prompt-cancel"), confirm, null, error, sound, false);
        }

        void BindActions(VisualElement parent, TextField value, Button yes, Button no, Func<string, Task> confirm,
            Func<Task> cancel, Action<string> error, Action<string> sound, bool deleteMission)
        {
            async Task Run(Func<Task> action)
            {
                if (running || disposed) return;
                running = true;
                yes.SetEnabled(false); no.SetEnabled(false);
                try { if (action != null) await action(); Dispose(); }
                catch (Exception failure)
                {
                    if (disposed) return;
                    running = false; error?.Invoke(failure.Message); yes.SetEnabled(true); no.SetEnabled(true);
                }
            }
            if (confirm != null)
                yes.clicked += () => _ = Run(() => { sound?.Invoke(deleteMission ? "abandon_mission" : "yes_button"); return confirm(value.value); });
            cancelAction = () => _ = Run(cancel);
            no.clicked += () => { sound?.Invoke("no_button"); cancelAction(); };
            FFWidgets.AutoFit(yes);
            FFWidgets.AutoFit(no);
            parent.Add(View);
        }
        internal PadQuantity Quantity { get; private set; }

        internal void EnableQuantityInput(int maximum, int minimum = 1)
        {
            Quantity = new PadQuantity(FFView.RequireClass<TextField>(View, "gameplay-prompt-value"), minimum, maximum);
        }

        internal void EnableTradeTaros(int maximum, string language)
        {
            var field = FFView.RequireClass<TextField>(View, "gameplay-prompt-value");
            Quantity = new PadQuantity(field, 0, maximum, decimalSteps: true);
            var keypad = FFView.InstantiateClass("ui/views/Retrobution/VendorItem", "vendor-keypad");
            View.AddToClassList("gameplay-prompt--trade");
            field.parent.Add(keypad);
            PadQuantity.BindKeypad(keypad, field, language);
        }

        public void Cancel() => cancelAction?.Invoke();
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; View.RemoveFromHierarchy(); Closed?.Invoke(); Closed = null;
        }
    }
}
