using System.Collections.Generic;
using System.IO;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace FFOne.Editor
{
    public sealed class EnvironmentWorldWorkspaceWindow : EditorWindow
    {
        string[] tiles;
        HashSet<string> published;
        int selected;
        Vector2 scroll;
        public static void Open() => GetWindow<EnvironmentWorldWorkspaceWindow>("Участки мира");
        void OnEnable()
        {
            RefreshTiles(Path.GetFileNameWithoutExtension(UnityEngine.SceneManagement.SceneManager.GetActiveScene().path));
            minSize = new Vector2(620, 500);
        }

        void OnProjectChange() => RefreshTiles(tiles != null && selected >= 0 && selected < tiles.Length ? tiles[selected] : null);

        void RefreshTiles(string active)
        {
            tiles = EnvironmentWorldWorkspace.AuthoredTileIds();
            published = new HashSet<string>(EnvironmentWorldWorkspace.TileIds());
            selected = System.Array.IndexOf(tiles, active);
            if (selected < 0) selected = System.Math.Max(0, System.Array.IndexOf(tiles, "map_12_01"));
        }

        static void OpenScene(string path)
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EditorSceneManager.OpenScene(path);
        }

        void OnGUI()
        {
            if (tiles == null || tiles.Length == 0) return;
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("Редактируемые сцены мира", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Сохранённая сцена задаёт расстановку. Повторное открытие и импорт не пересоздают её. Зелёные ячейки подключены к игровому стримингу через Addressables. NPC и серверные ID остаются в сетевой системе.", MessageType.Info);
            for (int z = WorldTileReference.GridSize - 1; z >= 0; z--)
            using(new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(z.ToString("00"),GUILayout.Width(24));
                for (int x = 0; x < WorldTileReference.GridSize; x++)
                {
                    int index = System.Array.BinarySearch(tiles, WorldTileReference.IdAt(x, z), System.StringComparer.Ordinal);
                    Color previous = GUI.backgroundColor;
                    if (index >= 0 && published.Contains(tiles[index])) GUI.backgroundColor = Color.green;
                    using (new EditorGUI.DisabledScope(index < 0))
                        if (GUILayout.Button(index < 0 ? "–" : x.ToString("00"), GUILayout.Width(30), GUILayout.Height(20)))
                            selected = index;
                    GUI.backgroundColor = previous;
                }
            }
            selected = EditorGUILayout.Popup("Ячейка", selected, tiles);
            string tile = tiles[selected];
            if (GUILayout.Button("Открыть ячейку для редактирования")) EnvironmentWorldWorkspace.Open(tile);
            if (GUILayout.Button("Открыть ячейку и 8 соседей")) EnvironmentWorldWorkspace.OpenNeighborhood(tile);
            if (GUILayout.Button("Подключить сохранённую сцену к игре"))
            {
                EnvironmentWorldWorkspace.Publish(tile);
                published.Add(tile);
            }
            if (GUILayout.Button("Открыть весь мир")) OpenScene(EnvironmentWorldWorkspace.OverviewScene);
            if (GUILayout.Button("Открыть демонстрацию района")) OpenScene(EnvironmentWorldWorkspace.DistrictScene);
            foreach (string id in tiles)
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(id, GUILayout.Width(110))) selected = System.Array.IndexOf(tiles, id);
                    if (File.Exists(EnvironmentWorldWorkspace.ScenePath(id))) GUILayout.Label("Сцена создана", GUILayout.Width(105));
                }
            EditorGUILayout.EndScrollView();
        }
    }
}
