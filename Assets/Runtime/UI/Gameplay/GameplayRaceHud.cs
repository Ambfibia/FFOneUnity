using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string RaceHudView = "ui/views/Retrobution/GameplayHud";
        VisualElement raceHud;
        Label raceCount, raceClockPrefix, raceClock, raceLimitLabel, raceCountdown;
        Image racePodImage;
        float lastPickup;
        bool raceCountdownStarted;

        void BuildRaceHud()
        {
            raceHud = FFView.InstantiateClass(RaceHudView, "ff-race-hud");
            racePodImage = FFView.RequireClass<Image>(raceHud, "ff-race-hud-pod");
            raceCount = FFView.RequireClass<Label>(raceHud, "ff-race-hud-count");
            raceClockPrefix = FFView.RequireClass<Label>(raceHud, "ff-race-clock-prefix");
            FFWidgets.AutoFit(raceClockPrefix);
            raceClock = FFView.RequireClass<Label>(raceHud, "ff-race-hud-clock");
            raceLimitLabel = FFView.RequireClass<Label>(raceHud, "ff-race-hud-limit");
            minimap.AttachRaceHud(raceHud);

            // The large digits pivot around the viewport, independently of the NanoCom drawer.
            raceCountdown = (Label)FFView.InstantiateClass(RaceHudView, "ff-race-countdown");
            raceCountdown.style.display = DisplayStyle.None;
            layers.Add(raceCountdown, UiLayer.Hud);
            raceCountdownStarted = false;
            lastPickup = float.NegativeInfinity;
        }

        void ClearRaceHud()
        {
            raceHud?.RemoveFromHierarchy();
            raceCountdown?.RemoveFromHierarchy();
            raceHud = null;
            racePodImage = null;
            raceCount = raceClockPrefix = raceClock = raceLimitLabel = raceCountdown = null;
        }

        internal static float RacePodOffset(float age)
        {
            // NewRingEvent restarts a one-second bounce. The phase accelerates as the amplitude fades.
            float remaining = Mathf.Clamp01(1 - age);
            float u = 2 - remaining;
            return Mathf.Abs(Mathf.Sin(Mathf.PI / 2 + Mathf.PI * u * u * u)) * remaining * 40;
        }

        internal static (int digit, float scale, float opacity) RaceCountdownFrame(float remaining)
        {
            if (remaining <= 0 || remaining >= 11) return (-1, 1, 0);
            int digit = Mathf.FloorToInt(remaining);
            float phase = Mathf.Min(.5f, remaining - digit);
            return (digit, 1.5f - phase, 2 * phase);
        }

        void UpdateRaceHud(float elapsed)
        {
            string Copy(string key) => LocalizationCatalog.Lookup("ui.race.hud." + key, language);
            int ticks = (int)(Mathf.Min(elapsed, raceLimit) * 100);
            raceHud.style.display = nanoComSlide == null ? DisplayStyle.Flex : DisplayStyle.None;
            raceCount.text = Copy("pods").Substitute("{pods}", racePods.ToString("000"));
            string time = $"{ticks / 6000:00}:{ticks / 100 % 60:00}:{ticks % 100:00}";
            raceHud.EnableInClassList("ff-race-hud--ru", language == "ru");
            raceClockPrefix.text = Copy("time").Substitute("{time}", "").TrimEnd();
            raceClock.text = time;
            raceLimitLabel.text = Copy("limit").Substitute("{time}", $"{raceLimit / 60:00}:{raceLimit % 60:00}");
            racePodImage.style.translate = new Translate(0, RacePodOffset(Time.unscaledTime - lastPickup));

            var frame = RaceCountdownFrame(raceLimit - elapsed);
            if (frame.digit < 0)
            {
                raceCountdown.style.display = DisplayStyle.None;
                return;
            }
            if (!raceCountdownStarted)
            {
                raceCountdownStarted = true;
                playSound?.Invoke("timer_race");
            }
            raceCountdown.style.display = DisplayStyle.Flex;
            raceCountdown.text = frame.digit.ToString();
            float scale = RetrobutionLayout.Scale(parent.resolvedStyle.height) * frame.scale;
            raceCountdown.style.scale = new Scale(new Vector3(scale, scale, 1));
            raceCountdown.style.opacity = frame.opacity;
        }
    }
}
