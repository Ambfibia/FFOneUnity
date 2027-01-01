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
        internal const float MinRatio = 4, DefaultRatio = 8, MaxRatio = 16;
        public VisualElement View { get; }
        public VisualElement Overlay { get; }
        public Label PlaceName { get; }
        internal string District { get; private set; }
        readonly VisualElement mapFace;
        bool faceVisible = true;

        internal static string WrapDistrict(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            if (string.Equals(name, "Сектор В", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Sector V", StringComparison.OrdinalIgnoreCase)) return name;
            int split = name.IndexOf(' ');
            return split > 0 && split < name.Length - 1 && split == name.LastIndexOf(' ')
                ? name.Replace(' ', '\n') : name;
        }

        internal void SetDistrict(string name)
        {
            District = name ?? "";
            PlaceName.SetCopy(LocalizedText.Transform(District, WrapDistrict));
        }

        internal void SetFaceVisible(bool visible)
        {
            if (visible == faceVisible) return;
            faceVisible = visible;
            mapFace.EnableInClassList("ui-suppressed", !visible);
            View.EnableInClassList("ff-map-collapsed", !visible);
            View.style.height = visible ? 183 : 0;
        }
        internal VisualElement ObjectiveHint => objectiveBody;
        internal float Bottom => objective.style.display.value == DisplayStyle.Flex
            ? Mathf.Max(View.worldBound.yMax, objective.worldBound.yMax) : View.worldBound.yMax;
        readonly TutorialFusionMeter meter;
        readonly Label clock;
        readonly VisualElement clockPanel, signal;
        bool clockEnabled = true, showPing;
        int displayedValue = int.MinValue, roundTrip = -1;
        int lastClockInput = -1;

        internal void SetRoundTrip(int milliseconds)
        {
            if (roundTrip == milliseconds) return;
            roundTrip = milliseconds;
            signal.EnableInClassList("ff-clock-slow", roundTrip is >= 250 and < 500);
            signal.EnableInClassList("ff-clock-fair", roundTrip is >= 125 and < 250);
            signal.EnableInClassList("ff-clock-empty", roundTrip < 0 || roundTrip >= 500);
        }

        internal void SetClockEnabled(bool enabled)
        {
            if (clockEnabled == enabled) return;
            clockEnabled = enabled;
            showPing = false;
            clockPanel.style.display = enabled ? DisplayStyle.Flex : DisplayStyle.None;
            displayedValue = int.MinValue;
            if (!faceVisible) return;
            RefreshClock();
        }

        internal bool UpdateClockInput()
        {
            if (!faceVisible || !clockEnabled || lastClockInput == Time.frameCount ||
                !GameplayInput.Pressed(GameplayAction.ToggleClock)) return false;
            lastClockInput = Time.frameCount;
            showPing = !showPing;
            displayedValue = int.MinValue;
            RefreshClock();
            return true;
        }

        void RefreshClock()
        {
            if (!clockEnabled) return;
            var now = DateTime.Now;
            int value = showPing ? roundTrip : now.Hour * 60 + now.Minute;
            if (displayedValue == value) return;
            displayedValue = value;
            clock.text = !showPing ? now.ToString("HH:mm", CultureInfo.InvariantCulture)
                : value < 0 ? "-- ms" : value.ToString(CultureInfo.InvariantCulture) + (value > 99 ? "ms" : " ms");
        }

        readonly VisualElement objective;
        readonly Label objectiveTitle, objectiveBody;
        string displayedTitle;
        readonly Image[] tiles = new Image[4];
        readonly int[] tileIds = new int[4];
        Texture2D futureMap, detailMap, districtMap;
        readonly bool tutorial;
        readonly List<TutorialMinimapLayout.Sample> samples = new(4);
        readonly Image camera, player;
        readonly VisualElement viewport;
        readonly List<Image> markers = new();
        int visibleMarkers;
        bool interior;
        Vector3 lastPosition = Vector3.positiveInfinity;
        float lastRatio;

        public GameplayMinimap(VisualElement parent, string prefix, string title, bool tutorial = false)
        {
            this.tutorial = tutorial;
            View = FFView.InstantiateRoot("ui/views/Retrobution/GameplayMinimap");
            View.name = prefix + "-minimap";
            parent.Add(View);
            mapFace = FFView.RequireClass<VisualElement>(View, "ff-minimap-face");
            clockPanel = FFView.RequireClass<VisualElement>(mapFace, "ff-minimap-clock");
            clock = FFView.RequireClass<Label>(clockPanel, "ff-clock-time");
            signal = FFView.RequireClass<VisualElement>(clockPanel, "ff-clock-signal");
            signal.AddToClassList("ff-clock-empty");
            meter = new TutorialFusionMeter(FFWidgets.Texture(Art + "fusionmeter/regular"), FFWidgets.Texture(Art + "fusionmeter/regular_right"));
            meter.name = prefix + "-fusion-matter-meter";
            var track = FFView.RequireClass<VisualElement>(mapFace, "ff-fusion-meter-track");
            meter.AddToClassList("ff-fusion-meter-fill");
            track.Add(meter);
            FFWidgets.Image(mapFace, prefix + "-minimap-frame", Art + "fusionmatter_us", 7, -4, 187, 183);
            viewport = FFWidgets.Group(mapFace, prefix + "-minimap-viewport");
            FFWidgets.Rect(viewport, 26, 17, 148, 148); viewport.style.overflow = Overflow.Hidden;
            viewport.style.borderTopLeftRadius = viewport.style.borderTopRightRadius = viewport.style.borderBottomLeftRadius = viewport.style.borderBottomRightRadius = 74;
            for (int i = 0; i < tiles.Length; i++)
            {
                var tile = FFWidgets.Image(viewport, prefix + "-minimap-tile-" + i, null, 0, 0, 148, 148);
                int index = i;
                tile.generateVisualContent += context =>
                    WorldMapArt.Minimap(context, tile, tileIds[index], futureMap, detailMap, districtMap);
                tile.style.transformOrigin = new TransformOrigin(0, 0);
                tiles[i] = tile;
            }
            Overlay = FFWidgets.Group(mapFace, prefix + "-minimap-markers");
            FFWidgets.Rect(Overlay, 0, 0, 187, 183);
            camera = FFWidgets.Image(mapFace, prefix + "-minimap-camera", Art + "camera", 26, 17, 148, 148);
            player = FFWidgets.Image(mapFace, prefix + "-minimap-player", Art + "map_icon_00", 91, 82, 18, 18);
            FFWidgets.Image(mapFace, prefix + "-minimap-line", Art + "line_minimap", 26, 17, 148, 148);
            PlaceName = FFWidgets.Label(mapFace, prefix + "-minimap-name", title, 44, 119, 112, 26, true, 12);
            SetDistrict(title);
            PlaceName.AddToClassList("ff-minimap-district");
            PlaceName.style.color = Color.yellow;

            objective = FFView.RequireClass<VisualElement>(View, "ff-current-objective");
            objective.name = prefix + "-current-objective";
            objectiveTitle = FFView.RequireClass<Label>(objective, "ff-objective-title");
            objectiveBody = FFView.RequireClass<Label>(objective, "ff-objective-body");
            objectiveTitle.name = prefix + "-objective-title";
            objectiveBody.name = prefix + "-objective-body";
            FFWidgets.AutoFit(objectiveTitle);
            FFWidgets.AutoFit(objectiveBody);
            SetObjective(null, false);
        }

        public void SetObjective(GameplayMissionPresentation mission, bool visible, string progress = null, float opacity = 1)
        {
            objective.style.opacity = opacity;
            objective.style.display = visible && mission != null ? DisplayStyle.Flex : DisplayStyle.None;
            string title = mission?.Title ?? "";
            if (displayedTitle != title)
            {
                displayedTitle = title;
                objectiveTitle.text = LocalizedText.Transform(title, text =>
                {
                    int part = text.LastIndexOf(" (", StringComparison.Ordinal);
                    return part > 0 && text.EndsWith(")", StringComparison.Ordinal)
                        ? text.Substring(0, part) + "\n" + text.Substring(part + 1) : text;
                });
            }
            objectiveBody.text = progress ?? mission?.Objective ?? "";
        }

        internal void AttachRaceHud(VisualElement timer)
        {
            // RenderMenu offsets the entire race group by the current mission text height.
            // Both elements use unscaled coordinates inside the minimap.
            void PlaceTimer(GeometryChangedEvent evt)
            {
                float height = objective.resolvedStyle.display == DisplayStyle.None ? 0 : objective.layout.height;
                timer.style.translate = new Translate(0, height > 0 ? height + 4 : 0);
            }
            timer.RegisterCallback<AttachToPanelEvent>(evt =>
            {
                if (evt.target != timer) return;
                objective.RegisterCallback<GeometryChangedEvent>(PlaceTimer);
                PlaceTimer(null);
            });
            timer.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == timer) objective.UnregisterCallback<GeometryChangedEvent>(PlaceTimer);
            });
            View.Add(timer);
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

        const string FutureAtlas = "ui/en/world-map/maps/freezone_002";

        public static Task PreloadTilesAsync(Vector3 position, CancellationToken cancellation)
        {
            var initial = new List<TutorialMinimapLayout.Sample>(4);
            TutorialMinimapLayout.Tiles(position, DefaultRatio, initial);
            var requests = initial.Select(t => ContentAssets.GetAsync<Texture2D>(TileAddress(t.Tile), cancellation));
            requests = requests.Append(ContentAssets.GetAsync<Texture2D>(WorldMapArt.Detail, cancellation));
            if (initial.Any(t => t.Tile is 15 or 16))
            {
                requests = requests.Append(ContentAssets.GetAsync<Texture2D>(FutureAtlas, cancellation));
                requests = requests.Append(ContentAssets.GetAsync<Texture2D>(WorldMapArt.TutorialArt, cancellation));
            }
            return Task.WhenAll(requests);
        }

        async Task BindTileAsync(int index, int tile)
        {
            var assets = ContentAssets.Gameplay;
            try
            {
                var texture = await assets.GetAsync<Texture2D>(TileAddress(tile));
                if (tile is 15 or 16 && !futureMap)
                    futureMap = await assets.GetAsync<Texture2D>(FutureAtlas);
                if (!detailMap) detailMap = await assets.GetAsync<Texture2D>(WorldMapArt.Detail);
                if (tutorial && !districtMap) districtMap = await assets.GetAsync<Texture2D>(WorldMapArt.TutorialArt);
                if (tileIds[index] != tile) return;
                var image = tiles[index];
                // The player may have moved while this tile was loading. Use the latest crop.
                var crop = image.uv;
                image.image = texture;
                RetrobutionMapLayout.SetUv(image, crop);
            }
            catch (OperationCanceledException) { }
            catch (Exception failure)
            {
                if (tileIds[index] != tile) return;
                tileIds[index] = 0;
                Debug.LogException(failure);
            }
        }

        internal static Vector2 Project(Vector3 delta, float ratio)
        {
            return new Vector2(delta.x, -delta.z) * (148f / (32 * Mathf.Clamp(ratio, MinRatio, MaxRatio)));
        }

        internal static (Vector2 offset, float angle, bool edge) Waypoint(Vector2 offset)
        {
            const float radius = 65;
            if (offset.sqrMagnitude <= radius * radius) return (offset, 0, false);
            return (offset.normalized * radius, Mathf.Atan2(offset.x, -offset.y) * Mathf.Rad2Deg, true);
        }

        internal static Vector2 RadarOffset(Vector3 delta, float ratio, Vector2? goal)
        {
            var offset = Waypoint(GroupOffset(Project(delta, ratio), 0)).offset;
            // A marked mob can also be the active mission target.
            if (goal is Vector2 point && (offset - point).sqrMagnitude < 17 * 17)
            {
                var side = Vector2.Perpendicular(offset.normalized) * 18;
                offset += Vector2.Dot(side, offset - point) < 0 ? -side : side;
                offset = Waypoint(offset).offset;
            }
            return offset;
        }

        readonly List<Vector2> markerOffsets = new();
        static readonly Vector2[] Neighbours =
        {
            Vector2.right, Vector2.left, Vector2.up, Vector2.down,
            new(1, 1), new(-1, 1), new(1, -1), new(-1, -1)
        };

        // A 16 px icon can share over half its width with a neighbour. The
        // player arrow is drawn separately and never displaces a moving marker.
        Vector2 PlaceMarker(Vector2 offset)
        {
            if (Crowded(offset))
            {
                foreach (var direction in Neighbours)
                {
                    var nearby = offset + direction * 7;
                    if (nearby.sqrMagnitude > 66 * 66 || Crowded(nearby)) continue;
                    offset = nearby;
                    break;
                }
            }
            markerOffsets.Add(offset);
            return offset;
        }

        bool Crowded(Vector2 point)
        {
            foreach (var other in markerOffsets)
                if ((point - other).sqrMagnitude < 6 * 6) return true;
            return false;
        }

        internal void AddMarker(Vector2 offset, Texture2D texture, float angle = 0)
        {
            if (!texture) return;
            offset = PlaceMarker(offset);
            if (visibleMarkers == markers.Count)
                markers.Add(FFWidgets.Image(Overlay, "minimap-marker-" + visibleMarkers, null, 0, 0, 17, 17));
            var marker = markers[visibleMarkers++];
            marker.image = texture;
            marker.style.display = DisplayStyle.Flex;
            marker.style.translate = new Translate(91.5f + offset.x, 82.5f + offset.y);
            marker.style.rotate = new Rotate(new Angle(angle));
        }

        internal void FinishMarkers()
        {
            player.style.opacity = Crowded(Vector2.zero) ? .55f : 1;
            markerOffsets.Clear();
            for (int i = visibleMarkers; i < markers.Count; i++) markers[i].style.display = DisplayStyle.None;
            visibleMarkers = 0;
        }

        readonly List<Image> groupMarkers = new();

        // Nearby teammates otherwise disappear underneath the 18 px player arrow.
        internal static Vector2 GroupOffset(Vector2 offset, int memberIndex)
        {
            const float separation = 17;
            if (offset.sqrMagnitude >= separation * separation) return offset;
            if (offset.sqrMagnitude > .0001f) return offset.normalized * separation;
            return (memberIndex switch { 0 => Vector2.right, 1 => Vector2.up, _ => Vector2.left }) * separation;
        }

        public void SetGroup(IReadOnlyList<(int id, string name, Vector3 position)> members, Vector3 playerPosition, float ratio)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (i == groupMarkers.Count)
                    groupMarkers.Add(FFWidgets.Image(Overlay, "minimap-group-" + i, "ui/en/world-map/markers/map_icon_17", 0, 0, 16, 16));
                var icon = groupMarkers[i];
                var projected = Project(members[i].position - playerPosition, ratio);
                var offset = PlaceMarker(Vector2.ClampMagnitude(projected, 66));
                icon.style.display = DisplayStyle.Flex;
                icon.style.translate = new Translate(92 + offset.x, 83 + offset.y);
                icon.tooltip = members[i].name;
            }
            for (int i = members.Count; i < groupMarkers.Count; i++) groupMarkers[i].style.display = DisplayStyle.None;
        }

        public void Update(Vector3 position, float ratio, float fusion, float heading, float cameraHeading, float alpha = 1, bool inside = false)
        {
            if (!faceVisible) return;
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
            TutorialMinimapLayout.Tiles(position, ratio, samples, tutorial);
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
                ApplyTileSample(image, sample);
            }
        }

        internal static void ApplyTileSample(Image image, TutorialMinimapLayout.Sample sample)
        {
            // Layout rounds left/top to logical pixels. Scroll the texture instead;
            // only a disk spanning an atlas seam needs multiple transformed pieces.
            var rect = sample.Destination;
            image.style.translate = new Translate(rect.x, rect.y);
            image.style.scale = new Scale(new Vector3(rect.width / 148, rect.height / 148, 1));
            RetrobutionMapLayout.SetUv(image, sample.Uv);
        }
    }
}
