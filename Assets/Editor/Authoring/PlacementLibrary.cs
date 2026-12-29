using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Entry = FFOne.Editor.EnvironmentLibrary.Entry;

namespace FFOne.Editor
{
    internal sealed class PlacementLibrary
    {
        internal enum Tab { All, Buildings, City, Nature, Props, Vehicles, Other, Npcs }

        internal sealed class Card
        {
            public readonly Entry[] Variants;
            public readonly Tab Section;
            public readonly AuthoringRow Row;
            public string Category => Variants[0].Category;

            public Card(int index, Entry[] variants)
            {
                Variants = variants;
                Section = SectionFor(Category);
                var name = variants[0].Name;
                if (variants.Length > 1) name += $"   ×{variants.Length}";
                string terms = string.Join(" ", variants.Select(e => $"{e.Name} {e.Family} {e.Identity}"));
                Row = new AuthoringRow(name, new JValue(index), $"{Category} {Title(Category)} {terms}");
            }
        }

        readonly List<Card> cards = new();
        readonly Dictionary<string, Entry> prefabs = new(StringComparer.Ordinal);
        public Card this[AuthoringRow row] => cards[(int)row.Value];

        public Entry FindPrefab(string guid) => prefabs.GetValueOrDefault(guid);

        public PlacementLibrary(EnvironmentLibrary library)
        {
            // Assemblies retain their authoring colliders. Keep individual parts searchable as well.
            var groups = library.CompoundEntries.Concat(library.Entries)
                .GroupBy(e => (e.Category, string.IsNullOrEmpty(e.CardKey) ? e.Identity : e.CardKey))
                .OrderBy(g => g.Key.Category.StartsWith("Technical/", StringComparison.Ordinal))
                .ThenBy(g => g.First().Name, StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                var card = new Card(cards.Count, group.ToArray());
                cards.Add(card);
                foreach (var entry in card.Variants)
                {
                    string guid = PrefabGuid(entry);
                    if (!string.IsNullOrEmpty(guid)) prefabs.TryAdd(guid, entry);
                }
            }
        }

        public IEnumerable<Card> Browse(Tab tab, string category = null) =>
            cards.Where(c => (tab == Tab.All || c.Section == tab) && (category == null || category == c.Category));

        public static string PrefabGuid(Entry entry) =>
            string.IsNullOrEmpty(entry.AssemblyGuid) ? entry.PrefabGuid : entry.AssemblyGuid;

        static Tab SectionFor(string category) => category.Split('/')[0] switch
        {
            "Architecture" or "Buildings" => Tab.Buildings,
            "Infrastructure" or "StreetFurniture" or "Attractions" => Tab.City,
            "Vegetation" or "Geology" or "Water" => Tab.Nature,
            "Props" => Tab.Props,
            "Vehicles" => Tab.Vehicles,
            _ => Tab.Other
        };

        public static string Title(string category) => category switch
        {
            "Architecture/BuildingParts" => "Части зданий", "Architecture/Columns" => "Колонны",
            "Architecture/Doors" => "Двери", "Architecture/Floors" => "Полы", "Architecture/Roofs" => "Крыши",
            "Architecture/Stairs" => "Лестницы", "Architecture/Walls" => "Стены", "Architecture/Windows" => "Окна",
            "Buildings/Civic" => "Общественные здания", "Buildings/Industrial" => "Промышленные здания",
            "Buildings/Landmarks" => "Достопримечательности", "Buildings/Residential" => "Дома",
            "Buildings/Shops" => "Магазины", "Buildings/TemporaryStructures" => "Временные постройки",
            "Attractions/CourseMarkers" => "Метки трассы", "Attractions/ObstacleCourses" => "Полосы препятствий",
            "Attractions/Rides" => "Аттракционы", "Attractions/Stages" => "Сцены",
            "Infrastructure/Bridges" => "Мосты", "Infrastructure/Fences" => "Ограждения",
            "Infrastructure/Pipes" => "Трубы", "Infrastructure/Platforms" => "Платформы",
            "Infrastructure/Power" => "Электросети", "Infrastructure/Railways" => "Железные дороги",
            "Infrastructure/Roads" => "Дороги", "Infrastructure/Ziplines" => "Тросы",
            "StreetFurniture/Benches" => "Скамейки", "StreetFurniture/Bins" => "Урны",
            "StreetFurniture/BusStops" => "Остановки", "StreetFurniture/Hydrants" => "Гидранты",
            "StreetFurniture/Lights" => "Фонари", "StreetFurniture/Planters" => "Вазоны",
            "StreetFurniture/Seating" => "Сиденья", "StreetFurniture/Signs" => "Знаки", "StreetFurniture/Tables" => "Столы",
            "Geology/Cliffs" => "Скалы", "Geology/Ground" => "Рельеф", "Geology/Islands" => "Острова",
            "Geology/Rocks" => "Камни", "Vegetation/Cacti" => "Кактусы", "Vegetation/Deadwood" => "Сухостой",
            "Vegetation/Flowers" => "Цветы", "Vegetation/Grass" => "Трава", "Vegetation/Shrubs" => "Кусты",
            "Vegetation/Trees" => "Деревья", "Vegetation/Vines" => "Лианы", "Water/Fountains" => "Фонтаны",
            "Water/Surfaces" => "Вода", "Water/Waterfalls" => "Водопады",
            "Props/Containers" => "Контейнеры", "Props/Decoration" => "Украшения", "Props/Equipment" => "Снаряжение",
            "Props/Fossils" => "Окаменелости", "Props/Graves" => "Могилы", "Props/Household" => "Бытовые предметы",
            "Props/Industrial" => "Оборудование", "Props/Quest" => "Предметы заданий", "Props/Specimens" => "Образцы",
            "Props/Sports" => "Спорт", "Props/Statues" => "Статуи", "Props/WaterSafety" => "Спасательные средства",
            "Vehicles/Aircraft" => "Авиация", "Vehicles/Boats" => "Суда", "Vehicles/Buses" => "Автобусы",
            "Vehicles/Cars" => "Машины", "Vehicles/Construction" => "Спецтехника", "Vehicles/Personal" => "Личный транспорт",
            "Vehicles/Spacecraft" => "Космические корабли", "Vehicles/Trains" => "Поезда", "Vehicles/Trucks" => "Грузовики",
            "Special/Interactive" => "Интерактивные объекты", "Special/Animated" => "Анимация",
            "Technical/Collision" => "Коллизии", "Technical/Effects" => "Эффекты", "Technical/Skydomes" => "Небо",
            "Review/Unclassified" => "Без категории",
            _ => category
        };
    }
}
