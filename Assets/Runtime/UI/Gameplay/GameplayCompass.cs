using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // One full turn across the strip. A second lane keeps the objective and
    // recall point readable even when they share exactly the same bearing.
    internal sealed class GameplayCompass
    {
        readonly VisualElement root;
        readonly List<Label> directions;
        readonly List<Image> markers;
        readonly List<(float angle, float distance, Texture2D texture, bool quest)> candidates = new();
        readonly List<Vector2> occupied = new();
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
        internal static float Project(float heading, float bearing) => 115 + Mathf.DeltaAngle(heading, bearing) * (114f / 180);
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
            if (recall.HasValue) Place(Bearing(recall.Value), revive);
            candidates.Sort((a, b) => a.quest == b.quest ? a.distance.CompareTo(b.distance) : b.quest.CompareTo(a.quest));
            foreach (var item in candidates) Place(item.angle, item.texture);
            for (int i = occupied.Count; i < markers.Count; i++) markers[i].style.display = DisplayStyle.None;
        }

        void Place(float bearing, Texture2D texture)
        {
            if (!texture) return;
            float x = Project(yaw, bearing);
            int lanes = 0;
            foreach (var point in occupied)
                if (Mathf.Abs(point.x - x) < 17) lanes |= point.y == 0 ? 1 : 2;
            if (lanes == 3) return;
            int y = lanes == 1 ? 18 : 0;
            int slot = occupied.Count;
            if (slot >= markers.Count) return;
            occupied.Add(new Vector2(x, y));
            var marker = markers[slot];
            marker.image = texture;
            marker.style.display = DisplayStyle.Flex;
            marker.style.translate = new Translate(x, y);
        }
    }
}
