using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed partial class PlacementWindow : AuthoringWindow
    {
        [SerializeField] bool instances;
        [SerializeField] int selectedMap, newType;
        [SerializeField] string worldTile;
        PlacementData data;
        PlacementLocation location;
        List<JObject> placements;
        DropdownField mode;
        Button cell, actor, add, open;
        Label tip, coordinates;
        Toggle markers;
        Vector3Field point;
        FloatField angle;
        bool placing;

        [MenuItem("FFOne/Мир", false, 4)]
        static void OpenWorld() => Open(false);

        [MenuItem("FFOne/Инстансы", false, 5)]
        static void OpenInstances() => Open(true);

        static void Open(bool instanceMode)
        {
            var window = OpenEditor<PlacementWindow>("Мир и инстансы");
            if (window.instances != instanceMode) window.SwitchMode();
        }

        internal static void ChooseNpc(int type)
        {
            var window = OpenEditor<PlacementWindow>("Мир и инстансы");
            window.rootVisualElement.schedule.Execute(() =>
            {
                if (window.location == null) return;
                if (!window.data.Names.ContainsKey(type) && !window.hasUnsavedChanges) window.Reload();
                if (window.location == null) return;
                if (window.data.Names.ContainsKey(type))
                {
                    window.SelectTab(PlacementLibrary.Tab.Npcs);
                    window.ChooseType(type);
                    window.Status($"Выбран NPC {type}. Укажите участок и место для добавления.");
                }
                else window.Status($"Нет NPC {type}. Сохраните изменения в редакторах и перечитайте расстановку.");
            });
        }

        void OnBecameVisible()
        {
            SceneView.duringSceneGui -= DuringScene;
            SceneView.duringSceneGui += DuringScene;
            WatchDrop(true);
            if (location != null && open != null) UpdateToolbar();
            SceneView.RepaintAll();
        }

        void OnBecameInvisible()
        {
            SceneView.duringSceneGui -= DuringScene;
            WatchDrop(false);
            if (placing)
            {
                placing = false;
                UpdateToolbar();
            }
            SceneView.RepaintAll();
        }

        void OnDisable() => OnBecameInvisible();

        protected override void LoadData()
        {
            location = null;
            placing = false;
            var environment = EnvironmentLibraryBuilder.Load();
            if (!environment) throw new InvalidOperationException("Не найдена библиотека окружения.");
            library = new PlacementLibrary(environment);
            var tiles = WorldTileReference.All();
            var xdt = Store.Xdt("m_pNpcTable", "m_pInstanceTable", "m_pMissionTable");
            data = new PlacementData(tiles, xdt, Store.Server("NPCs.json"), Store.Server("mobs.json"), Store.Server("paths.json"));
            if (string.IsNullOrEmpty(worldTile))
                worldTile = System.IO.Path.GetFileNameWithoutExtension(SceneManager.GetActiveScene().path);
            SelectLocation();
        }

        protected override void SaveData()
        {
            data.PreservePlacementKeys();
            base.SaveData();
        }

        void SelectLocation()
        {
            if (instances)
                location = data.Instances.FirstOrDefault(l => l.Map == selectedMap) ??
                    data.Instances.FirstOrDefault(l => data.Rows(l).Any()) ?? data.Instances.First();
            else
                location = data.World.FirstOrDefault(l => l.Tile.Id == worldTile) ??
                    data.World.FirstOrDefault(l => l.Tile.Id == "map_12_01") ?? data.World.First();
            ReadPlacements();
            if (!data.Names.ContainsKey(newType))
                newType = placements.Count > 0 ? (int)placements[0]["iNPCType"] : data.Names.Keys.First();
        }

        void ReadPlacements()
        {
            placements = data.Rows(location).OrderBy(row => (int)row["iNPCType"]).ToList();
            SceneView.RepaintAll();
        }

        protected override IEnumerable<AuthoringRow> Rows()
        {
            if (!ShowNpcs)
            {
                string filter = category.index > 0 ? categories[category.index - 1] : null;
                foreach (var card in library.Browse(tab, filter)) yield return card.Row;
                yield break;
            }
            foreach (var row in placements)
            {
                int type = (int)row["iNPCType"];
                string kind = row["aFollowers"] != null ? "Группа · " : "";
                yield return new AuthoringRow($"{kind}{type} · {data.Names[type]}   #{PlacementData.Key(row)}", row);
            }
        }

        protected override void BuildToolbar(VisualElement toolbar)
        {
            var view = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/PlacementToolbar.uxml").CloneTree();
            view.AddToClassList("placement-toolbar");
            toolbar.Add(view);
            mode = view.Q<DropdownField>(className: "placement-mode");
            mode.choices = new List<string> { "Мир", "Инстанс" };
            cell = view.Q<Button>(className: "placement-location");
            actor = view.Q<Button>(className: "placement-type");
            add = view.Q<Button>(className: "placement-arm");
            open = view.Q<Button>(className: "placement-open");
            markers = view.Q<Toggle>();
            tip = view.Q<Label>(className: "placement-tip");
            mode.RegisterValueChangedCallback(_ =>
            {
                if (instances != (mode.index == 1)) SwitchMode();
            });
            cell.clicked += PickLocation;
            actor.clicked += () => Pick(actor, data.Names, ChooseType);
            add.clicked += TogglePlacement;
            open.clicked += () => OpenScene();
            markers.RegisterValueChangedCallback(_ => SceneView.RepaintAll());
            BindLibrary(view);
            UpdateToolbar();
        }

        protected override void AddActions(GenericMenu menu)
        {
            if (location == null) return;
            menu.AddItem(new GUIContent("Показать карту в Scene"), false, () => OpenScene());
            if (!instances)
                menu.AddItem(new GUIContent("Загрузить соседние участки"), false, () => OpenScene(true));
            else if (data.Tasks(location.Map).Any())
                menu.AddItem(new GUIContent("Этапы квестов инстанса…"), false,
                    () => Pick(cell, data.Tasks(location.Map), QuestWindow.OpenTask));
            if (CurrentScene.isLoaded)
                menu.AddItem(new GUIContent("Закрыть карту"), false, CloseScene);
            if (!ShowNpcs && (Selected == null || !prefab)) return;
            menu.AddSeparator("");
            if (!ShowNpcs)
            {
                menu.AddItem(new GUIContent("Показать префаб в Project"), false, () => EditorGUIUtility.PingObject(prefab));
                menu.AddItem(new GUIContent("Разместить щелчком"), placing, TogglePlacement);
            }
            menu.AddItem(new GUIContent(ShowNpcs ? "Добавить NPC в центр" : "Разместить в центре"), false, AddCenter);
        }

        void UpdateToolbar()
        {
            mode.SetValueWithoutNotify(mode.choices[instances ? 1 : 0]);
            cell.text = location.Name;
            cell.tooltip = "Выбрать локацию · " + location.Name;
            actor.text = $"{newType} · {data.Names[newType]}";
            actor.tooltip = "Выбрать NPC для добавления · " + actor.text;
            open.EnableInClassList("placement-hidden", CurrentScene.isLoaded);
            add.text = placing ? "Отмена" : "Добавить NPC";
            tip.EnableInClassList("placement-active", placing);
            tip.text = placing
                ? "Щёлкните по поверхности в Scene. Esc — отмена."
                : ShowNpcs ? "Перемещайте и вращайте метки в Scene."
                : "Перетащите объект из списка на поверхность в Scene." +
                    (instances ? " Окружение общее для инстансов этой сцены." : "");
        }

        void SwitchMode()
        {
            instances = !instances;
            if (location != null && mode != null) ChangeLocation();
        }

        void PickLocation()
        {
            var options = instances ? data.Instances : data.World;
            Pick(cell, options.Select((l, i) => new KeyValuePair<int, string>(instances ? l.Map : i, l.Name)), id =>
            {
                if (instances) selectedMap = id;
                else worldTile = options[id].Tile.Id;
                ChangeLocation();
                OpenScene();
            });
        }

        void ChangeLocation()
        {
            placing = false;
            SelectLocation();
            UpdateToolbar();
            if (ShowNpcs) RefreshRows(placements.FirstOrDefault());
        }

        void ChooseType(int type)
        {
            newType = type;
            UpdateToolbar();
        }

        void AddAt(Vector3 position)
        {
            if (!ShowNpcs)
            {
                placing = false;
                UpdateToolbar();
                AddObject(position);
                return;
            }
            var row = data.Add(location, newType, position);
            if (row == null)
            {
                Status($"Выберите точку внутри {location.Tile.Id}.");
                return;
            }
            placing = false;
            UpdateToolbar();
            ReadPlacements();
            Changed();
            RefreshRows(row);
        }

        protected override void DrawRow(VisualElement body, AuthoringRow item)
        {
            if (!ShowNpcs)
            {
                DrawObject(body, item);
                return;
            }
            var row = (JObject)item.Value;
            int type = (int)row["iNPCType"];
            var view = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/Editor/Authoring/PlacementDetails.uxml").CloneTree();
            body.Add(view);
            string table = ((JProperty)row.Parent.Parent.Parent).Name;
            string file = table == "NPCs" ? "NPCs.json" : "mobs.json";
            view.Q<Label>(className: "placement-key").text = $"RustyFusion · {file} / {table} / {PlacementData.Key(row)}";
            point = view.Q<Vector3Field>();
            point.Query<FloatField>().ForEach(f => f.isDelayed = true);
            angle = view.Q<FloatField>(className: "placement-angle");
            coordinates = view.Q<Label>(className: "placement-coordinates");
            UpdatePose(row);
            point.RegisterValueChangedCallback(e => Move(row, e.newValue));
            angle.RegisterValueChangedCallback(e => Rotate(row, e.newValue));
            view.Q<Button>(className: "placement-frame").clicked += () => OpenScene(false, row);
            view.Q<Button>(className: "placement-snap").clicked += () => Snap(row);
            view.Q<Button>(className: "placement-clone").clicked += () => ChooseType(type);
            view.Q<Button>(className: "placement-edit").clicked += () => NpcWindow.OpenNpc(type);
            var createQuest = view.Q<Button>(className: "placement-quest");
            createQuest.EnableInClassList("placement-hidden",
                !data.Characters.TryGetValue(type, out var character) || !QuestLookups.CanGiveQuest(character) ||
                (bool?)row["bHidden"] == true || (bool?)row["bInteractable"] == false);
            createQuest.clicked += () =>
            {
                if (hasUnsavedChanges)
                {
                    Status("Сохраните расстановку перед созданием задания. После сохранения задания перечитайте данные.");
                    return;
                }
                QuestWindow.CreateForNpc(type, location.Map);
            };
            var references = data.Tasks(location.Map, type).ToList();
            var remove = view.Q<Button>(className: "placement-remove");
            remove.SetEnabled(!data.Linked(row));
            remove.clicked += () =>
            {
                string group = row["aFollowers"] == null ? "" : " Вместе с лидером будут удалены его спутники.";
                string quests = references.Count == 0 ? "" : $" Этот тип связан с этапами заданий ({references.Count}). Проверьте, что они останутся доступны.";
                if (!EditorUtility.DisplayDialog("Удалить расстановку?", item.Title + group + quests, "Удалить", "Отмена")) return;
                data.Remove(row);
                ReadPlacements();
                Changed();
                RefreshRows();
            };
            string note = data.Linked(row) ? "Удаление заблокировано. Эту точку использует маршрут или этап задания." : "";
            if (row["aFollowers"] is JArray followers)
                note += " Спутники группы: " + string.Join(", ", followers.Select(f => (int)f["iNPCType"]));
            if (!location.Contains(PlacementData.Position(row)))
                note += " Эта точка лежит на краю мира, за границами ближайшего участка.";
            view.Q<Label>(className: "placement-links").text = note;
            if (data.Characters.TryGetValue(type, out var npc))
                NpcPreview.AddForNpc(view.Q(className: "placement-preview-slot"), Store, npc);
            if (references.Count > 0)
            {
                var list = Group(view.Q(className: "placement-references"), $"Связанные этапы заданий ({references.Count})");
                foreach (var task in references)
                    list.Add(ActionButton($"{task.Value} · Этап {task.Key}", () => QuestWindow.OpenTask(task.Key)));
            }
            SceneView.RepaintAll();
        }

        void UpdatePose(JObject row)
        {
            point.SetValueWithoutNotify(PlacementData.Position(row));
            angle.SetValueWithoutNotify(PlacementData.Heading(row));
            coordinates.text = $"Сервер, см   X {(int)(double)row["iX"]}   Y {(int)(double)row["iY"]}   Z {(int)(double)row["iZ"]}   ·   {row["iAngle"]}°";
        }

        void Move(JObject row, Vector3 position)
        {
            if (data.Move(location, row, position)) Changed();
            else Status($"Укажите конечные координаты внутри {location.Tile.Id}.");
            UpdatePose(row);
            SceneView.RepaintAll();
        }

        void Rotate(JObject row, float yaw)
        {
            if (float.IsFinite(yaw))
            {
                row["iAngle"] = WorldCoordinates.ToServerHeading(yaw);
                Changed();
            }
            UpdatePose(row);
            SceneView.RepaintAll();
        }
    }
}
