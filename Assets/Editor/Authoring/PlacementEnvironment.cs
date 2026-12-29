using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using Tab = FFOne.Editor.PlacementLibrary.Tab;

namespace FFOne.Editor
{
    internal sealed partial class PlacementWindow
    {
        [SerializeField] Tab tab;
        PlacementLibrary library;
        VisualElement npcTools;
        List<Button> tabs;
        DropdownField category;
        string[] categories;
        TextField librarySearch;
        string previousSearch;
        PlacementLibrary.Card currentCard;
        int variant;
        GameObject prefab;
        VisualTreeAsset rowTemplate;
        bool ShowNpcs => tab == Tab.Npcs;

        void BindLibrary(VisualElement view)
        {
            npcTools = view.Q(className: "placement-npc-tools");
            rowTemplate = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/PlacementRow.uxml");
            librarySearch = rootVisualElement.Q<TextField>(className: "author-search");
            tabs = view.Query<Button>(className: "placement-tab").ToList();
            for (int i = 0; i < tabs.Count; i++)
            {
                var section = (Tab)i;
                tabs[i].clicked += () => SelectTab(section);
            }
            category = view.Q<DropdownField>(className: "placement-category");
            category.RegisterValueChangedCallback(_ =>
            {
                placing = false;
                UpdateToolbar();
                RefreshRows();
            });
            UpdateTabs();
        }

        void SelectTab(Tab section)
        {
            if (section == tab) return;
            placing = false;
            tab = section;
            Status("");
            UpdateTabs();
            UpdateToolbar();
            // NPC IDs and environment searches belong to different data sets.
            RefreshRows(ShowNpcs ? placements.FirstOrDefault() : library.Browse(tab).FirstOrDefault()?.Row.Value);
            if (ShowNpcs && placements.Count == 0) Search("");
            SceneView.RepaintAll();
        }

        void UpdateTabs()
        {
            ShowCatalog(!ShowNpcs);
            for (int i = 0; i < tabs.Count; i++)
                tabs[i].EnableInClassList("ff-admin-current", i == (int)tab);
            npcTools.EnableInClassList("placement-hidden", !ShowNpcs);
            category.EnableInClassList("placement-hidden", ShowNpcs);
            categories = library.Browse(tab).Select(c => c.Category).Distinct().OrderBy(PlacementLibrary.Title).ToArray();
            category.choices = new[] { "Все категории" }.Concat(categories.Select(PlacementLibrary.Title)).ToList();
            category.SetValueWithoutNotify(category.choices[0]);
        }

        protected override VisualElement CreateItem()
        {
            var element = rowTemplate.CloneTree();
            element.pickingMode = PickingMode.Position;
            BindDragSource(element, () => element.userData as EnvironmentLibrary.Entry);
            return element;
        }

        protected override void BindItem(VisualElement element, AuthoringRow row)
        {
            var image = element.Q<Image>();
            var title = element.Q<Label>(className: "placement-name");
            var subtitle = element.Q<Label>(className: "placement-subtitle");
            bool npc = row.Value is JObject;
            element.EnableInClassList("placement-actor-row", npc);
            if (npc)
            {
                element.userData = null;
                title.text = element.tooltip = row.Title;
                StopPreview(image);
                return;
            }
            var card = library[row];
            var entry = card.Variants[VariantFor(card)];
            element.userData = entry;
            title.text = entry.Name.Replace("_Assembly", "").Replace('_', ' ');
            element.tooltip = entry.Name + " · Перетащите на карту";
            subtitle.text = PlacementLibrary.Title(entry.Category) +
                (card.Variants.Length > 1 ? $"   ·   вариантов {card.Variants.Length}" : "");
            // Recycled rows must never show the thumbnail of a previous search.
            StopPreview(image);
            image.userData = image.schedule.Execute(() => ShowPreview(image, LoadPrefab(entry))).StartingIn(80);
        }

        static GameObject LoadPrefab(EnvironmentLibrary.Entry entry) =>
            AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(PlacementLibrary.PrefabGuid(entry)));

        int VariantFor(PlacementLibrary.Card card)
        {
            var search = librarySearch.value?.Trim() ?? "";
            if (currentCard == card && previousSearch == search) return variant;
            return Math.Max(0, Array.FindIndex(card.Variants, entry =>
                entry.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                entry.Identity.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        void DrawObject(VisualElement body, AuthoringRow item)
        {
            var card = library[item];
            variant = VariantFor(card);
            currentCard = card;
            previousSearch = librarySearch.value?.Trim() ?? "";
            var view = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/PlacementObject.uxml").CloneTree();
            body.Add(view);
            var versions = view.Q<DropdownField>();
            versions.choices = card.Variants.Select((e, i) => $"{i + 1}. {e.Name}").ToList();
            versions.SetValueWithoutNotify(versions.choices[variant]);
            versions.EnableInClassList("placement-hidden", card.Variants.Length <= 1);
            versions.RegisterValueChangedCallback(_ =>
            {
                variant = versions.index;
                RefreshSelectedItem();
                Redraw();
            });
            var entry = card.Variants[variant];
            prefab = LoadPrefab(entry);
            var info = view.Q<Label>(className: "placement-family");
            info.text = PlacementLibrary.Title(entry.Category);
            info.tooltip = $"{entry.Family}  ·  {entry.Identity}";
            var description = view.Q<Label>(className: "placement-description");
            description.text = prefab ? entry.AssemblyStatus : $"В проекте отсутствует префаб {entry.Name}.";
            description.tooltip = AssetDatabase.GetAssetPath(prefab);
            var image = view.Q<Image>();
            BindDragSource(image, () => entry);
            ShowPreview(image, prefab);
        }

        static void StopPreview(Image image)
        {
            (image.userData as IVisualElementScheduledItem)?.Pause();
            image.image = null;
        }

        static void ShowPreview(Image image, GameObject model)
        {
            if (!model) return;
            image.image = AssetPreview.GetAssetPreview(model);
            if (image.image) return;
            image.image = AssetPreview.GetMiniThumbnail(model);
            int retries = 30;
            // The scheduler stops with the view when the user changes selection or closes the tab.
            image.userData = image.schedule.Execute(() =>
            {
                if (!model) return;
                var preview = AssetPreview.GetAssetPreview(model);
                if (!preview) return;
                image.image = preview;
                retries = 0;
            }).Every(100).Until(() => !model || --retries <= 0);
        }

        bool PreparePlacement()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Status("Для расстановки выйдите из Play Mode.");
                return false;
            }
            if (!ShowNpcs && (Selected == null || !prefab))
            {
                Status("Выберите доступный объект окружения.");
                return false;
            }
            return CurrentScene.isLoaded || OpenScene();
        }

        void AddObject(Vector3 position)
        {
            if (Selected == null || !prefab || currentCard == null)
            {
                Status("Выберите префаб и заново откройте участок.");
                return;
            }
            PlacePrefab(CurrentScene, location.Tile.Id, currentCard.Variants[variant], prefab, position);
        }
    }
}
