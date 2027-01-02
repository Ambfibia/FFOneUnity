using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.Editor
{
    internal sealed class PlacementLocation
    {
        internal readonly WorldTileReference Tile;
        internal readonly int Map;
        internal readonly string Name;

        internal PlacementLocation(WorldTileReference tile, int map = 0, string name = "")
        {
            Tile = tile;
            Map = map;
            Name = Map == 0 ? tile.Id : $"{map} · {name}  ({tile.Id})";
        }

        internal bool Contains(Vector3 point) =>
            point.x >= Tile.Minimum.x && point.x < Tile.Maximum.x &&
            point.z >= Tile.Minimum.z && point.z < Tile.Maximum.z;
    }

    internal sealed class PlacementData
    {
        internal readonly List<PlacementLocation> World;
        internal readonly List<PlacementLocation> Instances = new();
        internal readonly Dictionary<int, string> Names = new();
        internal readonly Dictionary<int, JToken> Characters = new();
        internal readonly HashSet<int> Hostiles = new();
        readonly HashSet<int> linkedPlacements = new();
        readonly JObject actors, mobs, groups;
        readonly JArray missions, warps;
        readonly Dictionary<int, int> taskMaps;
        int nextActor, nextMob;
        // Each RustyFusion spawn table has a separate network ID range.
        const int PlacementKeyLimit = 1_000_000;

        internal PlacementData(WorldTileReference[] tiles, JObject xdt, JToken npcTable, JToken mobTable, JToken paths)
        {
            World = tiles.OrderBy(t => t.Id).Select(t => new PlacementLocation(t)).ToList();
            var instances = xdt["m_pInstanceTable"];
            var titles = (JArray)instances["m_pWarpNameData"];
            foreach (var row in instances["m_pInstanceData"])
            {
                int id = (int)row["m_iInstanceNameID"];
                if (id <= 0) continue;
                var cell = tiles.SingleOrDefault(t => t.X == (int)row["m_iZoneX"] && t.Z == (int)row["m_iZoneY"]);
                if (cell == null) throw new InvalidDataException($"Нет сцены для инстанса {id}.");
                string title = id < titles.Count ? (string)titles[id]["m_pstrNameString"] : "";
                Instances.Add(new PlacementLocation(cell, id, title));
            }

            var npc = xdt["m_pNpcTable"];
            var names = (JArray)npc["m_pNpcStringData"];
            foreach (var row in npc["m_pNpcData"])
            {
                int id = (int)row["m_iNpcNumber"];
                if (id <= 0) continue;
                int name = (int)row["m_iNpcName"];
                string text = name >= 0 && name < names.Count ? (string)names[name]["m_strName"] : "";
                if ((int)row["m_iTeam"] == 2) Hostiles.Add(id);
                string kind = Hostiles.Contains(id) ? "Моб" : (int?)row["m_iHNpc"] > 0 ? "HNPC" : "NPC";
                Names.Add(id, $"{kind} · {text?.Trim()}");
                Characters.Add(id, row);
            }

            actors = (JObject)npcTable["NPCs"];
            mobs = (JObject)mobTable["mobs"];
            groups = (JObject)mobTable["groups"];
            nextActor = NextKey(actors);
            nextMob = NextKey(mobs);
            missions = (JArray)xdt["m_pMissionTable"]["m_pMissionData"];
            warps = (JArray)instances["m_pWarpData"] ?? new JArray();
            taskMaps = missions.ToDictionary(task => (int)task["m_iHTaskID"], task => (int)task["m_iRequireInstanceID"]);
            // Both paths and staged missions use authored NPC IDs (the placement key plus one).
            foreach (var path in ((JObject)paths["npc"]).Properties().Select(p => p.Value))
                if (path["aNPCIDs"] is JArray ids) linkedPlacements.UnionWith(ids.Values<int>());
            foreach (var stage in missions.Select(m => m["_ffoneMissionStage"]).OfType<JObject>())
            {
                foreach (var route in stage.SelectTokens("['before','after'][*].npc_id"))
                    linkedPlacements.Add((int)route);
                foreach (var id in stage.SelectTokens("visibility[*].npc_ids[*]"))
                    linkedPlacements.Add((int)id);
            }
        }

        static int NextKey(JObject table)
        {
            int largest = table.Properties().Select(p => int.Parse(p.Name, CultureInfo.InvariantCulture)).DefaultIfEmpty(-1).Max();
            return Math.Max(checked(largest + 1), (int?)table.Root["iNextPlacementKey"] ?? 0);
        }

        internal void PreservePlacementKeys()
        {
            // Removing the highest key would otherwise give a different character
            // its ID on the next editor session. Keep each file independent.
            if (nextActor > NextKey(actors)) actors.Root["iNextPlacementKey"] = nextActor;
            if (nextMob > NextKey(mobs)) mobs.Root["iNextPlacementKey"] = nextMob;
        }

        internal IEnumerable<KeyValuePair<int, string>> Tasks(int map, int type = 0)
        {
            var gates = warps.Where(w => type == 0 ? (int)w["m_iToMapNum"] == map : (int)w["m_iNpcNumber"] == type)
                .Select(w => (int)w["m_iLimit_TaskID"]).Where(id => id > 0).ToHashSet();
            foreach (var row in missions)
            {
                int task = (int)row["m_iHTaskID"];
                if (task <= 0) continue;
                int required = taskMaps[task];
                // RustyFusion also verifies arrival at the next task's instance for GotoLocation.
                int arrival = required;
                if (arrival == 0 && (int?)row["m_iHTaskType"] == 2)
                    taskMaps.TryGetValue((int)row["m_iSUOutgoingTask"], out arrival);
                bool gate = gates.Contains(task);
                if (type == 0)
                {
                    if (map == 0 || !gate && arrival != map) continue;
                }
                else
                {
                    if (required != 0 && required != map) continue;
                    bool target = (arrival == 0 || arrival == map) &&
                        ((int)row["m_iHTerminatorNPCID"] == type || (int?)row["m_iSTGrantWayPoint"] == type);
                    if (!gate && !target && (int)row["m_iHNPCID"] != type && (int)row["m_iCSUDEFNPCID"] != type &&
                        !row["m_iCSUEnemyID"].Values<int>().Contains(type)) continue;
                }
                string suffix = gate ? " · вход" : arrival != required ? " · прибытие" : "";
                yield return new KeyValuePair<int, string>(task, $"Задание {row["m_iHMissionID"]}{suffix}");
            }
        }

        internal IEnumerable<JObject> Rows(PlacementLocation location)
        {
            foreach (var table in new[] { actors, mobs, groups })
            foreach (var row in table.Properties().Select(p => (JObject)p.Value))
            {
                // Different maps often share one scene. Geometry alone cannot identify a spawn.
                if (((int?)row["iMapNum"] ?? 0) != location.Map) continue;
                if (location.Map != 0 || location == WorldLocation(Position(row))) yield return row;
            }
        }

        PlacementLocation WorldLocation(Vector3 point)
        {
            // Some authored actors are on overflow geometry beyond the 170 scene rectangles.
            return World.FirstOrDefault(l => l.Contains(point)) ??
                World.OrderBy(l => l.Tile.DistanceSquared(point)).First();
        }

        internal static string Key(JObject row) => ((JProperty)row.Parent).Name;
        internal bool Linked(JObject row) => row.Parent.Parent == actors &&
            linkedPlacements.Contains(checked(int.Parse(Key(row), CultureInfo.InvariantCulture) + 1));

        // RustyFusion truncates the original fractional centimetres toward zero, even below sea level.
        static int Truncate(JToken value) => checked((int)(double)value);
        internal static Vector3 Position(JObject row) =>
            WorldCoordinates.FromServer(Truncate(row["iX"]), Truncate(row["iY"]), Truncate(row["iZ"]));
        internal static float Heading(JObject row) => WorldCoordinates.FromServerHeading(Truncate(row["iAngle"]));

        internal bool Move(PlacementLocation location, JObject row, Vector3 position)
        {
            if (!float.IsFinite(position.x) || !float.IsFinite(position.y) || !float.IsFinite(position.z) ||
                Mathf.Abs(position.y) > 10000) return false;
            var point = WorldCoordinates.ToServer(position);
            // Preserve untouched fractional axes and avoid a one-centimetre drift when dragging.
            bool existing = row["iX"] != null;
            var previous = existing ? Position(row) : position;
            if (existing)
            {
                if (previous.x == position.x) point.x = Truncate(row["iX"]);
                if (previous.z == position.z) point.y = Truncate(row["iY"]);
                if (previous.y == position.y) point.z = Truncate(row["iZ"]);
            }
            var actual = WorldCoordinates.FromServer(point.x, point.y, point.z);
            if (!location.Contains(actual) && (location.Map != 0 || !existing ||
                location.Contains(previous) || WorldLocation(actual) != location)) return false;
            if (row["iX"] == null || Truncate(row["iX"]) != point.x) row["iX"] = point.x;
            if (row["iY"] == null || Truncate(row["iY"]) != point.y) row["iY"] = point.y;
            if (row["iZ"] == null || Truncate(row["iZ"]) != point.z) row["iZ"] = point.z;
            return true;
        }

        internal JObject Add(PlacementLocation location, int type, Vector3 position)
        {
            if (!Names.ContainsKey(type)) throw new InvalidDataException($"В XDT нет NPC {type}.");
            var row = new JObject { ["iAngle"] = 0, ["iNPCType"] = type };
            if (location.Map != 0) row["iMapNum"] = location.Map;
            if (!Move(location, row, position)) return null;
            bool mob = Hostiles.Contains(type);
            if (!mob)
                while (linkedPlacements.Contains(checked(nextActor + 1))) nextActor++;
            if ((mob ? nextMob : nextActor) >= PlacementKeyLimit)
                throw new InvalidDataException("Закончились свободные номера размещений в таблице.");
            int key = checked(mob ? nextMob++ : nextActor++);
            (mob ? mobs : actors).Add(key.ToString(CultureInfo.InvariantCulture), row);
            return row;
        }

        internal void Remove(JObject row)
        {
            if (Linked(row)) throw new InvalidOperationException("Расстановка используется путём или этапом задания.");
            row.Parent.Remove();
        }
    }
}
