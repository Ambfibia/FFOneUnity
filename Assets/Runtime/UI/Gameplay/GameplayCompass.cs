using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // At a diagonal heading the two adjacent cardinals mark the ends of the strip.
    internal sealed class GameplayCompass
    {
        const float HalfAngle = 45, Center = 115, Radius = 114, IconWidth = 16;
        readonly VisualElement root;
        readonly List<Label> directions;
        readonly List<Image> markers;
        readonly List<(float angle, float distance, Texture2D texture, bool quest)> candidates = new();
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
            directions = root.Query<Label>(className: "ff-compass-cardinal").ToList();
        }

        internal void SetVisible(bool value)
        {
            Visible = value;
            root.EnableInClassList("ui-suppressed", !value);
        }

        internal static float Bearing(Vector3 delta) => Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg;
        internal static float Project(float heading, float bearing) => Center + Mathf.DeltaAngle(heading, bearing) * (Radius / HalfAngle);
        internal static bool InRange(float distanceSquared, bool offer) =>
            distanceSquared <= (offer ? 150 * 150 : 70 * 70);

        internal void Begin(float heading, string locale)
        {
            if (!Visible) return;
            yaw = heading;
            occupied.Clear();
            candidates.Clear();
            var labels = locale == "ru" ? Russian : English;
            for (int i = 0; i < directions.Count; i++)
            {
                directions[i].text = labels[i];
                directions[i].style.translate = new Translate(Project(yaw, 90 * i), 0);
            }
        }

        static readonly string[] Russian = { "С", "В", "Ю", "З" };
        static readonly string[] English = { "N", "E", "S", "W" };

        internal void Add(Vector3 delta, Texture2D icon, bool quest)
        {
            float square = delta.x * delta.x + delta.z * delta.z;
            if (Visible && icon && InRange(square, quest))
                candidates.Add((Bearing(delta), square, icon, quest));
        }

        internal void Finish(Vector3? goal, Texture2D target, Vector3? recall, Texture2D revive)
        {
            if (!Visible) return;
            if (goal.HasValue) Place(Bearing(goal.Value), target);
            if (recall.HasValue) Place(Bearing(recall.Value), revive, recallPoint: true);
            candidates.Sort((a, b) => a.quest == b.quest ? a.distance.CompareTo(b.distance) : b.quest.CompareTo(a.quest));
            foreach (var item in candidates) Place(item.angle, item.texture);
            for (int i = occupied.Count; i < markers.Count; i++) markers[i].style.display = DisplayStyle.None;
        }

        void Place(float bearing, Texture2D texture, bool recallPoint = false)
        {
            if (!texture || Mathf.Abs(Mathf.DeltaAngle(yaw, bearing)) > HalfAngle) return;
            float x = Project(yaw, bearing);
            int slot = occupied.Count;
            if (slot >= markers.Count) return;
            foreach (float other in occupied)
            {
                if (Mathf.Abs(other - x) >= IconWidth) continue;
                if (!recallPoint) return;
                // Keep the recall point beside a coincident objective, towards the strip centre.
                x = other + (other < Center ? IconWidth : -IconWidth);
            }
            occupied.Add(x);
            var marker = markers[slot];
            marker.image = texture;
            marker.style.display = DisplayStyle.Flex;
            marker.style.translate = new Translate(x, 0);
        }
    }
}
