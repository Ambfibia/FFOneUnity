using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string MapMarkerArt = "ui/en/world-map/markers/";
        const string MapNpcMarkerClass = MapRolePrefix + "npc-marker";
        // Preserve the bit positions of the twelve original filters in player preferences.
        static readonly int[][] MapFilters = { new[]{15,16}, new[]{10,4,5,6,7,8,9,31,33}, new[]{13}, new[]{12}, new[]{32}, new[]{22},
            new[]{21}, new[]{34,14}, new[]{24,23}, new[]{11}, new[]{30}, new[]{25,27}, new[]{18,19,20} };
        static readonly int AllMapFilters = (1 << MapFilters.Length) - 1;
        static readonly int[] WaypointHues = { 235, 290, 60, 100, 30, 180 };
        [Serializable] sealed class SavedMap
        {
            public int filters = AllMapFilters;
            public int filterCount;
            public Vector2[] positions = new Vector2[6];
            public int occupied;
        }
        SavedMap savedMap = new();
        readonly HashSet<int> presentNpcTypes = new();
        readonly Dictionary<int, (int type, Vector3 position)> pendingPlacements = new();
        (int id, int type, Vector3 position)[] serverPlacements;
        static (int id, int type, Vector3 position)[] authoredPlacements;
        readonly List<(Vector3 position, int icon, int serviceIcon, string name, string customArt)> mapItems = new();
        readonly List<Image> mapMarkerPool = new();
        readonly Dictionary<(int icon, int color), Texture2D> waypointArt = new();
        Rect paintedUv;
        Vector3 paintedPlayer;
        bool mapContentsDirty, mapProjectionDirty, mapSnapshotStarted, filtersVisible = true;
        ulong mapLastSync;
        float lastPresenceRequest = -5;
        double? presenceSent;
        int? mapRoundTrip;
        VisualElement mapMarkers;
        VisualElement mapFilterStrip;
        Label mapTooltipCaption;
        VisualTreeAsset mapMarkerTemplate;
        IVisualElementScheduledItem presenceTimer;
        static string MapIconRoute(int id) => MapMarkerArt + (id == 34 ? "map_icon_woosh" : "map_icon_" + id.ToString("00"));
        internal static string MinimapIconRoute(int icon) => icon is 2 or 3 or 15 or 16
            ? GameplayMinimap.Art + "map_icon_" + icon.ToString("00") : MapIconRoute(icon);

        void LoadMapPreferences()
        {
            string json = PlayerPrefs.GetString("FFOne.WorldMap", "");
            if (json.Length == 0) return;
            try
            {
                var map = JsonUtility.FromJson<SavedMap>(json);
                if (map?.positions?.Length == 6 && map.filters >= 0 && map.filters <= AllMapFilters && map.occupied >= 0 && map.occupied <= 63 &&
                    map.positions.All(p => float.IsFinite(p.x) && float.IsFinite(p.y) && p.x >= 0 && p.y >= 0 && p.x <= 8192 && p.y <= 8192))
                {
                    if (map.filterCount == 0) map.filters |= 1 << 12;
                    savedMap = map;
                }
            }
            catch (ArgumentException) { }
        }
        void StoreMapPreferences()
        {
            mapProjectionDirty = true;
            if (travelClient == null) return;
            savedMap.filterCount = MapFilters.Length;
            PlayerPrefs.SetString("FFOne.WorldMap", JsonUtility.ToJson(savedMap)); PlayerPrefs.Save();
        }
        void HideMapTooltip()
        {
            SetMapVisible(mapTooltip, false);
            SetMapVisible(mapHoverIcon, false);
        }

        internal void HoverPadMapMarker(VisualElement hit, Vector2 panelPoint)
        {
            if (mapMarkers == null || MapInputBlocked) return;
            if (hit is Image marker && marker.parent == mapMarkers && !marker.ClassListContains(MapHiddenClass))
                ShowMapTooltip(mapMarkers.WorldToLocal(panelPoint), marker, marker.tooltip);
            else HideMapTooltip();
        }

        void ShowMapTooltip(Vector2 point, Image marker, string caption)
        {
            // DoWindow redraws the hovered icon above its neighbours without growing its hit area.
            bool hoverNpc = marker != null && marker.ClassListContains(MapNpcMarkerClass);
            SetMapVisible(mapHoverIcon, hoverNpc);
            if (hoverNpc)
            {
                mapHoverIcon.image = marker.image;
                mapHoverIcon.style.left = marker.style.left;
                mapHoverIcon.style.top = marker.style.top;
            }
            SetMapVisible(mapTooltip, !string.IsNullOrEmpty(caption));
            if (string.IsNullOrEmpty(caption)) return;
            var viewport = mapMarkers.parent;
            mapTooltip.style.left = Mathf.Min(viewport.layout.x + point.x, mapTooltip.parent.layout.width - 200);
            mapTooltip.style.top = viewport.layout.y + point.y;
            if (mapTooltipCaption.text == caption) return;
            mapTooltipCaption.text = caption;
            FitTree(mapTooltip);
        }

        void BindMapInteractions(VisualElement root)
        {
            var filterTemplate = MapTemplate(root, "filter-template");
            mapMarkerTemplate = MapTemplate(root, "marker-template");
            var viewport = MapElement<VisualElement>(root, "viewport");
            mapMarkers = MapElement<VisualElement>(viewport, "markers");
            mapFilterStrip = MapElement<VisualElement>(root, "filters");
            mapMarkerPool.Clear();
            mapHoverIcon = MapElement<Image>(viewport, "hover-icon");
            mapTooltip = MapElement<VisualElement>(root, "tooltip");
            mapTooltipCaption = MapElement<Label>(mapTooltip, "tooltip-caption");
            AutoFit(mapTooltipCaption);
            CharacterLocations.Location district = null;
            string districtName = null;
            void ShowPointerTooltip(Vector2 point, Image marker)
            {
                string caption = marker != null && marker.parent == mapMarkers ? marker.tooltip : null;
                if (string.IsNullOrEmpty(caption) &&
                    RetrobutionMapLayout.TryMapPoint(point, MapDrawRect, mapTarget, out var normalized))
                {
                    var place = CharacterLocations.ResolveWorld(new Vector3(normalized.x * 8192, 0, normalized.y * 8192));
                    if (mapZone == RetrobutionMapLayout.Overworld && place?.Zone is "The Future" or "The Darklands")
                        place = null;
                    if (district != place || districtName == null)
                    {
                        district = place;
                        districtName = place == null ? LocalizationCatalog.Lookup("ui.character_select.location.unknown", language)
                            : CharacterLocations.District(place, language);
                    }
                    caption = districtName;
                }
                ShowMapTooltip(point, marker, caption);
            }
            viewport.RegisterCallback<PointerLeaveEvent>(_ => {
                if (mapRoot == root) HideMapTooltip();
            });
            for (int i = 0; i < MapFilters.Length; i++)
            {
                int index = i;
                var button = CloneMapElement<Button>(filterTemplate, "filter");
                button.name = "map-filter-" + i;
                MapElement<Image>(button, "filter-icon").image = Texture(MapIconRoute(MapFilters[i][0]));
                button.clicked += () => {
                    if (MapInputBlocked) return;
                    savedMap.filters ^= 1 << index;
                    StoreMapPreferences();
                    UpdateMapFilters();
                    playSound?.Invoke("button");
                };
                mapFilterStrip.Add(button);
            }
            BindMapButton("show-filters", () => { filtersVisible = !filtersVisible; UpdateMapFilters(); }, true);
            bool dragging = false;
            Vector2 last = default;
            viewport.RegisterCallback<WheelEvent>(e => {
                if (MapInputBlocked || mapZone < 0 || !mapImage.image || e.delta.y == 0) return;
                // FuncZoomIn/Out recenter on the cursor in the target UV, even while the display eases toward it.
                if (!RetrobutionMapLayout.TryMapPoint(viewport.WorldToLocal(e.mousePosition), MapDrawRect, mapTarget, out var center)) return;
                ZoomMap(e.delta.y < 0 ? 1 : -1, center);
                e.StopPropagation();
            });
            viewport.RegisterCallback<PointerDownEvent>(e => {
                if (MapInputBlocked || mapZone < 0 || !mapImage.image) return;
                var p = viewport.WorldToLocal(e.position);
                if (e.button == 1) { ChangeWaypoint(p); e.StopPropagation(); return; }
                if (e.button != 0 || mapStep == 0 || !RetrobutionMapLayout.ClickArea.Contains(p)) return;
                last = p;
                viewport.CapturePointer(e.pointerId);
            });
            viewport.RegisterCallback<PointerMoveEvent>(e => {
                if (MapInputBlocked || !viewport.enabledInHierarchy || mapZone < 0 || !mapImage.image) return;
                var p = viewport.WorldToLocal(e.position);
                if (!viewport.HasPointerCapture(e.pointerId))
                {
                    ShowPointerTooltip(p, e.target as Image);
                    return;
                }
                var delta = p - last;
                last = p;
                if (delta == Vector2.zero || !RetrobutionMapLayout.ClickArea.Contains(p)) return;
                if (!dragging) playSound?.Invoke("button");
                dragging = true;
                PanMap(new Vector2(-delta.x / RetrobutionMapLayout.Viewport.width, delta.y / RetrobutionMapLayout.Viewport.height));
            });
            viewport.RegisterCallback<PointerUpEvent>(e => {
                if (e.button != 0 || !viewport.HasPointerCapture(e.pointerId)) return;
                if (dragging && !MapInputBlocked) playSound?.Invoke("button");
                viewport.ReleasePointer(e.pointerId);
            });
            viewport.RegisterCallback<PointerCaptureOutEvent>(_ => dragging = false);
            mapContentsDirty = mapProjectionDirty = true; UpdateMapFilters();
            _ = RequestMapPresence();
        }

        static VisualTreeAsset MapTemplate(VisualElement root, string role)
        {
            var instance = MapElement<TemplateContainer>(root, role);
            var template = instance.templateSource;
            instance.RemoveFromHierarchy();
            return template;
        }

        static T CloneMapElement<T>(VisualTreeAsset template, string role) where T : VisualElement
        {
            var element = MapElement<T>(template.Instantiate(), role);
            element.RemoveFromHierarchy();
            return element;
        }

        void UpdateMapFilters()
        {
            bool allowed = mapZone >= 0;
            SetMapVisible(mapButtons["show-filters"], mapZone >= 0);
            mapButtons["show-filters"].EnableInClassList(MapSelectedClass, filtersVisible);
            SetMapVisible(mapFilterStrip, allowed && filtersVisible);
            for (int i = 0; i < mapFilterStrip.childCount; i++)
                mapFilterStrip[i].EnableInClassList("ff-world-map-filter-enabled", (savedMap.filters & (1 << i)) != 0);
        }
        async Task RequestMapPresence()
        {
            if (disposed || travelClient == null) return;
            if (mapRoot == null)
            {
                if (Windows.Current != GameplayWindow.Journal && !Hud.Compass.Visible && !HasMapObjective ||
                    travelClient.World == null || serverPlacements != null || CurrentMapZone() < 0 && !Hud.Compass.Visible) return;
            }
            else if (mapZone < 0 && !Hud.Compass.Visible) return;
            // A reopened map may still have the current response in flight. RustyFusion rate-limits to 1 s.
            float wait = lastPresenceRequest + 1.05f - Time.unscaledTime;
            if (wait > 0)
            {
                presenceTimer ??= parent.schedule.Execute(() => { presenceTimer = null; _ = RequestMapPresence(); }).StartingIn((long)(wait * 1000) + 1);
                return;
            }
            lastPresenceRequest = Time.unscaledTime;
            presenceSent = Time.realtimeSinceStartupAsDouble;
            try { await travelClient.RequestMapPresenceAsync(mapLastSync, travelToken); }
            catch (OperationCanceledException) when (travelToken.IsCancellationRequested) { }
            catch (Exception e) { if (!disposed) Error?.Invoke(e.Message); }
        }
        internal bool ReceiveMapPresence(ProtocolFrame f)
        {
            if (f.PacketType == ProtocolTravel.WarpOk || f.PacketType == ProtocolGameplay.RegenSuccess || f.PacketType == 0x31000141)
            {
                presentNpcTypes.Clear(); pendingPlacements.Clear(); serverPlacements = null;
                presenceSent = null;
                mapRoundTrip = null;
                mapSnapshotStarted = false; mapContentsDirty = true; mapLastSync = 0;
                liveEnemyGoal = null;
                if (Windows.Current == GameplayWindow.Map || Hud.Compass.Visible || HasMapObjective) _ = RequestMapPresence();
                else RefreshJournalContact();
                return f.PacketType == 0x31000141;
            }
            bool types = f.PacketType == 0x31000137;
            if (!types && f.PacketType != 0x3100013b) return false;
            if (presenceSent.HasValue)
            {
                double elapsed = Time.realtimeSinceStartupAsDouble - presenceSent.Value;
                if (elapsed >= 0 && elapsed < 10) mapRoundTrip = (int)(elapsed * 1000);
                presenceSent = null;
            }
            var bytes = f.Payload;
            if (bytes.Length < 8) throw new ProtocolException("Truncated map presence header.");
            int flags = Protocol0104.Read32(bytes, 0), count = Protocol0104.Read32(bytes, 4);
            if (count < 0 || count > (types ? 1020 : 203)) throw new ProtocolException("Invalid map presence count.");
            Protocol0104.RequireSize(bytes, 8 + count * (types ? 4 : 20));
            if (types)
            {
                for (int i = 0; i < count; i++) if (Protocol0104.Read32(bytes, 8 + 4 * i) <= 0) throw new ProtocolException("Invalid map NPC type.");
                if (flags != 0) presentNpcTypes.Clear();
                for (int i = 0; i < count; i++) presentNpcTypes.Add(Protocol0104.Read32(bytes, 8 + 4 * i));
                mapLastSync = travelClient?.World?.ServerTime ?? 0;
                mapContentsDirty = true; return true;
            }
            if ((flags & ~3) != 0 || (!mapSnapshotStarted && (flags & 1) == 0)) throw new ProtocolException("Unexpected map placement chunk.");
            bool first = (flags & 1) != 0;
            var chunk = new Dictionary<int, (int type, Vector3 position)>(count);
            for (int i = 0; i < count; i++)
            {
                int o = 8 + 20 * i, id = Protocol0104.Read32(bytes, o), type = Protocol0104.Read32(bytes, o + 4);
                var position = WorldCoordinates.FromServer(Protocol0104.Read32(bytes, o + 8), Protocol0104.Read32(bytes, o + 12), Protocol0104.Read32(bytes, o + 16));
                if (id <= 0 || type <= 0 || (!first && pendingPlacements.ContainsKey(id)) || !chunk.TryAdd(id, (type, position)))
                    throw new ProtocolException("Invalid or duplicate NPC map placement.");
            }
            if (first) { pendingPlacements.Clear(); mapSnapshotStarted = true; }
            foreach (var placement in chunk) pendingPlacements.Add(placement.Key, placement.Value);
            if ((flags & 2) != 0)
            {
                serverPlacements = pendingPlacements.Select(p => (p.Key, p.Value.type, p.Value.position)).ToArray();
                pendingPlacements.Clear();
                mapSnapshotStarted = false;
                mapContentsDirty = true;
                RefreshJournalContact();
            }
            return true;
        }
        static void LoadAuthoredPlacements()
        {
            authoredPlacements ??= NativeData.Object("data/missions/client-npc-waypoints")["rows"].Select(row => {
                    var p = row["clientPosition"]; return (0, (int)row["npcType"], new Vector3((float)p[0], (float)p[1], (float)p[2]));
                }).ToArray();
        }

        string JournalContactDistrict(int type)
        {
            if (missionNpc?.NpcType == type)
                return CharacterLocations.JournalLocation(CharacterLocations.Resolve(missionNpc.X, missionNpc.Y), language);
            LoadAuthoredPlacements();
            var points = (serverPlacements ?? Array.Empty<(int id, int type, Vector3 position)>()).Where(p => p.type == type);
            if (!points.Any() && (serverPlacements == null || presentNpcTypes.Contains(type)))
                points = authoredPlacements.Where(p => p.type == type);
            var place = points.OrderBy(p => (p.position - session.Snapshot.WorldPosition).sqrMagnitude)
                .Select(p => CharacterLocations.ResolveWorld(p.position)).FirstOrDefault(p => p != null);
            return CharacterLocations.JournalLocation(place, language);
        }
        const int RadarMapIcon = 20;
        const int MiniMapTreasureBuff = ProtocolShiny.FindersBuff, ShinyMapIcon = 26;
        readonly Dictionary<int, NpcMissionStatus> missionIcons = new();
        readonly Dictionary<int, NpcMissionStatus> compassMissionIcons = new();
        readonly Dictionary<int, NpcMissionStatus> overheadMissionIcons = new();
        readonly HashSet<int> objectiveEnemies = new();
        bool HasMapObjective => objectiveNpcType > 0 || objectiveEnemies.Count > 0;
        Vector3? liveEnemyGoal;
        readonly Dictionary<int, Texture2D> minimapIcons = new();
        bool missionIconsDirty = true;

        void RefreshMissionIcons()
        {
            if (!missionIconsDirty) return;
            missionIconsDirty = false;
            compassQuestsDirty = true;
            missionIcons.Clear();
            compassMissionIcons.Clear();
            overheadMissionIcons.Clear();
            var state = session.Snapshot;
            void SetIcon(WorldMissionDefinition rule, int npc, NpcMissionStatus status)
            {
                if (rule.HasMapMarker)
                {
                    missionIcons[npc] = status;
                    // A second mission can use the tracked contact at another placement.
                    if (rule.MissionId != state.CurrentMissionId) compassMissionIcons[npc] = status;
                }
                if (rule.HasNpcIcon) overheadMissionIcons[npc] = status;
            }
            var rules = WorldMissionCatalog.Load();
            foreach (var rule in rules.Tasks)
                if (rule.HasNpcIcon && rule.GiverNpc > 0 && MissionRules.MissionOffered(rule, rules, state))
                    SetIcon(rule, rule.GiverNpc, NpcMissionStatus.Offer);
            foreach (var quest in state.RunningQuests)
            {
                var rule = rules.Find(quest.TaskId);
                if (rule != null && MissionRules.CanInteractWithMarker(rule, rule.EndNpc) &&
                    MissionRules.ObjectivesReady(quest, state.QuestInventory))
                    SetIcon(rule, rule.EndNpc, NpcMissionStatus.TurnIn);
            }
        }

        internal static int NpcIcon(WorldNpcDefinition npc, NpcMissionStatus status, bool radarTarget = false)
        {
            if (npc.AmbientOnly || npc.Hostile && !radarTarget) return 0;
            if (npc.Hostile && npc.MapIcon == 0) return RadarMapIcon;
            return status switch {
                NpcMissionStatus.TurnIn => 16,
                NpcMissionStatus.Offer => 15,
                _ when npc.MapIcon == 0 && npc.IsVendor => 10,
                _ when npc.MapIcon == 0 && !string.IsNullOrEmpty(npc.MapIconAddress) => 18,
                _ => npc.MapIcon
            };
        }

        internal static bool MapIconEnabled(int icon, int filters)
        {
            if (icon <= 0 || icon > 34) return false;
            for (int i = 0; i < MapFilters.Length; i++)
                if (Array.IndexOf(MapFilters[i], icon) >= 0) return (filters & (1 << i)) != 0;
            return (filters & (1 << (MapFilters.Length - 1))) != 0;
        }

        void RefreshMapItems()
        {
            mapContentsDirty = false; mapProjectionDirty = true; mapItems.Clear();
            if (presentNpcTypes.Count == 0) return;
            RefreshMissionIcons();
            var catalog = WorldNpcCatalog.Load();
            void Add(int type, Vector3 point)
            {
                if (!presentNpcTypes.Contains(type) || InInteriorBlock(point)) return;
                var npc = catalog.Find(type);
                if (npc == null) return;
                int icon = NpcIcon(npc, missionIcons.GetValueOrDefault(type));
                if (icon <= 0 || icon > 34) return;
                int zone = RetrobutionMapLayout.Zone(0, point);
                if (zone != RetrobutionMapLayout.Overworld && zone != mapZone) return;
                var place = CharacterLocations.ResolveWorld(point);
                if (place == null || place.District.IndexOf("unknown", StringComparison.OrdinalIgnoreCase) >= 0) return;
                mapItems.Add((point, icon, NpcIcon(npc, NpcMissionStatus.None),
                    GameplayWorldAnnotations.NpcName(type, language, npc), npc.MapIconAddress));
            }
            if (serverPlacements != null) foreach (var p in serverPlacements) Add(p.type, p.position);
            else
            {
                LoadAuthoredPlacements();
                foreach (var p in authoredPlacements) Add(p.type, p.position);
            }
        }
        readonly List<(int id, string name, Vector3 position)> mapGroupMembers = new();

        void UpdateGroupMapMarkers(NetworkWorldController world, IReadOnlyCollection<ShinyInterest> shinies)
        {
            if (!world || !world.LocalReady) return;
            var state = session.Snapshot;
            int count = 0;
            foreach (var member in social.Members)
            {
                if (member.Id == state.PlayerId || member.Map != state.MapNumber) continue;
                Vector3 position = WorldCoordinates.FromServer(member.X, member.Y, member.Z);
                var actor = world.Replicas.FindActor(WorldEntityKind.Player, member.Id);
                if (actor) position = actor.transform.position;
                var entry = (member.Id, member.Name, position);
                if (count == mapGroupMembers.Count) { mapGroupMembers.Add(entry); mapProjectionDirty = true; }
                else if (mapGroupMembers[count] != entry) { mapGroupMembers[count] = entry; mapProjectionDirty = true; }
                count++;
            }
            if (mapGroupMembers.Count > count)
            {
                mapGroupMembers.RemoveRange(count, mapGroupMembers.Count - count);
                mapProjectionDirty = true;
            }
            minimap.SetGroup(mapGroupMembers, state.WorldPosition, minimapRatio);
            UpdateNearbyMarkers(world, state, shinies);
        }

        readonly Dictionary<string, Texture2D> customMapIcons = new();
        Texture2D CustomMapIcon(string address)
        {
            if (string.IsNullOrEmpty(address)) return null;
            if (!customMapIcons.TryGetValue(address, out var texture))
                customMapIcons[address] = texture = Texture(address);
            return texture;
        }

        Texture2D NpcMapTexture(WorldNpcDefinition npc, NpcMissionStatus status, bool radarTarget = false)
        {
            if (status == NpcMissionStatus.None && CustomMapIcon(npc.MapIconAddress) is Texture2D texture)
                return texture;
            return MinimapIcon(NpcIcon(npc, status, radarTarget));
        }

        Texture2D MinimapIcon(int icon)
        {
            if (!minimapIcons.TryGetValue(icon, out var texture))
                minimapIcons[icon] = texture = Texture(MinimapIconRoute(icon));
            return texture;
        }

        internal static void CollectObjectiveEnemies(HashSet<int> enemies, WorldMissionDefinition rule,
            GameplayQuestState quest, IReadOnlyList<GameplayItemState> inventory, bool journal = false)
        {
            enemies.Clear();
            // RenderMinimap draws a single quest waypoint, separately from enemy radar.
            // Only objectives with no assigned destination need a nearby enemy as a fallback.
            if (rule == null || rule.IsTechnical || !journal && !rule.HasMapMarker || quest == null || rule.TaskId != quest.TaskId ||
                rule.WaypointNpc > 0 || rule.EndNpc > 0) return;
            for (int i = 0; i < rule.KillTypes.Length; i++)
            {
                int type = rule.KillTypes[i];
                if (type <= 0) continue;
                // PC_LOAD may reorder kills and omits enemies that only drop quest items.
                int remaining = rule.KillCounts[i];
                for (int slot = 0; slot < quest.KillNpcIds.Count; slot++)
                    if (quest.KillNpcIds[slot] == type) { remaining = quest.RemainingKillCounts[slot]; break; }
                if (remaining > 0 || rule.KillCounts[i] == 0 && !MissionRules.ObjectivesReady(quest, inventory))
                    enemies.Add(type);
            }
        }

        GameObject worldWaypoint;

        void UpdateWorldWaypoint(NetworkWorldController world, Vector3? point)
        {
            if (DetachedCameraActive) return;
            if (!point.HasValue)
            {
                if (worldWaypoint) UnityEngine.Object.Destroy(worldWaypoint);
                worldWaypoint = null;
                return;
            }
            if (!worldWaypoint)
            {
                worldWaypoint = NativeCombatEffect.Spawn(world.transform, GameplayMissionProgression.WaypointEffect,
                    GameplayMissionProgression.WaypointScale, false, world.View, -1, point.Value);
            }
            worldWaypoint.transform.position = point.Value;
        }

        internal static bool TryShinyMarker(ShinyInterest shiny, int map, Vector3 player, out Vector3 delta)
        {
            delta = default;
            if (shiny.Removed || shiny.Map != map || !shiny.Generated) return false;
            delta = WorldCoordinates.FromServer(shiny.X, shiny.Y, shiny.Z) - player;
            return delta.x * delta.x + delta.z * delta.z <= 150 * 150;
        }

        internal static bool TryDetectorMarker(ShinyInterest shiny, int map, Vector3 player, float ratio, out Vector2 offset)
        {
            offset = default;
            if (shiny.Removed || shiny.Map != map || shiny.Type == ProtocolShiny.WhiteCocoEgg) return false;
            offset = GameplayMinimap.Project(WorldCoordinates.FromServer(shiny.X, shiny.Y, shiny.Z) - player, ratio);
            return offset.sqrMagnitude < 74 * 74;
        }

        static bool EquipmentVendor(WorldNpcDefinition npc) =>
            npc is { IsVendor: true, MapIcon: >= 4 and <= 7, AmbientOnly: false, Hostile: false } &&
            string.IsNullOrEmpty(npc.MapIconAddress);

        // A mission can name several enemy types. Like the tracked waypoint, it gets
        // one direction, preferring live actors to the instance-wide map snapshot.
        sealed class CompassQuest
        {
            internal readonly HashSet<int> Types = new();
            internal readonly List<Vector3> Points = new();
            internal Vector3? Live;

            internal Vector3? Nearest(Vector3 player)
            {
                if (Live.HasValue) return Live;
                Vector3? nearest = null;
                float distance = float.PositiveInfinity;
                foreach (var point in Points)
                {
                    float d = (point - player).sqrMagnitude;
                    if (d >= distance) continue;
                    nearest = point;
                    distance = d;
                }
                return nearest;
            }
        }

        readonly List<CompassQuest> secondaryQuests = new();
        readonly List<(int id, int type, Vector3 position, int icon)> compassContacts = new();
        readonly HashSet<int> liveCompassContacts = new();
        bool compassQuestsDirty = true;
        int compassZone;
        bool compassInterior;

        static bool InInteriorBlock(Vector3 position) => CharacterLocations.InInteriorBlock(position);

        bool InCompassRegion(Vector3 point) => compassZone < 0 ||
            RetrobutionMapLayout.Zone(0, point) == compassZone && InInteriorBlock(point) == compassInterior;

        internal void PrepareCompassLocations(GameplayCompass compass, int zone)
        {
            RefreshMissionIcons();
            if (!compass.Visible) return;
            liveCompassContacts.Clear();
            bool interior = InInteriorBlock(session.Snapshot.WorldPosition);
            if (serverPlacements == null)
            {
                if (session.Snapshot.MapNumber == 0) LoadAuthoredPlacements();
                if (!presenceSent.HasValue && !mapSnapshotStarted && Time.unscaledTime > lastPresenceRequest + 3)
                    _ = RequestMapPresence();
            }
            var placements = serverPlacements ?? (session.Snapshot.MapNumber == 0 ? authoredPlacements : null);
            if (compassPlacements != placements)
            {
                compassPlacements = placements;
                compassQuestsDirty = true;
                recallPoints.Clear();
                compass.ClearShops();
                if (placements != null && zone >= 0)
                {
                    var npcs = WorldNpcCatalog.Load();
                    foreach (var entry in placements)
                    {
                        var npc = npcs.Find(entry.type);
                        if (npc?.Category == 17) recallPoints.Add(entry.position);
                        if (EquipmentVendor(npc)) compass.RecordVendor(npc.MapIcon, entry.position);
                    }
                }
            }
            if (compassQuestsDirty || compassZone != zone || compassInterior != interior)
            {
                compassZone = zone;
                compassInterior = interior;
                CacheCompassQuests();
            }
            foreach (var quest in secondaryQuests) quest.Live = null;
        }

        void CacheCompassQuests()
        {
            compassQuestsDirty = false;
            compassContacts.Clear();
            secondaryQuests.Clear();
            var state = session.Snapshot;
            var rules = WorldMissionCatalog.Load();
            foreach (var quest in state.RunningQuests)
            {
                var rule = rules.Find(quest.TaskId);
                if (rule == null || rule.IsTechnical || rule.MissionId == state.CurrentMissionId) continue;
                var target = new CompassQuest();
                int npc = rule.WaypointNpc > 0 ? rule.WaypointNpc : rule.EndNpc;
                if (npc > 0)
                {
                    // A ready contact already has the more specific question mark.
                    if (compassMissionIcons.GetValueOrDefault(npc) == NpcMissionStatus.TurnIn) continue;
                    target.Types.Add(npc);
                }
                else CollectObjectiveEnemies(target.Types, rule, quest, state.QuestInventory, journal: true);
                if (target.Types.Count > 0) secondaryQuests.Add(target);
            }
            if (compassPlacements == null) return;
            var catalog = WorldNpcCatalog.Load();
            foreach (var entry in compassPlacements)
            {
                if (!InCompassRegion(entry.position)) continue;
                if (compassMissionIcons.TryGetValue(entry.type, out var status) &&
                    catalog.Find(entry.type) is { } npc && NpcIcon(npc, status) is 15 or 16)
                    compassContacts.Add((entry.id, entry.type, entry.position, NpcIcon(npc, status)));
                foreach (var quest in secondaryQuests)
                    if (quest.Types.Contains(entry.type)) quest.Points.Add(entry.position);
            }
        }

        internal void AddLiveCompassContact(GameplayCompass compass, Vector3 player, int id, int type, Vector3 position, int icon)
        {
            // Until the first snapshot, authored waypoints have only an NPC type.
            // Once it arrives, replace only the matching instance, including moving NPCs.
            liveCompassContacts.Add(serverPlacements == null ? type : id);
            compass.Add(position - player, icon, MinimapIcon(icon));
        }

        internal void AddCompassQuests(GameplayCompass compass, Vector3 player)
        {
            foreach (var contact in compassContacts)
                if (!liveCompassContacts.Contains(contact.id == 0 ? contact.type : contact.id))
                    compass.Add(contact.position - player, contact.icon, MinimapIcon(contact.icon));
            foreach (var quest in secondaryQuests)
                if (quest.Nearest(player) is Vector3 position)
                    compass.Add(position - player, 16, MinimapIcon(16), secondary: true);
        }

        void UpdateNearbyMarkers(NetworkWorldController world, GameplayUiState state, IReadOnlyCollection<ShinyInterest> shinies)
        {
            // Project all markers from the same rendered frame, including between movement packets.
            Vector3 player = world.Player ? world.Player.position : state.WorldPosition;
            var compass = Hud.Compass;
            compass.Begin(cameraHeading, language);
            if (compass.Visible)
                foreach (var member in mapGroupMembers)
                    compass.Add(member.position - player, 17, MinimapIcon(17));
            int zone = CurrentMapZone();
            PrepareCompassLocations(compass, zone);
            Vector3? goal = null, recall = null;
            float nearestRecall = float.PositiveInfinity;
            void ConsiderRecall(Vector3 point)
            {
                float distance = (point - player).sqrMagnitude;
                if (distance >= nearestRecall) return;
                nearestRecall = distance;
                recall = point;
            }
            foreach (var actor in world.Replicas.Actors)
            {
                var npc = actor.Definition;
                var entity = actor.Entity;
                if (npc == null || entity.Kind != WorldEntityKind.Npc) continue;
                var status = actor.CanInteract ? missionIcons.GetValueOrDefault(entity.NpcType) : NpcMissionStatus.None;
                var overhead = actor.CanInteract ? overheadMissionIcons.GetValueOrDefault(entity.NpcType) : NpcMissionStatus.None;
                actor.SetMissionIcon(overhead, world.View, raceRunning);
                bool destination = entity.NpcType == objectiveNpcType ||
                    npc.Hostile && entity.MapIcon && objectiveEnemies.Contains(entity.NpcType);
                if (entity.Hidden || entity.Hp <= 0) continue;
                Vector3 position = actor.transform.position;
                bool onCompass = compass.Visible && entity.MapIcon && InCompassRegion(position);
                if (onCompass)
                    foreach (var quest in secondaryQuests)
                        if (quest.Types.Contains(entity.NpcType) && (!quest.Live.HasValue ||
                            (position - player).sqrMagnitude < (quest.Live.Value - player).sqrMagnitude))
                            quest.Live = position;
                if (npc.Hostile && !destination) continue;
                var offset = GameplayMinimap.Project(position - player, minimapRatio);
                bool visible = entity.MapIcon && offset.sqrMagnitude <= 65 * 65;
                if (onCompass && !npc.Hostile)
                {
                    var contact = actor.CanInteract ? compassMissionIcons.GetValueOrDefault(entity.NpcType) : NpcMissionStatus.None;
                    if (contact != NpcMissionStatus.None)
                        AddLiveCompassContact(compass, player, entity.Id, entity.NpcType, position, NpcIcon(npc, contact));
                    else if (!destination && npc.Category == 17) ConsiderRecall(position);
                    else if (!destination && NpcIcon(npc, contact) is > 0 and <= 34 &&
                        !(EquipmentVendor(npc) && compass.GroupedVendor(npc.MapIcon, position)))
                        compass.Add(position - player, NpcIcon(npc, contact), NpcMapTexture(npc, contact));
                }
                if (destination && (!goal.HasValue ||
                    (position - player).sqrMagnitude < (goal.Value - player).sqrMagnitude))
                    goal = position;
                if (!visible || destination && status == NpcMissionStatus.TurnIn) continue;
                int icon = NpcIcon(npc, status);
                if (icon is > 0 and <= 34) minimap.AddMarker(offset, NpcMapTexture(npc, status));
            }
            Vector3? treasure = null;
            if (state.HasBuff(MiniMapTreasureBuff))
            {
                // Other detectors share Bloo's condition but keep their original minimap markers.
                int active = session.Inventory.ActiveNanoId;
                bool detector = false;
                if (active > 0)
                    for (int i = 0; i < state.Nanos.Count; i++)
                        if (state.Nanos[i].Id == active)
                        {
                            detector = state.Nanos[i].SkillId is 26 or 74 or 248;
                            break;
                        }
                foreach (var shiny in shinies)
                    if (TryShinyMarker(shiny, world.MapNumber, player, out var delta))
                        treasure = delta;
                    else if (detector && TryDetectorMarker(shiny, world.MapNumber, player, minimapRatio, out var offset))
                        minimap.AddMarker(offset, MinimapIcon(ShinyMapIcon));
            }
            var live = objectiveEnemies.Count > 0 ? goal : null;
            if (liveEnemyGoal != live)
            {
                liveEnemyGoal = live;
                mapProjectionDirty = true;
            }
            // The server snapshot covers the current instance, even in a lair with no map artwork.
            if (HasMapObjective && !goal.HasValue && (zone >= 0 || compass.Visible))
            {
                if (serverPlacements == null && !presenceSent.HasValue && !mapSnapshotStarted &&
                    Time.unscaledTime > lastPresenceRequest + 3) _ = RequestMapPresence();
                goal = FindObjectivePoint(player, zone >= 0 && objectiveEnemies.Count > 0 ? zone : null);
            }
            if (zone >= 0)
            {
                for (int i = 0; i < savedMap.positions.Length; i++)
                {
                    if ((savedMap.occupied & (1 << i)) == 0) continue;
                    var p = savedMap.positions[i];
                    var point = new Vector3(p.x, 0, p.y);
                    if (RetrobutionMapLayout.Zone(0, point) != zone) continue;
                    var mark = GameplayMinimap.Waypoint(GameplayMinimap.Project(point - player, minimapRatio));
                    minimap.AddMarker(mark.offset, WaypointTexture(mark.edge ? 3 : 2, i), mark.angle);
                }
            }
            objectiveMarker = goal;
            UpdateWorldWaypoint(world, objectiveWaypoint ? goal : null);
            if (compass.Visible && zone >= 0)
            {
                compass.AddCarts(player, MinimapIcon(10));
                foreach (var point in recallPoints)
                    if (RetrobutionMapLayout.Zone(0, point) == zone) ConsiderRecall(point);
            }
            if (compass.Visible) AddCompassQuests(compass, player);
            FinishMapMarkers(world.Replicas, goal, recall, treasure, player);
        }

        internal void FinishMapMarkers(NetworkWorldEntities replicas, Vector3? goal, Vector3? recall, Vector3? treasure = null,
            Vector3? renderedPlayer = null)
        {
            var state = session.Snapshot;
            var player = renderedPlayer ?? state.WorldPosition;
            Vector2? goalOffset = null;
            // Draw the tracked destination in place of its question mark. All other
            // ready contacts keep their own markers when the selection changes.
            if (goal.HasValue)
            {
                var mark = GameplayMinimap.Waypoint(GameplayMinimap.Project(goal.Value - player, minimapRatio));
                goalOffset = mark.offset;
                minimap.AddMarker(mark.offset, MinimapIcon(mark.edge ? 3 : 2), mark.angle);
            }
            Vector3? radar = null;
            int radarIconId = RadarMapIcon;
            Texture2D radarIcon = null;
            if (state.RadarTarget is { } target)
            {
                // A marked mob may be outside the replicated area. Use its server
                // position until we can track the interpolated actor by instance ID.
                var actor = replicas.FindNpc(target.Id);
                if (!actor || actor.Entity is { Hidden: false, Hp: > 0 })
                {
                    radar = (actor ? actor.transform.position : target.Position) - player;
                    if (actor && actor.Definition is { } npc)
                    {
                        radarIconId = NpcIcon(npc, NpcMissionStatus.None, radarTarget: true);
                        radarIcon = NpcMapTexture(npc, NpcMissionStatus.None, radarTarget: true);
                    }
                    else radarIcon = MinimapIcon(RadarMapIcon);
                    minimap.AddMarker(GameplayMinimap.RadarOffset(radar.Value, minimapRatio, goalOffset), radarIcon);
                }
            }
            Texture2D treasureIcon = null;
            if (treasure.HasValue)
            {
                treasureIcon = MinimapIcon(ShinyMapIcon);
                var mark = GameplayMinimap.Waypoint(GameplayMinimap.Project(treasure.Value, minimapRatio));
                minimap.AddMarker(mark.offset, treasureIcon);
            }
            var compass = Hud.Compass;
            if (compass.Visible)
                compass.Finish(goal - player, MinimapIcon(2), recall - player, MinimapIcon(27), radar, radarIcon,
                    treasure, treasureIcon, radarIconId);
            minimap.FinishMarkers();
        }

        (int id, int type, Vector3 position)[] compassPlacements;
        readonly List<Vector3> recallPoints = new();
        readonly List<Vector3> objectivePoints = new();
        int cachedObjectiveNpc, cachedObjectiveMap;
        readonly HashSet<int> cachedEnemyTypes = new();
        (int id, int type, Vector3 position)[] cachedPlacements;

        internal Vector3? FindObjectivePoint(Vector3 player, int? zone = null)
        {
            if (!HasMapObjective) return null;
            if (liveEnemyGoal is Vector3 live && (!zone.HasValue || RetrobutionMapLayout.Zone(0, live) == zone.Value))
                return live;
            // A kill objective can lose one target type without changing task or NPC ID.
            // Refilter the snapshot only when the target set or placements change.
            if (cachedObjectiveNpc != objectiveNpcType || cachedPlacements != serverPlacements || cachedObjectiveMap != session.Snapshot.MapNumber ||
                !cachedEnemyTypes.SetEquals(objectiveEnemies))
            {
                cachedEnemyTypes.Clear();
                cachedEnemyTypes.UnionWith(objectiveEnemies);
                cachedObjectiveNpc = objectiveNpcType;
                cachedObjectiveMap = session.Snapshot.MapNumber;
                cachedPlacements = serverPlacements;
                objectivePoints.Clear();
                if (serverPlacements != null)
                    foreach (var entry in serverPlacements)
                        if (entry.type == objectiveNpcType || objectiveEnemies.Contains(entry.type))
                            objectivePoints.Add(entry.position);
                // Authored waypoints are only a fallback for explicit NPC destinations, never for mobs.
                if (cachedObjectiveMap == 0 && objectiveNpcType > 0 && objectivePoints.Count == 0 &&
                    (serverPlacements == null || presentNpcTypes.Contains(objectiveNpcType)))
                {
                    LoadAuthoredPlacements();
                    foreach (var entry in authoredPlacements)
                        if (entry.type == objectiveNpcType) objectivePoints.Add(entry.position);
                }
            }
            Vector3? closest = null;
            float distance = float.MaxValue;
            foreach (var position in objectivePoints)
            {
                if (cachedObjectiveMap == 0 && InInteriorBlock(position) != InInteriorBlock(player)) continue;
                if (zone.HasValue && RetrobutionMapLayout.Zone(0, position) != zone.Value) continue;
                float d = (position - player).sqrMagnitude;
                if (d >= distance) continue;
                distance = d;
                closest = position;
            }
            return closest;
        }

        void DrawMapContents(Rect draw)
        {
            if (mapMarkers == null) return;
            if (mapContentsDirty) RefreshMapItems();
            var player = session.Snapshot.WorldPosition;
            if (!mapProjectionDirty && paintedUv == mapUv && paintedPlayer == player) return;
            mapProjectionDirty = false; paintedUv = mapUv; paintedPlayer = player;
            int used = 0;
            void Mark(Vector3 point, int icon, string caption, Texture2D art = null, float angle = 0, int waypoint = -1, bool npc = false, int teammate = -1)
            {
                var p = RetrobutionMapLayout.Marker(point, mapUv, draw);
                if (teammate >= 0)
                {
                    var center = RetrobutionMapLayout.Marker(player, mapUv, draw);
                    p = center + GameplayMinimap.GroupOffset(p - center, teammate);
                }
                if (used == mapMarkerPool.Count)
                {
                    var next = CloneMapElement<Image>(mapMarkerTemplate, "marker");
                    mapMarkers.Add(next);
                    mapMarkerPool.Add(next);
                }
                var mark = mapMarkerPool[used++]; mark.image = art ? art : Texture(MapIconRoute(icon)); mark.tooltip = caption;
                mark.userData = waypoint;
                mark.EnableInClassList(MapNpcMarkerClass, npc);
                SetMapVisible(mark, true);
                mark.style.left = p.x; mark.style.top = p.y; mark.style.rotate = new Rotate(new Angle(angle));
            }
            if (mapZone >= 0)
            {
                foreach (var entry in mapItems)
                {
                    if (!mapUv.Contains(new Vector2(entry.position.x, entry.position.z) / 8192)) continue;
                    int icon = entry.icon;
                    if (!MapIconEnabled(icon, savedMap.filters))
                    {
                        if (icon == entry.serviceIcon || !MapIconEnabled(entry.serviceIcon, savedMap.filters)) continue;
                        icon = entry.serviceIcon;
                    }
                    Mark(entry.position, icon, entry.name, icon == entry.serviceIcon ? CustomMapIcon(entry.customArt) : null, npc: true);
                }
                void Waypoint(Vector2 point, string caption, int slot)
                {
                    var clipped = new Vector2(Mathf.Clamp(point.x, mapUv.xMin, mapUv.xMax), Mathf.Clamp(point.y, mapUv.yMin, mapUv.yMax));
                    bool edge = point != clipped;
                    float angle = edge ? Mathf.Atan2(-(clipped.y - mapUv.center.y) / mapUv.height, (clipped.x - mapUv.center.x) / mapUv.width) * 180 / 3.14f + 90 : 0;
                    int icon = edge ? 3 : 2;
                    Texture2D art = null;
                    if (slot >= 0) art = WaypointTexture(icon, slot);
                    // The default map dot includes a 1. Multiple spawns of the same type share one objective.
                    else if (!edge && objectiveEnemies.Count <= 1) art = MinimapIcon(icon);
                    Mark(new Vector3(clipped.x * 8192, 0, clipped.y * 8192), icon, caption, art, angle, slot);
                }
                if (HasMapObjective && MapIconEnabled(15, savedMap.filters) &&
                    FindObjectivePoint(player, mapZone) is Vector3 goal)
                    Waypoint(new Vector2(goal.x, goal.z) / 8192, trackedObjective?.Title, -2);
                for (int i = 0; i < savedMap.positions.Length; i++)
                    if ((savedMap.occupied & (1 << i)) != 0)
                        Waypoint(savedMap.positions[i] / 8192, LocalizationCatalog.Lookup("ui.world_map.custom_waypoint", language)
                            .Substitute("{number}", (i + 1).ToString()), i);
                for (int i = 0; i < mapGroupMembers.Count; i++)
                {
                    var member = mapGroupMembers[i];
                    if (mapUv.Contains(new Vector2(member.position.x, member.position.z) / 8192))
                        Mark(member.position, 17, member.name, teammate: i);
                }
            }
            for (int i = used; i < mapMarkerPool.Count; i++) SetMapVisible(mapMarkerPool[i], false);
        }
        void ChangeWaypoint(Vector2 point)
        {
            var hit = mapMarkerPool.LastOrDefault(m => !m.ClassListContains(MapHiddenClass) && m.userData is int id && id >= 0 && m.layout.Contains(point));
            if (hit != null)
            {
                savedMap.occupied &= ~(1 << (int)hit.userData);
                playSound?.Invoke("scroll_down");
            }
            else
            {
                if (!RetrobutionMapLayout.TryMapPoint(point, MapDrawRect, mapTarget, out var normalized)) return;
                if (savedMap.occupied == 63)
                {
                    playSound?.Invoke("action_failure01");
                    return;
                }
                int color = 0; while ((savedMap.occupied & (1 << color)) != 0) color++;
                savedMap.positions[color] = normalized * 8192;
                savedMap.occupied |= 1 << color;
                playSound?.Invoke("select_color");
            }
            HideMapTooltip();
            StoreMapPreferences(); DrawMap();
        }
        internal Texture2D WaypointTexture(int icon, int color)
        {
            if (waypointArt.TryGetValue((icon, color), out var texture)) return texture;
            var source = Texture(MapIconRoute(icon)); if (!source) return null;
            var rt = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(source, rt); RenderTexture.active = rt;
                texture = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
                texture.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                var pixels = texture.GetPixelData<Color32>(0);
                float hue = WaypointHues[color] / 360f;
                // Match GetPixels/SetPixels rounding. The Color32 cast rounds half values to even.
                const float channelScale = 1f / 255f;
                static byte ToByte(float value) => (byte)Mathf.FloorToInt(value * 255f + .5f);
                for (int i = 0; i < pixels.Length; i++)
                {
                    var original = pixels[i];
                    var rgb = new Color(original.r * channelScale, original.g * channelScale, original.b * channelScale);
                    Color.RGBToHSV(rgb, out _, out float saturation, out float value);
                    var tinted = Color.HSVToRGB(hue, saturation, value);
                    pixels[i] = new Color32(ToByte(tinted.r), ToByte(tinted.g), ToByte(tinted.b), original.a);
                }
                texture.Apply(false, true);
                waypointArt[(icon, color)] = texture;
                return texture;
            }
            catch
            {
                if (texture) UnityEngine.Rendering.CoreUtils.Destroy(texture);
                throw;
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(rt); }
        }
    }
}
