using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FFOne.Content;

namespace FFOne.World
{
    public sealed class TravelLocation
    {
        public int Id, Npc, Type, X, Y, Z, Icon;
        public string Name;
        public bool IsFuture;
    }
    public sealed class TravelTrip { public int Id, Npc, Type, From, To, Cost; }
    public sealed class NpcWarp
    {
        public int Id, Npc, Map, X, Y, Z, Level, Task, RequiredType, RequiredItem, ConsumedType, ConsumedItem, Cost;
        public bool Group;
        public string Name;
    }
    public sealed class CrocOdds { public int LooksCost, StatsCost; public float Base; public float[] Rarity; }
    /// <summary>Source XDT IDs and server map-square links. Templates can share geometry while retaining distinct map identities.</summary>
    public sealed class WorldTravelCatalog
    {
        public readonly List<TravelLocation> Locations = new();
        public readonly List<TravelTrip> Trips = new();
        public readonly List<NpcWarp> Warps = new();
        public readonly Dictionary<int, (int X, int Z)> Maps = new();
        public readonly HashSet<int> EpisodeMaps = new();
        internal readonly Dictionary<int, string> InfectedZones = new();
        public readonly HashSet<int> LairMaps = new();
        public readonly Dictionary<int, CrocOdds> Croc = new();

        // WarpOk carries the accepted coordinates, but no route ID.
        internal bool IsFosterDoor(int x, int y, int z) =>
            Warps.Any(w => w.Id is 295 or 296 && w.X == x && w.Y == y && w.Z == z);

        static WorldTravelCatalog cached;
        public static WorldTravelCatalog Load() => cached ??= ContentAssets.Read<NativeDataDocument, WorldTravelCatalog>(NativeData.Resource("data/tables/xdt"), Read);
        public static WorldTravelCatalog Read(NativeDataDocument d)
        {
            var c = new WorldTravelCatalog();
            IEnumerable<int> Rows(int n) => n < 0 ? Array.Empty<int>() : d.Children(n);
            var fields = new NativeDataDocument.RowReader(d);
            int Child(int n, string key) => fields.Child(n, key);
            string Text(int n, string key) { int i = Child(n, key); return i < 0 ? "" : d.Nodes[i].Value ?? ""; }
            int N(int n, string key) => int.TryParse(Text(n, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
            float F(int n, string key) => float.TryParse(Text(n, key), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : 0;
            int t = Child(0, "m_pTransportationTable");
            var transportIcons = Rows(Child(t, "m_pTransIcon")).ToArray();
            foreach (int type in new[] { 1, 2 })
            {
                var names = Rows(Child(t, type == 1 ? "m_pTransportationWarpString" : "m_pBroomstickString")).ToArray();
                foreach (int r in Rows(Child(t, type == 1 ? "m_pTransportationWarpLocation" : "m_pBroomstickLocation")))
                {
                    int id = N(r, "m_iLocationID"); if (id <= 0) continue;
                    int icon = N(r, "m_iIcon");
                    c.Locations.Add(new TravelLocation { Id = id, Type = type, Npc = N(r, "m_iNPCID"), X = N(r, "m_iXpos"), Y = N(r, "m_iYpos"), Z = N(r, "m_iZpos"), Icon = icon >= 0 && icon < transportIcons.Length ? N(transportIcons[icon], "m_iIconNumber") : -1,
                        Name = id < names.Length ? Text(names[id], "m_pstrLocationName") : id.ToString(),
                        IsFuture = N(r, "m_iZone") == 1 });
                }
            }
            foreach (int r in Rows(Child(t, "m_pTransportationData")))
                if (N(r, "m_iVehicleID") > 0 && N(r, "m_iMoveType") is 1 or 2)
                    c.Trips.Add(new TravelTrip { Id = N(r, "m_iVehicleID"), Npc = N(r, "m_iNPCID"), Type = N(r, "m_iMoveType"), From = N(r, "m_iStartLocation"), To = N(r, "m_iEndLocation"), Cost = N(r, "m_iCost") });
            t = Child(0, "m_pInstanceTable"); var warpNames = Rows(Child(t, "m_pWarpNameData")).ToArray();
            foreach (int r in Rows(Child(t, "m_pInstanceData")))
            {
                int id = N(r, "m_iInstanceNameID");
                c.Maps[id] = (N(r, "m_iZoneX"), N(r, "m_iZoneY"));
                string name = id >= 0 && id < warpNames.Length ? Text(warpNames[id], "m_pstrNameString").Trim() : "";
                if (name.IndexOf("lair", StringComparison.OrdinalIgnoreCase) >= 0) c.LairMaps.Add(id);
                bool episode = N(r, "m_iIsEP") > 0;
                if (episode) c.EpisodeMaps.Add(id);
                // The non-racing versions of KND Training Ground and Sweet Revenge
                // have no EP number. Their XDT warp names still identify them.
                if (episode || name.EndsWith(" Infected Zone", StringComparison.OrdinalIgnoreCase))
                    c.InfectedZones[id] = name;
            }
            foreach (int r in Rows(Child(t, "m_pWarpData")))
            {
                int id = N(r, "m_iWarpNumber"); if (id <= 0) continue;
                // Warp names belong to destination instances. The route number only identifies the request.
                int map = N(r, "m_iToMapNum");
                string name = map > 0 && map < warpNames.Length ? Text(warpNames[map], "m_pstrNameString").Trim() : "";
                c.Warps.Add(new NpcWarp { Id = id, Npc = N(r, "m_iNpcNumber"), Map = map, X = N(r, "m_iToX"), Y = N(r, "m_iToY"), Z = N(r, "m_iToZ"),
                    Level = N(r, "m_iLimit_Level"), Task = N(r, "m_iLimit_TaskID"), RequiredType = N(r, "m_iLimit_ItemType"), RequiredItem = N(r, "m_iLimit_ItemID"),
                    ConsumedType = N(r, "m_iLimit_UseItemType"), ConsumedItem = N(r, "m_iLimit_UseItemID"), Cost = N(r, "m_iCost"), Group = N(r, "m_iWarpGroupType") != 0,
                    Name = name == "Unknown Warp (Please fill in)" ? "" : name });
            }
            foreach (int r in Rows(Child(Child(0, "m_pCombiningTable"), "m_pCombiningData")))
                c.Croc[N(r, "m_iLevelGap")] = new CrocOdds { LooksCost = N(r, "m_iLookConstant"), StatsCost = N(r, "m_iStatConstant"), Base = F(r, "m_fLevelGapStandard") / 100,
                    Rarity = new[] { F(r, "m_fSameGrade"), F(r, "m_fOneGrade"), F(r, "m_fTwoGrade"), F(r, "m_fThreeGrade") }.Select(v => v / 100).ToArray() };
            return c;
        }
    }
}
