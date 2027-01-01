using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class GameplayDistrictHud
    {
        const float CaptionDuration = 2;
        readonly VisualElement hud;
        readonly GameplayMinimap minimap;
        CharacterLocations.Location lastOverworldLocation, minimapLocation;
        string minimapLanguage;
        Label caption;
        float remaining;
        int path;

        internal GameplayDistrictHud(VisualElement hud, GameplayMinimap minimap)
        {
            this.hud = hud;
            this.minimap = minimap;
        }

        internal void Reset()
        {
            lastOverworldLocation = minimapLocation = null;
            minimapLanguage = null;
            Hide();
        }

        internal void InvalidateLanguage() => minimapLanguage = null;

        internal void Bind(GameplayUiState state, string language)
        {
            if (!state.IsActive || state.IsTutorial)
            {
                Hide();
                return;
            }

            // Inside an instance the minimap keeps the last outdoor district.
            var location = lastOverworldLocation;
            if (state.MapNumber != 0) Hide();
            else
            {
                location = CharacterLocations.ResolveWorld(state.WorldPosition);
                if (location != null)
                {
                    if (lastOverworldLocation != null && lastOverworldLocation.District != location.District)
                        Show(location, language);
                    lastOverworldLocation = location;
                }
            }

            if (location == minimapLocation && language == minimapLanguage) return;
            if (remaining > 0 && language != minimapLanguage)
                caption.text = CharacterLocations.District(lastOverworldLocation, language);
            minimapLocation = location;
            minimapLanguage = language;
            minimap.SetDistrict(CharacterLocations.District(location, language));
        }

        internal void ShowArrival(GameplayUiState state, string language)
        {
            if (!state.IsActive || state.IsTutorial || state.MapNumber != 0) return;
            var location = CharacterLocations.ResolveWorld(state.WorldPosition);
            if (location != null) Show(location, language);
        }

        void Show(CharacterLocations.Location location, string language)
        {
            if (caption == null)
            {
                caption = FFView.InstantiateRoot<Label>("ui/views/Retrobution/WorldLocationCaption");
                FFWidgets.AutoFit(caption);
                caption.RegisterValueChangedCallback(_ => FFWidgets.FitTree(caption));
                caption.RegisterCallback<GeometryChangedEvent>(_ => Tick(0));
                hud.Add(caption);
            }
            caption.text = CharacterLocations.District(location, language);
            caption.style.display = DisplayStyle.Flex;
            remaining = CaptionDuration;
            path = Random.Range(0, 4);
            Tick(0);
        }

        void Hide()
        {
            if (remaining <= 0) return;
            remaining = 0;
            caption.style.display = DisplayStyle.None;
        }

        internal void Tick(float delta)
        {
            if (remaining <= 0) return;
            if (delta >= remaining)
            {
                Hide();
                return;
            }
            remaining -= delta;
            float width = hud.resolvedStyle.width, height = hud.resolvedStyle.height;
            if (!(width > 0 && height > 0)) return;
            var rect = caption.layout;
            if (!(rect.width > 0)) return;
            // cnDisplayMapName scales BigFont16 around the center of its 40 px label.
            float scale = Mathf.Min(RetrobutionLayout.Scale(height), width / rect.width);
            caption.style.scale = new Scale(new Vector3(scale, scale, 1));

            // The curved paths slow down halfway through the flight and bring the
            // wave back as the title leaves the screen.
            float t = 1 - remaining / CaptionDuration;
            t += .1f * Mathf.Sin(2 * Mathf.PI * t);
            float travel = t - .5f + .15f * Mathf.Sin(2 * Mathf.PI * t);
            float wave = .1f * Mathf.Sin(6 * Mathf.PI * t) * Mathf.Abs(Mathf.Cos(Mathf.PI * t));
            if ((path & 1) != 0) travel = -travel;
            // Vertical paths cover different distances on either side of the upper pause.
            float verticalSpan = travel < 0 ? rect.y : height - rect.y;
            caption.style.translate = path < 2
                ? new Translate(width * travel, height * wave)
                : new Translate(width * wave, 2 * travel * verticalSpan);
            caption.style.opacity = Mathf.Clamp01(2 * (1 - t));
        }
    }
}
