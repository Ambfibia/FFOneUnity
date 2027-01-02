using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FFOne.UI;
using Newtonsoft.Json;
using UnityEngine;
using Location = FFOne.UI.CharacterLocations.Location;

namespace FFOne.World
{
    internal sealed class WindDistribution
    {
        internal const int Levels = 11;
        internal static readonly WindDistribution Default = new(new[] { 15m, 25.4m, 30m, 23m, 3m, 2m, 1m, .5m, .1m, 0m, 0m });
        readonly decimal[] percentages;
        internal decimal this[int level] => percentages[level];

        internal WindDistribution(decimal[] values)
        {
            if (values?.Length != Levels) throw new InvalidDataException();
            decimal total = 0;
            foreach (decimal value in values)
            {
                if (!Valid(value)) throw new InvalidDataException();
                total += value;
            }
            if (total != 100) throw new InvalidDataException();
            percentages = (decimal[])values.Clone();
        }

        // The weather lottery uses a thousand tickets. Keep the 0.1% step exact on disk and in the editor.
        static bool Valid(decimal value) => value >= 0 && value <= 100 && decimal.Round(value, 1) == value;

        internal static bool TryPercent(string text, out decimal value) =>
            decimal.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value) && Valid(value);

        internal int StrengthFor(int ticket)
        {
            for (int level = 0; level < Levels; level++)
            {
                ticket -= (int)(percentages[level] * 10);
                if (ticket < 0) return level;
            }
            return 0;
        }

        internal static IEnumerable<Location> Locations()
        {
            foreach (var district in CharacterLocations.Districts) yield return district;
            foreach (var map in WorldTravelCatalog.Load().InfectedZones.Keys) yield return Resolve(map, default);
        }

        internal static Location Resolve(int map, Vector3 position)
        {
            if (map == 0) return CharacterLocations.ResolveWorld(position);
            return WorldTravelCatalog.Load().InfectedZones.TryGetValue(map, out var name)
                ? new Location { Zone = "Infected Zones", District = name, Map = map } : null;
        }

        // Different infected zones can share a name and a district's world coordinates.
        internal static string FilePath(string directory, Location place) =>
            Path.Combine(directory, "WindSettings", place.Zone,
                (place.Map == 0 ? place.District : place.Map.ToString(CultureInfo.InvariantCulture)) + ".json");

        internal static WindDistribution Load(string path, out string error)
        {
            error = null;
            try
            {
                if (!File.Exists(path)) return Default;
                if (new FileInfo(path).Length > 4096) throw new InvalidDataException();
                return new WindDistribution(JsonConvert.DeserializeObject<decimal[]>(File.ReadAllText(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or OverflowException)
            {
                error = ex.Message;
                return Default;
            }
        }

        internal void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonConvert.SerializeObject(percentages, Formatting.Indented));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
