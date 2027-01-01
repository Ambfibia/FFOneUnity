using System.Collections.Generic;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // At a diagonal heading the two adjacent cardinals mark the ends of the strip.
    internal sealed class GameplayCompass
    {
        const float HalfAngle = 45, Center = 115, Radius = 114, Spacing = 7;
        readonly VisualElement root;
        readonly List<Label> directions;
        readonly List<Image> markers;
        readonly List<(float angle, float distance, Texture2D texture, bool quest, bool secondary)> candidates = new();
        readonly List<float> occupied = new();
        readonly Dictionary<(string zone, string district), (int mask, int count, Vector3 sum)> shops = new();

        internal void ClearShops() => shops.Clear();

        internal void RecordVendor(int icon, Vector3 point)
        {
            // The same district names occur in both timelines. Only the four equipment
            // icons (weapon, shirt, trousers, shoes) contribute to the cart location.
            if (icon is < 4 or > 7) return;
            var area = CharacterLocations.Resolve(new Vector2(point.x, point.z));
            if (area == null) return;
            var key = (area.Zone, area.District);
            var group = shops.GetValueOrDefault(key);
            shops[key] = (group.mask | (1 << (icon - 4)), group.count + 1, group.sum + point);
        }

        internal bool GroupedVendor(int icon, Vector3 point)
        {
            if (icon is < 4 or > 7) return false;
            var area = CharacterLocations.Resolve(new Vector2(point.x, point.z));
            return area != null && shops.TryGetValue((area.Zone, area.District), out var group) && group.mask == 15;
        }

        internal void AddCarts(Vector3 player, Texture2D cart)
        {
            foreach (var group in shops.Values)
                if (group.mask == 15) Add(group.sum / group.count - player, cart, false);
        }
        float yaw;
        internal bool Visible { get; private set; }

        internal GameplayCompass(VisualElement stack)
        {
            root = FFView.RequireClass<VisualElement>(stack, "ff-compass");
            markers = root.Query<Image>(className: "ff-compass-icon").ToList();
            // UI Toolkit draws the last sibling on top. Reserve it for the tracked quest.
            markers.Reverse();
            directions = root.Query<Label>(className: "ff-compass-cardinal").ToList();
        }

        internal void SetVisible(bool value)
        {
            Visible = value;
            root.EnableInClassList("ui-suppressed", !value);
        }

        internal static float Bearing(Vector3 delta) => Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg;
        internal static float Project(float heading, float bearing) => Center + Mathf.DeltaAngle(heading, bearing) * (Radius / HalfAngle);
        internal static bool InRange(float distanceSquared, bool quest, bool offer = false) =>
            offer ? distanceSquared <= 150 * 150 : quest || distanceSquared <= 70 * 70;

        internal void Begin(float heading, string locale)
        {
            if (!Visible) return;
            yaw = heading;
            occupied.Clear();
            candidates.Clear();
            for (int i = 0; i < directions.Count; i++)
            {
                directions[i].text = LocalizationCatalog.Lookup(Cardinals[i], locale);
                directions[i].style.translate = new Translate(Project(yaw, 90 * i), 0);
            }
        }

        static readonly string[] Cardinals =
        {
            "ui.hud.compass.north", "ui.hud.compass.east", "ui.hud.compass.south", "ui.hud.compass.west"
        };

        internal void Add(Vector3 delta, Texture2D icon, bool quest, bool secondary = false, bool offer = false)
        {
            float square = delta.x * delta.x + delta.z * delta.z;
            if (!Visible || !icon || !InRange(square, quest, offer)) return;
            float angle = Bearing(delta);
            if (Mathf.Abs(Mathf.DeltaAngle(yaw, angle)) <= HalfAngle)
                candidates.Add((angle, square, icon, quest, secondary));
        }

        internal void Finish(Vector3? goal, Texture2D target, Vector3? recall, Texture2D revive,
            Vector3? radar = null, Texture2D radarIcon = null)
        {
            if (!Visible) return;
            if (goal.HasValue) Place(Bearing(goal.Value), target, pinToEdge: true);
            if (recall.HasValue) Place(Bearing(recall.Value), revive, priority: true);
            if (radar.HasValue) Place(Bearing(radar.Value), radarIcon, priority: true, pinToEdge: true);
            candidates.Sort((a, b) => a.secondary != b.secondary ? b.secondary.CompareTo(a.secondary) :
                a.quest == b.quest ? a.distance.CompareTo(b.distance) : b.quest.CompareTo(a.quest));
            foreach (var item in candidates)
                Place(item.angle, item.texture, secondary: item.secondary);
            for (int i = occupied.Count; i < markers.Count; i++)
            {
                markers[i].RemoveFromClassList("ff-compass-active");
                markers[i].RemoveFromClassList("ff-compass-secondary");
                markers[i].style.display = DisplayStyle.None;
            }
        }

        void Place(float bearing, Texture2D texture, bool priority = false, bool pinToEdge = false,
            bool secondary = false)
        {
            if (!texture || !pinToEdge && Mathf.Abs(Mathf.DeltaAngle(yaw, bearing)) > HalfAngle) return;
            float x = Mathf.Clamp(Project(yaw, bearing), Center - Radius, Center + Radius);
            int slot = occupied.Count;
            if (slot == markers.Count)
            {
                var extra = new Image { pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit };
                extra.AddToClassList("ff-compass-icon");
                markers[0].parent.Insert(0, extra);
                markers.Add(extra);
            }
            // Share crowded bearings without dropping lower-priority markers.
            if (Overlaps(x))
            {
                for (float distance = Spacing; distance <= Radius * 2; distance += Spacing)
                {
                    if (x + distance <= Center + Radius && !Overlaps(x + distance)) { x += distance; break; }
                    if (x - distance >= Center - Radius && !Overlaps(x - distance)) { x -= distance; break; }
                }
            }
            occupied.Add(x);
            var marker = markers[slot];
            marker.EnableInClassList("ff-compass-secondary", secondary);
            marker.EnableInClassList("ff-compass-active", pinToEdge && !priority);
            marker.image = texture;
            marker.style.display = DisplayStyle.Flex;
            marker.style.translate = new Translate(x, 0);
        }

        bool Overlaps(float x)
        {
            for (int i = 0; i < occupied.Count; i++)
                if (Mathf.Abs(occupied[i] - x) < Spacing) return true;
            return false;
        }
    }
}
