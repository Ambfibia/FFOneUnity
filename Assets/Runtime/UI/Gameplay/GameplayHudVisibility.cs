using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const float ObjectiveRadius = 30f; // 3,000 server centimetres.
        const float HudHoldSeconds = 10f;

        // Keep fading elements in layout until the last frame, including when a
        // second event reverses a fade in progress.
        sealed class HudVisibility
        {
            const float FadeSeconds = .2f;
            public float Opacity { get; private set; }
            public bool Visible => Opacity > 0;
            public bool Enabled => automatic || Visible;
            bool automatic, loginReminder;
            float remaining;

            public HudVisibility(bool shown = true)
            {
                Opacity = shown ? 1 : 0;
                automatic = !shown;
            }

            public void Configure(JToken display, string key)
            {
                bool enabled = (bool?)display?[key] ?? true;
                bool auto = enabled && (bool?)display?[key + "_auto"] == true;
                if (auto && !automatic) Reveal();
                automatic = auto;
                if (!auto) Opacity = enabled ? 1 : 0;
            }

            public void Reveal()
            {
                loginReminder = false;
                remaining = HudHoldSeconds;
            }

            public void ShowLoginReminder()
            {
                if (!automatic) return;
                // The mentor's login call may overlap all five seconds.
                loginReminder = true;
                Opacity = 1;
                remaining = 5f;
            }

            public void Reset()
            {
                loginReminder = false;
                remaining = 0;
                if (automatic) Opacity = 0;
            }

            public bool Advance(float delta, bool pinned = false, bool paused = false)
            {
                if (!automatic) return false;
                float before = Opacity;
                float fading = delta;
                if ((!paused || loginReminder) && remaining > 0)
                {
                    fading = Mathf.Max(0, delta - remaining);
                    remaining = Mathf.Max(0, remaining - delta);
                }
                bool show = remaining > 0 || pinned;
                Opacity = Mathf.MoveTowards(before, show ? 1 : 0, (show ? delta : fading) / FadeSeconds);
                return before != Opacity;
            }
        }

        readonly HudVisibility statusVisibility = new();
        readonly HudVisibility nanoVisibility = new();
        readonly HudVisibility objectiveVisibility = new();
        readonly HudVisibility chatPreview = new(false);
        int coolingNanoSlots;
        Vector3? objectiveMarker;
        string objectiveSummary;

        void ApplyHudVisibility(JToken display)
        {
            statusVisibility.Configure(display, "player_status");
            nanoVisibility.Configure(display, "nano_hud");
            objectiveVisibility.Configure(display, "objective");
            UpdateStatusVisibility();
            UpdateNanoVisibility();
            BindActiveNano(session.Snapshot);
            UpdateObjectiveVisibility();
        }

        void ResetHudVisibility()
        {
            coolingNanoSlots = 0;
            objectiveMarker = null;
            objectiveSummary = null;
            statusVisibility.Reset();
            nanoVisibility.Reset();
            objectiveVisibility.Reset();
            chatPreview.Reset();
            statusVisibility.Reveal();
            nanoVisibility.Reveal();
            UpdateStatusVisibility();
            UpdateNanoVisibility();
            RefreshChatVisibility();
        }

        internal void NanoPotionConsumed() => nanoVisibility.Reveal();

        internal void TickHudVisibility(float delta, Vector3? marker, bool dialogue)
        {
            var state = session.Snapshot;
            if (!state.IsActive) return;
            bool lowHealth = state.HealthFraction < .75f;
            bool recharging = coolingNanoSlots != 0;
            if (lowHealth) statusVisibility.Reveal();
            if (recharging) nanoVisibility.Reveal();
            if (statusVisibility.Advance(delta, paused: lowHealth)) UpdateStatusVisibility();
            if (nanoVisibility.Advance(delta, paused: recharging)) UpdateNanoVisibility();

            bool near = marker is Vector3 point &&
                (point - state.WorldPosition).sqrMagnitude <= ObjectiveRadius * ObjectiveRadius;
            if (objectiveVisibility.Advance(delta, near, dialogue)) UpdateObjectiveVisibility();
            if (chatPreview.Advance(delta)) UpdateChatPreview();
        }

        void UpdateStatusVisibility()
        {
            Hud.SetStatusVisible(statusVisibility.Visible, statusVisibility.Opacity);
            hudStatus.AttachToStatus(statusVisibility.Visible ? Hud.StatusCard : Hud.StatusEffects);
        }

        void UpdateNanoVisibility()
        {
            // Keep the models for automatic reveals. Hidden portrait cameras and
            // animations sleep in GameplayNanoRenderStage until the next fade-in.
            NanoHud.SetVisible(nanoVisibility.Enabled);
            NanoHud.SetOpacity(nanoVisibility.Opacity);
            hudStatus.SetNanoOpacity(nanoVisibility.Opacity);
        }

        void UpdateObjectiveVisibility()
        {
            minimap.SetObjective(trackedObjective, !Windows.IsOpen && objectiveVisibility.Visible,
                trackedProgress, objectiveVisibility.Opacity);
        }
    }
}
