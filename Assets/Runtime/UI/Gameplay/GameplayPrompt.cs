using System;
using System.Threading.Tasks;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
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
            View.RegisterCallback<GeometryChangedEvent>(_ => {
                float w = View.resolvedStyle.width, h = View.resolvedStyle.height;
                if (w > 0 && h > 0) FFWidgets.ScaledRect(panel, new Rect(((int)w - 600) / 2, ((int)h - 164) / 2, 600, 164),
                    Mathf.Min(RetrobutionLayout.Scale(h), w / 600f), new Vector2((int)w / 2, (int)h / 2));
            });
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
        internal void EnableQuantityInput(int maximum)
        {
            var field = FFView.RequireClass<TextField>(View, "gameplay-prompt-value");
            field.AddToClassList("ff-pad-quantity");
            field.userData = maximum;
        }

        public void Cancel() => cancelAction?.Invoke();
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; View.RemoveFromHierarchy(); Closed?.Invoke(); Closed = null;
        }
    }
}
