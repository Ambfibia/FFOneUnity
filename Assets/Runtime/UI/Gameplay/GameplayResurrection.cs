using System;
using FFOne.Gameplay;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    // ResurrectMode, sharedassets0.assets:1438. Use Item covers the Phoenix button in OnGUI.
    internal sealed class GameplayResurrection : IDisposable
    {
        public VisualElement View { get; }
        readonly VisualElement panel, phoenix;
        readonly Button item;
        readonly Label countdown;
        readonly string format;
        readonly string timeout;
        readonly RevivalActions actions;
        readonly Action<string> error, sound;
        int displayedSeconds = -1;
        internal int SecondsRemaining => displayedSeconds;
        bool disposed;

        public GameplayResurrection(VisualElement parent, string language, RevivalActions actions, Action<string> error, Action<string> sound)
        {
            this.actions = actions;
            this.error = error;
            this.sound = sound;
            string Copy(string key) => LocalizationCatalog.Lookup("ui.resurrect." + key, language);
            View = FFView.InstantiateClass("ui/views/GameplayPrompt", "ff-resurrection");
            panel = FFView.RequireClass<VisualElement>(View, "ff-resurrection-window");
            var title = FFView.RequireClass<Label>(panel, "ff-resurrection-title");
            title.text = FFStyle.Caption(Copy("title"));
            AutoFit(title);
            var question = FFView.RequireClass<Label>(panel, "ff-resurrection-question");
            question.text = Copy("question");
            AutoFit(question);
            format = Copy("countdown");
            timeout = LocalizationCatalog.Lookup("ui.resurrection.the_server_did_not_confirm_revival", language);
            countdown = FFView.RequireClass<Label>(panel, "ff-resurrection-countdown");
            AutoFit(countdown);
            BindChoice(panel, "ff-resurrection-go", Copy("go"), RevivalChoice.Nearest);
            phoenix = FFView.RequireClass<VisualElement>(panel, "ff-resurrection-phoenix");
            BindChoice(phoenix, "ff-resurrection-alternative", Copy("revive"), RevivalChoice.Phoenix);
            item = BindChoice(panel, "ff-resurrection-use-item", Copy("use_item"), RevivalChoice.Item);
            View.RegisterCallback<GeometryChangedEvent>(_ => {
                float height = View.resolvedStyle.height;
                if (height > 0)
                {
                    float scale = RetrobutionLayout.Scale(height);
                    panel.style.scale = new Scale(new Vector3(scale, scale, 1));
                }
            });
            actions.Failed += error;
            actions.TimedOut += OnTimeout;
            parent.Add(View);
            sound?.Invoke("open_screen");
        }

        Button BindChoice(VisualElement root, string role, string caption, RevivalChoice type)
        {
            var choice = FFView.RequireClass<Button>(root, role);
            choice.text = FFStyle.Caption(caption);
            choice.clicked += () =>
            {
                if (disposed || !panel.enabledInHierarchy || !actions.TryRequest(type, Time.unscaledTimeAsDouble)) return;
                sound?.Invoke("button");
                panel.SetEnabled(actions.CanRequest);
            };
            AutoFit(choice);
            return choice;
        }

        void OnTimeout() => error?.Invoke(timeout);

        public void Refresh(bool modal)
        {
            if (disposed) return;
            if (actions.SecondsRemaining != displayedSeconds)
            {
                displayedSeconds = actions.SecondsRemaining;
                countdown.text = format.Substitute("{seconds}", displayedSeconds.ToString());
            }
            phoenix.EnableInClassList("ff-resurrection-hidden", !actions.HasPhoenix);
            item.EnableInClassList("ff-resurrection-hidden", !actions.HasItem);
            panel.SetEnabled(actions.CanRequest && !modal);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            actions.Failed -= error;
            actions.TimedOut -= OnTimeout;
            View.RemoveFromHierarchy();
        }
    }
}
