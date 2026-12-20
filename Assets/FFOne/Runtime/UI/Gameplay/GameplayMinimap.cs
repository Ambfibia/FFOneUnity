using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Tutorial;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // cnGUINanocom.InitCycleFMBar overrides the serialized 174px window before RenderMenu.
    // The tile viewport shares the tutorial's 4x4 atlas and FM-ring renderer.
    internal sealed class GameplayMinimap
    {
        internal const string Art = "ui/en/gameplay/minimap/";
        public VisualElement View { get; }
        public VisualElement Overlay { get; }
        public Label PlaceName { get; }
        internal VisualElement ObjectiveHint => objectiveBody;
        readonly TutorialFusionMeter meter;
        readonly Label clock;
        readonly VisualElement clockPanel, signal;
        int clockMode, displayedValue = -1, roundTrip = -1;
        int lastClockInput = -1;

        internal void SetRoundTrip(int milliseconds)
        {
            if (roundTrip == milliseconds) return;
            roundTrip = milliseconds;
            signal.EnableInClassList("ff-clock-slow", roundTrip >= 250);
            signal.EnableInClassList("ff-clock-fair", roundTrip is >= 125 and < 250);
        }

        internal void UpdateClockInput()
        {
            if (lastClockInput == Time.frameCount || UnityEngine.InputSystem.Keyboard.current?.f8Key.wasPressedThisFrame != true) return;
            lastClockInput = Time.frameCount;
            clockMode = (clockMode + 1) % 3;
            displayedValue = int.MinValue;
            clockPanel.style.display = clockMode == 2 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        void RefreshClock()
        {
            if (clockMode == 2) return;
            var now = DateTime.Now;
            int value = clockMode == 0 ? now.Hour * 60 + now.Minute : roundTrip;
            if (displayedValue == value) return;
            displayedValue = value;
            clock.text = clockMode == 0 ? now.ToString("HH:mm", CultureInfo.InvariantCulture)
                : value < 0 ? "-- ms" : value.ToString(CultureInfo.InvariantCulture) + " ms";
        }

        readonly VisualElement objective;
        readonly Label objectiveTitle, objectiveBody;
        string displayedTitle;
        readonly Image[] tiles = new Image[4];
        readonly int[] tileIds = new int[4];
        readonly List<TutorialMinimapLayout.Sample> samples = new(4);
        readonly Image camera, player;
        readonly VisualElement viewport;
        readonly List<Image> markers = new();
        int visibleMarkers;
        bool interior;
        Vector3 lastPosition = Vector3.positiveInfinity;
        float lastRatio;

        public GameplayMinimap(VisualElement parent, string prefix, string title)
        {
            View = FFWidgets.Group(parent, prefix + "-minimap");
            FFWidgets.Rect(View, 0, -4, 187, 183);
            clockPanel = FFView.InstantiateClass("ui/views/Retrobution/GameplayHud", "ff-minimap-clock");
            clock = FFView.RequireClass<Label>(clockPanel, "ff-clock-time");
            signal = FFView.RequireClass<VisualElement>(clockPanel, "ff-clock-signal");
            View.Add(clockPanel);
            meter = new TutorialFusionMeter(FFWidgets.Texture(Art + "fusionmeter/regular"), FFWidgets.Texture(Art + "fusionmeter/regular_right"));
            meter.name = prefix + "-fusion-matter-meter";
            var track = FFView.InstantiateClass("ui/views/Retrobution/GameplayHud", "ff-fusion-meter-track");
            meter.AddToClassList("ff-fusion-meter-fill");
            track.Add(meter);
            View.Add(track);
            FFWidgets.Image(View, prefix + "-minimap-frame", Art + "fusionmatter_us", 7, -4, 187, 183);
            viewport = FFWidgets.Group(View, prefix + "-minimap-viewport");
            FFWidgets.Rect(viewport, 26, 17, 148, 148); viewport.style.overflow = Overflow.Hidden;
            viewport.style.borderTopLeftRadius = viewport.style.borderTopRightRadius = viewport.style.borderBottomLeftRadius = viewport.style.borderBottomRightRadius = 74;
            for (int i = 0; i < tiles.Length; i++) tiles[i] = FFWidgets.Image(viewport, prefix + "-minimap-tile-" + i, null, 0, 0, 148, 148);
            Overlay = FFWidgets.Group(View, prefix + "-minimap-markers");
            FFWidgets.Rect(Overlay, 0, 0, 187, 183);
            camera = FFWidgets.Image(View, prefix + "-minimap-camera", Art + "camera", 26, 17, 148, 148);
            player = FFWidgets.Image(View, prefix + "-minimap-player", Art + "map_icon_00", 91, 82, 18, 18);
            FFWidgets.Image(View, prefix + "-minimap-line", Art + "line_minimap", 26, 17, 148, 148);
            PlaceName = FFWidgets.Label(View, prefix + "-minimap-name", title, 44, 119, 112, 26, true, 12);
            PlaceName.style.color = Color.yellow;

            objective = FFView.InstantiateClass("ui/views/Retrobution/GameplayHud", "ff-current-objective");
            objective.name = prefix + "-current-objective";
            objectiveTitle = FFView.RequireClass<Label>(objective, "ff-objective-title");
            objectiveBody = FFView.RequireClass<Label>(objective, "ff-objective-body");
            objectiveTitle.name = prefix + "-objective-title";
            objectiveBody.name = prefix + "-objective-body";
            FFWidgets.AutoFit(objectiveTitle);
            FFWidgets.AutoFit(objectiveBody);
            View.Add(objective);
            SetObjective(null, false);
        }

        public void SetObjective(GameplayMissionPresentation mission, bool visible, string progress = null)
        {
            objective.style.display = visible && mission != null ? DisplayStyle.Flex : DisplayStyle.None;
            string title = mission?.Title ?? "";
            if (displayedTitle != title)
            {
                displayedTitle = title;
                int part = title.LastIndexOf(" (", StringComparison.Ordinal);
                objectiveTitle.text = part > 0 && title.EndsWith(")", StringComparison.Ordinal)
                    ? title.Substring(0, part) + "\n" + title.Substring(part + 1)
                    : title;
            }
            objectiveBody.text = progress ?? mission?.Objective ?? "";
        }

        public static void Layout(VisualElement view, float width, float height)
        {
            if (view == null || !(width > 0 && height > 0)) return;
            float scale = RetrobutionLayout.HudScale(height);
            view.style.left = width - 187 * scale; view.style.top = -4 * scale;
            view.style.transformOrigin = new TransformOrigin(0, 0);
            view.style.scale = new Scale(new Vector3(scale, scale, 1));
        }

        static string TileAddress(int tile) => Art + "tiles/all_minimap_" + tile.ToString("00");

        public static Task PreloadTilesAsync(Vector3 position, CancellationToken cancellation)
        {
            var initial = new List<TutorialMinimapLayout.Sample>(4);
            TutorialMinimapLayout.Tiles(position, 8, initial);
            return Task.WhenAll(initial.Select(t => ContentAssets.GetAsync<Texture2D>(TileAddress(t.Tile), cancellation)));
        }

        async Task BindTileAsync(int index, int tile)
        {
            try
            {
                var texture = await ContentAssets.GetAsync<Texture2D>(TileAddress(tile));
                if (tileIds[index] == tile) tiles[index].image = texture;
            }
            catch (Exception failure)
            {
                if (tileIds[index] != tile) return;
                tileIds[index] = 0;
                Debug.LogException(failure);
            }
        }

        internal static Vector2 Project(Vector3 delta, float ratio)
        {
            return new Vector2(delta.x, -delta.z) * (148f / (32 * Mathf.Clamp(ratio, 4, 16)));
        }

        internal static (Vector2 offset, float angle, bool edge) Waypoint(Vector2 offset)
        {
            const float radius = 65;
            if (offset.sqrMagnitude <= radius * radius) return (offset, 0, false);
            return (offset.normalized * radius, Mathf.Atan2(offset.x, -offset.y) * Mathf.Rad2Deg, true);
        }

        internal void AddMarker(Vector2 offset, Texture2D texture, float angle = 0)
        {
            if (!texture) return;
            if (visibleMarkers == markers.Count)
                markers.Add(FFWidgets.Image(Overlay, "minimap-marker-" + visibleMarkers, null, 0, 0, 17, 17));
            var marker = markers[visibleMarkers++];
            marker.image = texture;
            marker.style.display = DisplayStyle.Flex;
            marker.style.left = 91.5f + offset.x;
            marker.style.top = 82.5f + offset.y;
            marker.style.rotate = new Rotate(new Angle(angle));
        }

        internal void FinishMarkers()
        {
            for (int i = visibleMarkers; i < markers.Count; i++) markers[i].style.display = DisplayStyle.None;
            visibleMarkers = 0;
        }

        readonly List<Image> groupMarkers = new();
        public void SetGroup(IReadOnlyList<(int id, string name, Vector3 position)> members, Vector3 playerPosition, float ratio)
        {
            // The atlas viewport is 148px wide, centered on the player and spans 32*ratio world units.
            float scale = 148f / (32 * Mathf.Clamp(ratio, 4, 16));
            for (int i = 0; i < members.Count; i++)
            {
                if (i == groupMarkers.Count)
                    groupMarkers.Add(FFWidgets.Image(Overlay, "minimap-group-" + i, "ui/en/world-map/markers/map_icon_17", 0, 0, 16, 16));
                var icon = groupMarkers[i];
                Vector3 offset = (members[i].position - playerPosition) * scale;
                bool visible = offset.x * offset.x + offset.z * offset.z < 74 * 74;
                icon.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (!visible) continue;
                icon.style.left = 92 + offset.x;
                icon.style.top = 83 - offset.z;
                icon.tooltip = members[i].name;
            }
            for (int i = members.Count; i < groupMarkers.Count; i++) groupMarkers[i].style.display = DisplayStyle.None;
        }

        public void Update(Vector3 position, float ratio, float fusion, float heading, float cameraHeading, float alpha = 1, bool inside = false)
        {
            RefreshClock();
            meter.SetFraction(fusion);
            player.style.rotate = new Rotate(new Angle(heading));
            camera.style.rotate = new Rotate(new Angle(cameraHeading));
            player.tintColor = new Color(1, 1, 1, alpha);
            if (interior != inside)
            {
                interior = inside;
                viewport.style.backgroundColor = inside ? Color.black : Color.clear;
                foreach (var tile in tiles) tile.style.display = DisplayStyle.None;
                lastPosition = Vector3.positiveInfinity;
            }
            if (inside || position == lastPosition && ratio == lastRatio) return;
            lastPosition = position; lastRatio = ratio;
            TutorialMinimapLayout.Tiles(position, ratio, samples);
            for (int i = 0; i < tiles.Length; i++)
            {
                var image = tiles[i];
                image.style.display = i < samples.Count ? DisplayStyle.Flex : DisplayStyle.None;
                if (i >= samples.Count) continue;
                var sample = samples[i];
                if (tileIds[i] != sample.Tile)
                {
                    tileIds[i] = sample.Tile;
                    image.image = null;
                    _ = BindTileAsync(i, sample.Tile);
                }
                FFWidgets.Rect(image, sample.Destination); image.uv = sample.Uv;
            }
        }
    }
}
