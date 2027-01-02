using System.Collections.Generic;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // At a diagonal heading the two adjacent cardinals mark the ends of the strip.
    internal sealed class GameplayCompass
    {
        const float HalfAngle = 45, Center = 115, Radius = 114;
        // IDs are shared with the minimap. Keep settings keyed by ID even if the table is reordered.
        internal static readonly int[] IconOrder =
        {
            2, 16, 15, 20, 19, 26, 17, 27, 10, 4, 5, 6, 7, 8, 9,
            31, 33, 13, 12, 32, 22, 21, 34, 14, 24, 23, 11, 30, 25, 18
        };
        internal static JObject DefaultPriorities()
        {
            var result = new JObject();
            for (int i = 0; i < IconOrder.Length; i++) result[IconOrder[i].ToString()] = i;
            return result;
        }

        readonly int[] priorities = new int[35];
        readonly VisualElement root;
        readonly List<Label> directions;
        readonly List<Image> markers;
        readonly List<(int priority, int icon, float x, Texture2D texture, bool secondary)> candidates = new();
        readonly Dictionary<Vector2, int> questLocations = new();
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
                if (group.mask == 15) Add(group.sum / group.count - player, 10, cart);
        }
        float yaw;
        internal bool Visible { get; private set; }

        internal GameplayCompass(VisualElement stack)
        {
            root = FFView.RequireClass<VisualElement>(stack, "ff-compass");
            markers = root.Query<Image>(className: "ff-compass-icon").ToList();
            // UI Toolkit draws the last sibling on top, so slot zero gets the highest priority.
            markers.Reverse();
            directions = root.Query<Label>(className: "ff-compass-cardinal").ToList();
            SetPriorities(null);
        }

        internal void SetPriorities(JToken settings)
        {
            System.Array.Fill(priorities, int.MaxValue);
            for (int i = 0; i < IconOrder.Length; i++)
            {
                int icon = IconOrder[i];
                priorities[icon] = (int?)settings?[icon.ToString()] ?? i;
            }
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
            questLocations.Clear();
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

        internal void Add(Vector3 delta, int icon, Texture2D texture, bool secondary = false)
        {
            float square = delta.x * delta.x + delta.z * delta.z;
            if (!Visible || !InRange(square, icon is 16 or 17, icon == 15)) return;
            Queue(delta, icon, texture, secondary);
        }

        void Queue(Vector3 delta, int icon, Texture2D texture, bool secondary = false, bool pinToEdge = false)
        {
            if (!texture) return;
            float bearing = Bearing(delta);
            if (!pinToEdge && Mathf.Abs(Mathf.DeltaAngle(yaw, bearing)) > HalfAngle) return;
            float x = Mathf.Clamp(Project(yaw, bearing), Center - Radius, Center + Radius);
            var candidate = (priorities[icon], icon, x, texture, secondary);
            // Several missions may lead to one NPC. Keep one quest marker at the actual
            // destination, but never merge distinct destinations that share a bearing.
            if (icon is 2 or 15 or 16 && !questLocations.TryAdd(new Vector2(delta.x, delta.z), candidates.Count))
            {
                int index = questLocations[new Vector2(delta.x, delta.z)];
                if (icon == 2 || icon == 16 && candidates[index].icon == 15) candidates[index] = candidate;
                return;
            }
            candidates.Add(candidate);
        }

        internal void Finish(Vector3? goal, Texture2D target, Vector3? recall, Texture2D revive,
            Vector3? radar = null, Texture2D radarIcon = null,
            Vector3? treasure = null, Texture2D treasureIcon = null, int radarIconId = 20)
        {
            if (!Visible) return;
            if (goal.HasValue) Queue(goal.Value, 2, target, pinToEdge: true);
            if (recall.HasValue) Queue(recall.Value, 27, revive);
            if (radar.HasValue) Queue(radar.Value, radarIconId, radarIcon, pinToEdge: true);
            if (treasure.HasValue) Queue(treasure.Value, 26, treasureIcon, pinToEdge: true);
            // Never push icons sideways. Crossing bearings change only the overlap,
            // and equal priorities retain a deterministic order across frames.
            candidates.Sort((a, b) =>
            {
                int priority = a.priority.CompareTo(b.priority);
                if (priority != 0) return priority;
                int icon = a.icon.CompareTo(b.icon);
                if (icon != 0) return icon;
                // Custom symbols can share one map ID. Actor enumeration and the pool
                // size change as we move, so neither should decide which one is in front.
                int variant = a.secondary.CompareTo(b.secondary);
                if (variant != 0) return variant;
                if (a.texture != b.texture)
                    return EntityId.ToULong(a.texture.GetEntityId()).CompareTo(EntityId.ToULong(b.texture.GetEntityId()));
                return a.x.CompareTo(b.x);
            });
            for (int i = 0; i < candidates.Count; i++)
            {
                var item = candidates[i];
                if (i == markers.Count)
                {
                    var extra = new Image { pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit };
                    extra.AddToClassList("ff-compass-icon");
                    markers[0].parent.Insert(0, extra);
                    markers.Add(extra);
                }
                var marker = markers[i];
                marker.EnableInClassList("ff-compass-secondary", item.secondary);
                marker.EnableInClassList("ff-compass-active", item.icon == 2);
                marker.image = item.texture;
                marker.style.display = DisplayStyle.Flex;
                marker.style.translate = new Translate(item.x, 0);
            }
            for (int i = candidates.Count; i < markers.Count; i++)
            {
                markers[i].RemoveFromClassList("ff-compass-active");
                markers[i].RemoveFromClassList("ff-compass-secondary");
                markers[i].image = null;
                markers[i].style.display = DisplayStyle.None;
            }
        }
    }
}
