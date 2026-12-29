using System.Linq;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    // Unity restores the authoring scene setup after leaving Play Mode. Starting
    // from the services scene prevents a second copy of the open cells loading.
    [InitializeOnLoad]
    public static class WorldCellPlayMode
    {
        const string Key="FFOne.WorldCellPlayMode.";
        static WorldCellPlayMode() => EditorApplication.playModeStateChanged += Changed;
        static void Changed(PlayModeStateChange state)
        {
            if(Application.isBatchMode)return;
            if (state == PlayModeStateChange.ExitingEditMode)
            {
                var active = SceneManager.GetActiveScene();
                var scene = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                    .Where(scene => scene.isLoaded).OrderByDescending(scene => scene == active)
                    .FirstOrDefault(s => s.path.StartsWith(EnvironmentWorldWorkspace.TilesRoot + "/", System.StringComparison.Ordinal));
                if (!scene.IsValid() || !WorldTileReference.TryParse(scene.name, out var grid) ||
                    !WorldTileReference.Published(grid.x, grid.y) || scene.path != EnvironmentWorldWorkspace.ScenePath(scene.name)) return;
                var tile = WorldTileReference.At(grid.x, grid.y);

                SessionState.SetString(Key+"Previous",AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
                SessionState.SetBool(Key+"Restore",true);
                EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>(System.IO.File.Exists(EnvironmentWorldWorkspace.OverviewScene) ? EnvironmentWorldWorkspace.OverviewScene : EnvironmentWorldWorkspace.DistrictScene);
                var point = (tile.Minimum + tile.Maximum) * .5f;
                var terrain = scene.GetComponentInChildren<TerrainCollider>();
                if (terrain && terrain.enabled && terrain.terrainData)
                {
                    var bounds = terrain.bounds;
                    var ray = new Ray(new Vector3(point.x, bounds.max.y + 1, point.z), Vector3.down);
                    if (terrain.Raycast(ray, out var hit, bounds.size.y + 2)) point.y = hit.point.y + 2;
                }
                SessionState.SetFloat(Key+"X",point.x);SessionState.SetFloat(Key+"Y",point.y);SessionState.SetFloat(Key+"Z",point.z);
            }
            if(state==PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Key+"Restore",false))EditorApplication.update+=PlacePreview;
            if(state==PlayModeStateChange.EnteredEditMode && SessionState.GetBool(Key+"Restore",false))
            {
                EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key+"Previous",""));
                EditorApplication.update-=PlacePreview;
                SessionState.EraseFloat(Key+"X");SessionState.EraseFloat(Key+"Y");SessionState.EraseFloat(Key+"Z");
                SessionState.EraseBool(Key+"Restore");SessionState.EraseString(Key+"Previous");
            }
        }
        static void PlacePreview()
        {
            if(!EditorApplication.isPlaying){EditorApplication.update-=PlacePreview;return;}
            var stream=UnityEngine.Object.FindAnyObjectByType<WorldStreamer>();
            if (!stream) return;
            stream.Anchor=new Vector3(SessionState.GetFloat(Key+"X",0),SessionState.GetFloat(Key+"Y",0),SessionState.GetFloat(Key+"Z",0));
            EditorApplication.update-=PlacePreview;
        }
    }
}
