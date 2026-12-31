using System;
using System.Collections.Generic;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    /// <summary>Primary WorldMapMode UV and draw geometry; original map units are world metres.</summary>
    public static class RetrobutionMapLayout
    {
        public const int Unavailable = -1, Future = 0, Dark = 1, Tutorial = 2, Overworld = 3;
        static readonly float[] Zoom = { 1f, .5f, .25f, 950f / 8192f };
        public static readonly Rect Viewport = new Rect(20, 14, 950, 624);
        // WorldMapMode.ClickRect is relative to the window. Pointer events are relative to the viewport.
        internal static readonly Rect ClickArea = new Rect(70 - Viewport.x, 60 - Viewport.y, 870, 540);

        public static int Zone(int mapNumber, Vector3 position, bool episode = false)
        {
            if ((mapNumber != 0 && !episode) || !float.IsFinite(position.x) || !float.IsFinite(position.z)) return Unavailable;
            var point = new Vector2(position.x, position.z);
            if (new Rect(5632, 0, 2048, 2560).Contains(point)) return Future;
            if (new Rect(1024, 5120, 2560, 2048).Contains(point)) return Dark;
            return Overworld;
        }

        public static Rect Bounds(int zone)
        {
            Rect world = zone switch {
                // Leave room for the ship and the western towers at both zoom levels.
                Future => new Rect(5312, 0, 2368, 2560),
                Tutorial => Rect.MinMaxRect(4608, WorldMapArt.District.yMin, 7680, 2560),
                Dark => new Rect(1024, 5120, 2560, 2048),
                _ => new Rect(0, 0, 8192, 8192)
            };
            return new Rect(world.x / 8192, world.y / 8192, world.width / 8192, world.height / 8192);
        }

        internal static int MinStep(int zone) => zone == Overworld ? 0 : 2;
        internal static int MaxStep => Zoom.Length - 1;
        public static int InitialStep(int zone) => zone == Tutorial ? MaxStep : MinStep(zone);

        public static Rect Camera(int zone, int step, Vector2 center)
        {
            if (step < 0 || step > 3) throw new ArgumentOutOfRangeException(nameof(step));
            float width = Mathf.Min(Zoom[step], Bounds(zone).width);
            float height = step == 0 ? 1 : width * .6568421f;
            return Clamp(zone, new Rect(center.x - width / 2, center.y - height / 2, width, height));
        }

        public static Rect Clamp(int zone, Rect uv)
        {
            Rect bounds = Bounds(zone);
            uv.x = Mathf.Clamp(uv.x, bounds.xMin, Mathf.Max(bounds.xMin, bounds.xMax - uv.width));
            uv.y = Mathf.Clamp(uv.y, bounds.yMin, Mathf.Max(bounds.yMin, bounds.yMax - uv.height));
            return uv;
        }

        public static Rect DrawRect(int zone, int step, float textureWidth, float textureHeight)
        {
            var result = new Rect(0, 0, Viewport.width, Viewport.height);
            if (zone != Overworld || step != 0 || textureWidth <= 0 || textureHeight <= 0) return result;
            // Source DoWindow intentionally distributes unused space asymmetrically.
            if (textureWidth / result.width > textureHeight / result.height)
            {
                float gap = result.height - textureHeight * result.width / textureWidth;
                result.y += gap / 3; result.height -= gap * 2 / 3;
            }
            else
            {
                float gap = result.width - textureWidth * result.height / textureHeight;
                result.x += gap / 3; result.width -= gap * 2 / 3;
            }
            return result;
        }

        public static Vector2 Marker(Vector3 position, Rect uv, Rect draw) => new Vector2(
            draw.x + (position.x / 8192 - uv.x) / uv.width * draw.width - 8,
            draw.y + draw.height - (position.z / 8192 - uv.y) / uv.height * draw.height - 8);

        internal static bool TryMapPoint(Vector2 point, Rect draw, Rect target, out Vector2 normalized)
        {
            normalized = default;
            if (!ClickArea.Contains(point) || !draw.Contains(point)) return false;
            var cursor = Rect.PointToNormalized(draw, point);
            normalized = Rect.NormalizedToPoint(target, new Vector2(cursor.x, 1 - cursor.y));
            return true;
        }

        internal static Vector2 ClampCursor(Vector2 point, Rect draw)
        {
            // Stay inside both rectangles after pixel snapping, including on the letterboxed overview.
            return new Vector2(
                Mathf.Clamp(point.x, Mathf.Max(ClickArea.xMin, draw.xMin) + 1, Mathf.Min(ClickArea.xMax, draw.xMax) - 1),
                Mathf.Clamp(point.y, Mathf.Max(ClickArea.yMin, draw.yMin) + 1, Mathf.Min(ClickArea.yMax, draw.yMax) - 1));
        }

        internal static void SetUv(Image image, Rect uv)
        {
            if (image.uv == uv) return;
            // Unity 6.6 Image.uv notifies bindings but leaves the previous mesh intact.
            image.uv = uv;
            image.MarkDirtyRepaint();
        }

        internal static Rect Advance(Rect current, Rect target, float seconds)
        {
            // DoWindow approaches the target by 20% per redraw. Keep that response at 60 Hz.
            float amount = 1 - Mathf.Pow(.8f, 60 * seconds);
            return new Rect(Vector2.Lerp(current.position, target.position, amount),
                Vector2.Lerp(current.size, target.size, amount));
        }
    }

    public sealed partial class GameplayUiController
    {
        const string MapRolePrefix = "ff-world-map-";
        const string MapHiddenClass = MapRolePrefix + "hidden";
        const string MapSelectedClass = MapRolePrefix + "selected";
        VisualElement mapRoot;
        Image mapImage, mapPlayer, mapHoverIcon;
        Label mapLocation;
        VisualElement mapZoomBar, mapScan, mapTooltip;
        readonly Dictionary<string, Button> mapButtons = new();
        readonly Dictionary<string, Image> mapArtwork = new();
        readonly VisualElement[] mapZoomHighlights = new VisualElement[3];
        Rect mapTarget, mapUv;
        int mapZone = RetrobutionMapLayout.Unavailable, mapStep;
        Vector2 mapPan;
        bool followMapPlayer;
        float mapHeading;
        bool MapInputBlocked => interactionSuspended || prompt != null || gameGuide != null;
        Rect MapDrawRect => RetrobutionMapLayout.DrawRect(mapZone, mapStep, mapImage.image.width, mapImage.image.height);

        int CurrentMapZone()
        {
            var state = session.Snapshot;
            if (state.IsTutorial) return RetrobutionMapLayout.Tutorial;
            return RetrobutionMapLayout.Zone(state.MapNumber, state.WorldPosition, travelCatalog?.EpisodeMaps.Contains(state.MapNumber) == true);
        }

        void ResetMapView(int zone)
        {
            mapPan = Vector2.zero;
            padMapPosition = RetrobutionMapLayout.ClickArea.center;
            mapZone = zone;
            mapStep = RetrobutionMapLayout.InitialStep(zone);
            followMapPlayer = mapStep == RetrobutionMapLayout.MaxStep;
            mapTarget = mapUv = RetrobutionMapLayout.Camera(zone, mapStep, MapFocus());
            mapContentsDirty = true;
        }

        void BindMap(VisualElement root)
        {
            mapRoot = root;
            root.EnableInClassList("ff-world-map--russian", language == "ru");
            RetrobutionImage.BindAll(root);
            mapImage = MapElement<Image>(root, "image");
            var detail = FFWidgets.Texture(WorldMapArt.Detail);
            var overview = FFWidgets.Texture(WorldMapArt.Overview);
            var district = FFWidgets.Texture(WorldMapArt.TutorialArt);
            mapImage.generateVisualContent += context =>
            {
                bool regional = mapStep == RetrobutionMapLayout.MinStep(mapZone);
                WorldMapArt.WorldMap(context, mapImage, regional ? overview : detail, mapZone, district, regional);
            };
            mapPlayer = MapElement<Image>(root, "player");
            mapLocation = MapElement<Label>(root, "location");
            var clock = MapElement<Label>(root, "clock");
            int? displayedMinute = null;
            RefreshClock();
            mapZoomBar = MapElement<VisualElement>(root, "zoom-bar");
            mapScan = MapElement<VisualElement>(root, "scan");
            var large = MapElement<VisualElement>(mapScan, "scan-large");
            var small = MapElement<VisualElement>(mapScan, "scan-small");
            float opened = Time.time;
            mapArtwork.Clear();
            foreach (var family in new[] { "payzone", "freezone", "darkzone" })
            {
                int count = family == "payzone" ? 4 : 2;
                for (int i = 0; i < count; i++)
                {
                    string role = family + "-" + i;
                    mapArtwork.Add(role, MapElement<Image>(root, role));
                }
            }
            mapArtwork.Add("unavailable", MapElement<Image>(root, "unavailable"));
            mapButtons.Clear();
            ResetMapView(CurrentMapZone());
            BindMapButton("close", () => Windows.Close(), true);
            BindMapButton("help", () => OpenGuide(15), true);
            BindMapInteractions(root);
            // The frame and filter buttons overlap the viewport. Keep the pointer above them.
            padMapCursor = new PadCursor { visible = false };
            MapElement<VisualElement>(root, "window").Add(padMapCursor);
            BindMapButton("zoom-in", () => ZoomMap(1, mapTarget.center));
            BindMapButton("zoom-out", () => ZoomMap(-1, mapTarget.center));
            for (int index = 0; index < 3; index++)
            {
                int step = index;
                BindMapButton("zoom-step-" + index, () => SetMapStep(step, mapTarget.center));
                mapZoomHighlights[index] = MapElement<VisualElement>(root, $"zoom-step-{index}-selected");
            }
            BindMapButton("my-view", () => SetMapStep(RetrobutionMapLayout.MaxStep, MapFocus(), follow: true));
            BindMapButton("world-view", () => SetMapStep(RetrobutionMapLayout.MinStep(mapZone), MapFocus()));
            BindMapPan(root, "pan-left", Vector2.left); BindMapPan(root, "pan-right", Vector2.right);
            BindMapPan(root, "pan-up", Vector2.up); BindMapPan(root, "pan-down", Vector2.down);
            BindMapCaption("my-view-label");
            BindMapCaption("world-view-label");
            BindMapCaption("show-filters-label");
            BindMapCaption("location-heading");
            FFWidgets.AutoFit(mapLocation);
            // UI scheduling pauses with panel detachment, so closed views do not retain an update loop.
            root.schedule.Execute(() => {
                if (disposed || mapRoot != root || Windows.Current != GameplayWindow.Map) return;
                RefreshClock();
                if (MapInputBlocked) { mapPan = Vector2.zero; HideMapTooltip(); HidePadMapCursor(); return; }
                if (mapPan != Vector2.zero) PanMap(mapPan * (Time.unscaledDeltaTime / 8));
                if (followMapPlayer)
                {
                    var target = RetrobutionMapLayout.Camera(mapZone, mapStep, MapFocus());
                    if (target != mapTarget)
                    {
                        mapTarget = target;
                        UpdateMapPanButtons();
                    }
                }
                mapUv = RetrobutionMapLayout.Advance(mapUv, mapTarget, Time.unscaledDeltaTime);
                DrawMap();
                if (padMapCursor.visible)
                {
                    // The marker under a stationary cursor changes as pan and zoom ease into place.
                    var point = mapMarkers.LocalToWorld(padMapPosition);
                    HoverPadMapMarker(root.panel.Pick(point), point);
                }
                // DoWindow clips the broad sweep at both edges and stops the fine line at the bottom.
                float height = mapScan.layout.height;
                if (height <= 0 || !float.IsFinite(height)) return;
                float age = Time.time - opened;
                float stripe = large.layout.height;
                large.style.translate = new Translate(0, Mathf.Repeat(age * .15f, 1 + stripe / height) * height - stripe);
                small.style.translate = new Translate(0, Mathf.Min(Mathf.Repeat(age * .5f, 1) * height, height - small.layout.height));
            }).Every(0);
            root.RegisterCallback<DetachFromPanelEvent>(_ => {
                if (mapRoot != root) return;
                mapMarkers = mapFilterStrip = null;
                mapMarkerTemplate = null;
                mapMarkerPool.Clear();
                mapButtons.Clear();
                mapArtwork.Clear();
                Array.Clear(mapZoomHighlights, 0, mapZoomHighlights.Length);
                mapLocation = mapTooltipCaption = null;
                padMapCursor = null;
                mapZoomBar = mapScan = mapTooltip = null;
                presenceTimer?.Pause(); presenceTimer = null;
                mapPan = Vector2.zero; mapRoot = null; mapImage = null; mapPlayer = mapHoverIcon = null;
            });
            RefreshMap(true);

            void RefreshClock()
            {
                int? minute = session.Clock?.MinuteOfDay;
                if (displayedMinute == minute) return;
                displayedMinute = minute;
                SetMapVisible(clock.parent, minute.HasValue);
                if (minute.HasValue) clock.text = $"{minute.Value / 60:00}:{minute.Value % 60:00}";
            }

            void BindMapCaption(string role)
            {
                var caption = MapElement<Label>(root, role);
                caption.SetCopy(LocalizationCatalog.Lookup("ui.world_map.caption." + role, language));
                if (role == "location-heading") FFWidgets.AutoFit(caption);
            }
        }

        static T MapElement<T>(VisualElement root, string role) where T : VisualElement =>
            FFView.RequireClass<T>(root, MapRolePrefix + role);

        static void SetMapVisible(VisualElement element, bool visible) =>
            element.EnableInClassList(MapHiddenClass, !visible);

        void BindMapButton(string role, Action action, bool sound = false)
        {
            var button = MapElement<Button>(mapRoot, role);
            mapButtons.Add(role, button);
            button.clicked += () => {
                if (MapInputBlocked) return;
                if (sound) playSound?.Invoke("button");
                action();
            };
        }

        void BindMapPan(VisualElement root, string role, Vector2 direction)
        {
            var button = MapElement<Button>(root, role);
            mapButtons.Add(role, button);
            // Clickable consumes the press and owns pointer capture. Observe it before dispatch.
            button.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0 && button.enabledInHierarchy && !MapInputBlocked) mapPan = direction;
            }, TrickleDown.TrickleDown);
            button.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == 0) StopPan();
            }, TrickleDown.TrickleDown);
            button.RegisterCallback<PointerCaptureOutEvent>(_ => StopPan());
            button.RegisterCallback<NavigationSubmitEvent>(_ =>
            {
                if (button.enabledInHierarchy && !MapInputBlocked) PanMap(direction / 8);
            });

            void StopPan()
            {
                if (mapPan == direction) mapPan = Vector2.zero;
            }
        }

        void UpdateMapPanButtons()
        {
            bool available = mapZone != RetrobutionMapLayout.Unavailable;
            Rect bounds = RetrobutionMapLayout.Bounds(mapZone);
            SetDirection("pan-left", Vector2.left, mapTarget.xMin > bounds.xMin);
            SetDirection("pan-right", Vector2.right, mapTarget.xMax < bounds.xMax);
            SetDirection("pan-up", Vector2.up, mapTarget.yMax < bounds.yMax);
            SetDirection("pan-down", Vector2.down, mapTarget.yMin > bounds.yMin);

            void SetDirection(string role, Vector2 direction, bool hasRoom)
            {
                bool enabled = available && hasRoom;
                // A button disabled mid-press may no longer receive the release event.
                if (!enabled && mapPan == direction) mapPan = Vector2.zero;
                var button = mapButtons[role];
                if (button.enabledSelf != enabled) button.SetEnabled(enabled);
            }
        }

        void PanMap(Vector2 delta)
        {
            var camera = mapTarget;
            camera.position += Vector2.Scale(delta, camera.size);
            camera = RetrobutionMapLayout.Clamp(mapZone, camera);
            if (camera == mapTarget) return;
            mapTarget = camera;
            UpdateMapPanButtons();
            HideMapTooltip();
            if (!followMapPlayer) return;
            followMapPlayer = false;
            mapButtons["my-view"].SetEnabled(true);
        }

        Vector2 MapFocus()
        {
            if (mapZone != RetrobutionMapLayout.Tutorial) return MapPosition();
            // The start is on the northeast edge. Frame the whole playable square
            // while keeping marker projection tied to the real player position.
            return WorldMapArt.SquareCenter / 8192;
        }

        Vector2 MapPosition()
        {
            var position = session.Snapshot.WorldPosition;
            return float.IsFinite(position.x) && float.IsFinite(position.z) ? new Vector2(position.x, position.z) / 8192 : new Vector2(.5f, .5f);
        }

        internal sealed class PadCursor : VisualElement
        {
            const float Radius = 9;

            public PadCursor()
            {
                pickingMode = PickingMode.Ignore;
                style.position = Position.Absolute;
                style.width = style.height = Radius * 2;
                generateVisualContent += context =>
                {
                    var pen = context.painter2D;
                    var center = new Vector2(Radius, Radius);
                    // A dark edge keeps both the ring and the point visible on pale artwork.
                    Draw(new Color(0, 0, 0, .8f), 4, 3);
                    Draw(Color.white, 2, 2);

                    void Draw(Color color, float width, float dot)
                    {
                        pen.strokeColor = pen.fillColor = color;
                        pen.lineWidth = width;
                        pen.BeginPath(); pen.Arc(center, 7, 0, 360); pen.ClosePath(); pen.Stroke();
                        pen.BeginPath(); pen.Arc(center, dot, 0, 360); pen.ClosePath(); pen.Fill();
                    }
                };
            }

            internal void SetCenter(Vector2 center)
            {
                style.left = center.x - Radius;
                style.top = center.y - Radius;
            }
        }

        PadCursor padMapCursor;
        Vector2 padMapPosition;

        internal void HidePadMapCursor()
        {
            if (padMapCursor?.visible != true) return;
            padMapCursor.visible = false;
            HideMapTooltip();
        }

        internal bool NavigateMap(UnityEngine.InputSystem.Gamepad pad, float dt, Action<Button> submit)
        {
            if (Windows.Current != GameplayWindow.Map || mapRoot == null || MapInputBlocked) return false;
            if (mapZone < 0 || !mapImage.image)
            {
                HidePadMapCursor();
                return true;
            }

            Vector2 pan = pad.rightStick.ReadValue();
            if (pan.sqrMagnitude > 0 && mapStep > 0) PanMap(pan * (dt / 3));
            if (pad.dpad.right.wasPressedThisFrame) SetMapStep(RetrobutionMapLayout.MaxStep, MapFocus(), follow: true);
            else if (pad.dpad.left.wasPressedThisFrame) SetMapStep(RetrobutionMapLayout.MinStep(mapZone), MapFocus());
            else if (pad.dpad.up.wasPressedThisFrame) ZoomMap(1, mapTarget.center);
            else if (pad.dpad.down.wasPressedThisFrame) ZoomMap(-1, mapTarget.center);

            var cursor = pad.leftStick.ReadValue();
            var next = padMapPosition + new Vector2(cursor.x, -cursor.y) * (360 * dt);
            // The filter strip and its toggle extend over the top of the overview, including both bars.
            var viewport = RetrobutionMapLayout.Viewport;
            padMapPosition = next.y <= RetrobutionMapLayout.ClickArea.yMin + 1
                ? new Vector2(Mathf.Clamp(next.x, 1, viewport.width - 1), Mathf.Max(1, next.y))
                : RetrobutionMapLayout.ClampCursor(next, MapDrawRect);
            if (!padMapCursor.visible) HideMapTooltip();
            padMapCursor.visible = true;
            padMapCursor.SetCenter(RetrobutionMapLayout.Viewport.position + padMapPosition);
            if (pad.buttonSouth.wasPressedThisFrame || pad.buttonWest.wasPressedThisFrame)
            {
                var point = mapMarkers.LocalToWorld(padMapPosition);
                var hit = mapRoot.panel.Pick(point);
                var button = hit as Button ?? hit?.GetFirstAncestorOfType<Button>();
                if (button != null)
                {
                    if (pad.buttonSouth.wasPressedThisFrame && button.enabledInHierarchy && mapRoot.Contains(button)) submit(button);
                }
                else if (hit != null && mapRoot.Contains(hit)) ChangeWaypoint(padMapPosition);
            }
            return true;
        }

        void ZoomMap(int direction, Vector2 center)
        {
            if (MapInputBlocked || mapZone < 0) return;
            int next = mapStep + direction;
            if (next == mapStep || next < RetrobutionMapLayout.MinStep(mapZone) || next > RetrobutionMapLayout.MaxStep) return;
            SetMapStep(next, center, direction > 0 ? "height_up" : "height_down");
        }

        void SetMapStep(int step, Vector2 center, string sound = "button", bool follow = false)
        {
            if (mapZone == RetrobutionMapLayout.Unavailable || MapInputBlocked) return;
            playSound?.Invoke(sound);
            HideMapTooltip();
            mapStep = step; mapTarget = RetrobutionMapLayout.Camera(mapZone, step, center);
            followMapPlayer = follow;
            mapProjectionDirty = true; UpdateMapFilters();
            RefreshMap();
        }

        /// <summary>Call from the gameplay movement owner; the entry UI snapshot has no heading field.</summary>
        public void SetMapHeading(float yaw)
        {
            if (float.IsFinite(yaw)) mapHeading = yaw;
        }

        void RefreshMap(bool initial = false)
        {
            if (mapRoot == null || (!initial && mapRoot.panel == null)) return;
            int zone = CurrentMapZone();
            if (zone != mapZone)
            {
                ResetMapView(zone);
                HideMapTooltip();
                UpdateMapFilters();
                _ = RequestMapPresence();
            }
            bool available = mapZone != RetrobutionMapLayout.Unavailable;
            string family = mapZone switch { RetrobutionMapLayout.Future or RetrobutionMapLayout.Tutorial => "freezone", RetrobutionMapLayout.Dark => "darkzone", _ => "payzone" };
            int texture = mapZone == RetrobutionMapLayout.Overworld ? mapStep : mapStep - 2;
            string binding = available ? $"{family}-{texture}" : "unavailable";
            mapImage.image = mapArtwork[binding].image;
            SetMapVisible(mapScan, available);
            // Zoom selects the view. Panning only releases tracking so My View can recenter.
            bool local = mapStep == RetrobutionMapLayout.MaxStep;
            bool overview = mapStep == RetrobutionMapLayout.MinStep(mapZone);
            mapButtons["my-view"].SetEnabled(available && !followMapPlayer);
            mapButtons["world-view"].SetEnabled(available && !overview);
            mapButtons["my-view"].EnableInClassList(MapSelectedClass, available && local);
            mapButtons["world-view"].EnableInClassList(MapSelectedClass, available && !local);
            mapButtons["zoom-in"].SetEnabled(available && !local);
            mapButtons["zoom-out"].SetEnabled(available && !overview);
            UpdateMapPanButtons();
            bool overworld = mapZone == RetrobutionMapLayout.Overworld;
            for (int i = 0; i < 3; i++)
            {
                var button = mapButtons["zoom-step-" + i];
                button.SetEnabled(overworld && mapStep != i);
                SetMapVisible(button, overworld && mapStep != i);
                SetMapVisible(mapZoomHighlights[i], overworld && mapStep == i);
            }
            SetMapVisible(mapButtons["zoom-in"], available);
            SetMapVisible(mapButtons["zoom-out"], available);
            SetMapVisible(mapZoomBar, overworld);
            mapLocation.text = mapZone == RetrobutionMapLayout.Tutorial
                ? LocalizationCatalog.Lookup("content.location.tech_square", language)
                : available ? minimap.District : LocalizationCatalog.Lookup("ui.map.map_unavailable", language);
            DrawMap();
        }

        void DrawMap()
        {
            if (mapRoot == null || mapImage.image == null) return;
            var draw = MapDrawRect;
            mapScan.style.left = mapImage.style.left = draw.x;
            mapScan.style.top = mapImage.style.top = draw.y;
            mapScan.style.width = mapImage.style.width = draw.width;
            mapScan.style.height = mapImage.style.height = draw.height;
            RetrobutionMapLayout.SetUv(mapImage, mapZone == RetrobutionMapLayout.Unavailable ? new Rect(0, 0, 1, 1) : mapUv);
            DrawMapContents(draw);
            bool visible = mapZone != RetrobutionMapLayout.Unavailable && mapUv.Contains(MapPosition());
            SetMapVisible(mapPlayer, visible);
            if (!visible) return;
            Vector2 marker = RetrobutionMapLayout.Marker(session.Snapshot.WorldPosition, mapUv, draw);
            mapPlayer.style.left = marker.x; mapPlayer.style.top = marker.y;
            mapPlayer.style.rotate = new Rotate(new Angle(mapHeading, AngleUnit.Degree));
        }
    }
}
