using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.World;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class GameplayAdminMap
    {
        const string Prefix = "ff-admin-map-";
        const string Hidden = Prefix + "hidden";
        const int WorldSize = 8192;
        const int Overview = RetrobutionMapLayout.Overworld;
        readonly Image map, future, dark;
        readonly VisualElement pin, player;
        readonly Button go;
        readonly Label point;
        readonly ListView places;
        readonly List<Place> destinations;
        readonly WorldCastBuffer arrivalHits = new();
        readonly bool ru;
        Rect uv = RetrobutionMapLayout.Bounds(Overview);
        Rect dragStart;
        Vector2 pressed;
        Vector3? position;
        Vector3Int? destination;
        bool dragged;
        int zoom;

        sealed class Place
        {
            public string Name, Search;
            public Vector3Int Coordinates;
        }

        internal GameplayAdminMap(VisualElement root, string language, Vector3? playerPosition, Action<string> execute)
        {
            T Find<T>(string role) where T : VisualElement => FFView.RequireClass<T>(root, Prefix + role);
            ru = language == "ru";
            map = Find<Image>("image");
            future = Find<Image>("future");
            dark = Find<Image>("dark");
            pin = Find<VisualElement>("pin");
            player = Find<VisualElement>("player");
            point = Find<Label>("point");
            go = Find<Button>("go");
            places = Find<ListView>("places");
            var search = Find<TextField>("search");
            Find<Label>("title").text = LocalizationCatalog.Lookup("ui.admin_map.destination", ru ? "ru" : "en");
            go.text = LocalizationCatalog.Lookup("ui.admin_map.teleport", ru ? "ru" : "en");
            search.textEdition.placeholder = LocalizationCatalog.Lookup("ui.admin_map.find_a_location", ru ? "ru" : "en");

            const string art = "ui/en/world-map/maps/";
            map.image = FFWidgets.Texture(art + "payzone_004");
            future.image = FFWidgets.Texture(art + "freezone_002");
            var detail = FFWidgets.Texture(WorldMapArt.Detail);
            map.generateVisualContent += context => WorldMapArt.WorldMap(context, map, detail, Overview);
            future.generateVisualContent += context => WorldMapArt.WorldMap(context, future, detail, RetrobutionMapLayout.Future);
            dark.generateVisualContent += context => WorldMapArt.WorldMap(context, dark, detail, RetrobutionMapLayout.Dark);
            dark.image = FFWidgets.Texture(art + "darkland_002");
            map.RegisterCallback<WheelEvent>(Zoom);
            map.RegisterCallback<PointerDownEvent>(BeginPan);
            map.RegisterCallback<PointerMoveEvent>(Pan);
            map.RegisterCallback<PointerUpEvent>(EndPan);

            destinations = LoadPlaces(language);
            places.makeItem = () => Row("");
            places.makeNoneElement = () => Row(LocalizationCatalog.Lookup("ui.admin_map.no_results", ru ? "ru" : "en"));
            places.bindItem = (element, index) =>
            {
                var name = ((Place)places.itemsSource[index]).Name;
                ((Label)element).text = name;
                element.tooltip = name;
            };
            places.selectionChanged += selection =>
            {
                if (selection.FirstOrDefault() is not Place selected) return;
                var p = selected.Coordinates;
                Vector2 center = new Vector2(p.x, p.y) / (100 * WorldSize);
                uv = RetrobutionMapLayout.Clamp(Overview, new Rect(center - uv.size / 2, uv.size));
                Select(p, selected.Name);
            };
            search.SetValueWithoutNotify(PlayerPrefs.GetString("FFOne.Admin.Map.Search", ""));
            search.RegisterValueChangedCallback(e =>
            {
                PlayerPrefs.SetString("FFOne.Admin.Map.Search", e.newValue);
                Filter(e.newValue);
            });
            go.clicked += () =>
            {
                // RustyFusion's GM GOTO always enters the overworld and takes server centimetres.
                if (destination is Vector3Int p) execute($"/goto {p.x} {p.y} {p.z}");
            };
            position = playerPosition;
            Filter(search.value);
        }

        static Label Row(string text)
        {
            var row = new Label(text);
            row.AddToClassList(Prefix + "place");
            return row;
        }

        internal void SetPlayer(Vector3? playerPosition)
        {
            position = playerPosition;
            Marker(player, position);
        }

        List<Place> LoadPlaces(string language)
        {
            var travel = WorldTravelCatalog.Load();
            var result = new Dictionary<string, Place>(StringComparer.OrdinalIgnoreCase);
            void Add(string name, string original, int x, int y, int z)
            {
                if (string.IsNullOrWhiteSpace(name) || !HasDestination(x, y)) return;
                bool inFuture = RetrobutionMapLayout.Zone(0, WorldCoordinates.FromServer(x, y, z)) == RetrobutionMapLayout.Future;
                string title = name.Trim() + (inFuture ? (LocalizationCatalog.Lookup("ui.admin_map.future", ru ? "ru" : "en")) : "");
                result.TryAdd(title, new Place
                {
                    Name = title, Search = title + " " + original, Coordinates = new Vector3Int(x, y, z)
                });
            }

            // Prefer a station's authored arrival over an instance exit for the same district.
            foreach (var station in travel.Locations)
                Add(GameplayUiController.TransportLocationName(station, language), station.Name, station.X, station.Y, station.Z);
            foreach (var warp in travel.Warps)
            {
                if (warp.Map != 0) continue;
                var district = CharacterLocations.Resolve(warp.X, warp.Y);
                if (district != null) Add(CharacterLocations.District(district, language), district.District, warp.X, warp.Y, warp.Z);
            }
            return result.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        void Filter(string text)
        {
            string query = text.Trim();
            places.ClearSelection();
            places.itemsSource = query.Length == 0 ? destinations :
                destinations.FindAll(p => p.Search.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            Select(null, LocalizationCatalog.Lookup("ui.admin_map.pick_a_point_or_a_location_scroll", ru ? "ru" : "en"));
        }

        internal static bool HasDestination(int x, int y)
        {
            var location = WorldCoordinates.FromServer(x, y, 0);
            if (location.x < 1536 && location.z < 1536) return false;
            var grid = WorldTileReference.Grid(location);
            return WorldTileReference.HasCollision(grid.x, grid.y);
        }

        void Select(Vector3Int? coordinates, string caption)
        {
            destination = coordinates;
            point.text = coordinates is Vector3Int p ? $"{caption}\nX {p.x}   Y {p.y}   Z {p.z}" : caption;
            go.SetEnabled(coordinates.HasValue);
            Draw();
        }

        void Pick(Vector2 local)
        {
            places.ClearSelection();
            var normalized = WorldPoint(uv, map.contentRect, local);
            int x = Mathf.RoundToInt(normalized.x * WorldSize * 100);
            int y = Mathf.RoundToInt(normalized.y * WorldSize * 100);
            if (!HasDestination(x, y))
            {
                Select(null, LocalizationCatalog.Lookup("ui.admin_map.area_unavailable", ru ? "ru" : "en"));
                return;
            }
            int z = position.HasValue ? ArrivalHeight(x, y) : 10000;
            string name = CharacterLocations.District(CharacterLocations.Resolve(x, y), ru ? "ru" : "en");
            Select(new Vector3Int(x, y, z), name.Length > 0 ? name : (LocalizationCatalog.Lookup("ui.admin_map.map_point", ru ? "ru" : "en")));
        }

        int ArrivalHeight(int x, int y)
        {
            // A character's capsule can be the first hit. Look through it for the highest walkable surface.
            float height = float.NegativeInfinity;
            var ray = new Ray(WorldCoordinates.FromServer(x, y, 50000), Vector3.down);
            foreach (var hit in arrivalHits.Ray(ray, 1000, QueryTriggerInteraction.Ignore, layers: Physics.DefaultRaycastLayers))
            {
                if (hit.collider is not (MeshCollider or TerrainCollider or BoxCollider) || hit.normal.y < .65f) continue;
                height = Mathf.Max(height, hit.point.y);
            }
            // Distant cells have no physics yet. Use the same height as /goto without a Z argument.
            return float.IsFinite(height) ? Mathf.CeilToInt(height * 100) + 100 : 10000;
        }

        internal static Vector2 WorldPoint(Rect view, Rect draw, Vector2 local)
        {
            Vector2 cursor = Rect.PointToNormalized(draw, local);
            return Rect.NormalizedToPoint(view, new Vector2(cursor.x, 1 - cursor.y));
        }

        void Zoom(WheelEvent e)
        {
            e.StopPropagation();
            int next = Mathf.Clamp(zoom - Math.Sign(e.delta.y), 0, RetrobutionMapLayout.MaxStep);
            if (next == zoom) return;
            var cursor = WorldPoint(uv, map.contentRect, e.localMousePosition);
            float width = RetrobutionMapLayout.Camera(Overview, next, cursor).width;
            Vector2 origin = cursor + (uv.position - cursor) * (width / uv.width);
            uv = RetrobutionMapLayout.Clamp(Overview, new Rect(origin, Vector2.one * width));
            zoom = next;
            Draw();
        }

        void BeginPan(PointerDownEvent e)
        {
            if (e.button != 0) return;
            pressed = e.localPosition;
            dragStart = uv;
            dragged = false;
            map.CapturePointer(e.pointerId);
            e.StopPropagation();
        }

        void Pan(PointerMoveEvent e)
        {
            if (!map.HasPointerCapture(e.pointerId)) return;
            Vector2 delta = (Vector2)e.localPosition - pressed;
            if (!dragged && delta.sqrMagnitude < 9) return;
            dragged = true;
            delta.x *= -uv.width / map.contentRect.width;
            delta.y *= uv.height / map.contentRect.height;
            uv = RetrobutionMapLayout.Clamp(Overview, new Rect(dragStart.position + delta, uv.size));
            Draw();
            e.StopPropagation();
        }

        void EndPan(PointerUpEvent e)
        {
            if (e.button != 0 || !map.HasPointerCapture(e.pointerId)) return;
            map.ReleasePointer(e.pointerId);
            if (!dragged && map.contentRect.Contains(e.localPosition)) Pick(e.localPosition);
            e.StopPropagation();
        }

        void Draw()
        {
            RetrobutionMapLayout.SetUv(map, uv);
            Region(future, RetrobutionMapLayout.Future);
            Region(dark, RetrobutionMapLayout.Dark);
            Marker(player, position);
            Marker(pin, destination is Vector3Int p ? WorldCoordinates.FromServer(p.x, p.y, p.z) : null);
        }

        void Region(Image layer, int zone)
        {
            Rect bounds = RetrobutionMapLayout.Bounds(zone);
            layer.EnableInClassList(Hidden, !uv.Overlaps(bounds));
            if (!uv.Overlaps(bounds)) return;
            RetrobutionMapLayout.SetUv(layer, bounds);
            layer.style.left = Length.Percent((bounds.x - uv.x) / uv.width * 100);
            layer.style.top = Length.Percent((uv.yMax - bounds.yMax) / uv.height * 100);
            layer.style.width = Length.Percent(bounds.width / uv.width * 100);
            layer.style.height = Length.Percent(bounds.height / uv.height * 100);
        }

        void Marker(VisualElement marker, Vector3? worldPosition)
        {
            var p = worldPosition.GetValueOrDefault();
            var normalized = new Vector2(p.x, p.z) / WorldSize;
            bool visible = worldPosition.HasValue && uv.Contains(normalized);
            marker.EnableInClassList(Hidden, !visible);
            if (!visible) return;
            var cursor = Rect.PointToNormalized(uv, normalized);
            marker.style.left = Length.Percent(cursor.x * 100);
            marker.style.top = Length.Percent((1 - cursor.y) * 100);
        }
    }
}
