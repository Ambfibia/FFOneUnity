using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace FFOne.Editor
{
    // Only map objects enter this library. Character IDs and their placement belong to the NPC/XDT tools.
    public static class EnvironmentAssetRules
    {
        public const string Root = "Assets/Environment";
        public const string CompleteTrees = Root + "/Vegetation/Trees/Complete/";
        public static readonly string[] Categories = {
            "Vegetation/Trees", "Vegetation/Shrubs", "Vegetation/Grass", "Vegetation/Flowers", "Vegetation/Vines", "Vegetation/Cacti", "Vegetation/Deadwood",
            "Geology/Rocks", "Geology/Cliffs", "Geology/Islands", "Geology/Ground",
            "Buildings/Residential", "Buildings/Shops", "Buildings/Civic", "Buildings/Industrial", "Buildings/Landmarks", "Buildings/TemporaryStructures",
            "Architecture/Walls", "Architecture/Roofs", "Architecture/Doors", "Architecture/Windows", "Architecture/Floors", "Architecture/Stairs", "Architecture/Columns", "Architecture/BuildingParts",
            "Infrastructure/Roads", "Infrastructure/Bridges", "Infrastructure/Fences", "Infrastructure/Railways", "Infrastructure/Pipes", "Infrastructure/Power", "Infrastructure/Platforms", "Infrastructure/Ziplines",
            "StreetFurniture/Benches", "StreetFurniture/Seating", "StreetFurniture/Tables", "StreetFurniture/Lights", "StreetFurniture/BusStops", "StreetFurniture/Bins", "StreetFurniture/Hydrants", "StreetFurniture/Signs", "StreetFurniture/Planters",
            "Props/Containers", "Props/Industrial", "Props/Household", "Props/Decoration", "Props/Statues", "Props/Graves", "Props/Sports", "Props/Equipment", "Props/Fossils", "Props/Quest", "Props/Specimens", "Props/WaterSafety",
            "Vehicles/Cars", "Vehicles/Buses", "Vehicles/Trucks", "Vehicles/Boats", "Vehicles/Aircraft", "Vehicles/Trains", "Vehicles/Construction", "Vehicles/Personal", "Vehicles/Spacecraft",
            "Attractions/Rides", "Attractions/Stages", "Attractions/CourseMarkers", "Attractions/ObstacleCourses", "Water/Surfaces", "Water/Fountains", "Water/Waterfalls",
            "Special/Interactive", "Special/Animated", "Technical/Collision", "Technical/Effects", "Technical/Skydomes", "Review/Unclassified"
        };

        public static bool IsEnvironment(string identity) => identity != null && identity.Replace('\\', '/').StartsWith("objects/", StringComparison.Ordinal);
        public static bool IsCollider(string path) => Regex.IsMatch(path, @"_Collider[0-9]*\.prefab$");
        public static string Classify(string identity, string prefabPath)
        {
            if (!IsEnvironment(identity)) throw new ArgumentException("Only map objects belong in the environment library.", nameof(identity));
            if (!prefabPath.StartsWith(Root + "/", StringComparison.Ordinal)) return "Review/Unclassified";
            var parts = prefabPath.Split('/');
            if (parts.Length < 5) return "Review/Unclassified";
            if (IsCollider(prefabPath)) return "Technical/Collision";

            // The library keeps its authored filters when related prefabs share a single folder.
            string category = parts[2] switch
            {
                "Structures" => "Architecture/" + parts[3],
                "Interactive" => "Special/Interactive",
                "Effects" => "Technical/Effects",
                "Sky" => "Technical/Skydomes",
                _ => parts[2] + "/" + parts[3]
            };
            return Categories.Contains(category) ? category : "Review/Unclassified";
        }
    }
}
