using ContentPaths = FFOne.Content.ContentPaths;
using System.IO;
using FFOne.Creation;
using FFOne.Integration;
using FFOne.UI;
using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    public static class FrontendProject
    {
        public const string ScenePath = "Assets/Scenes/Bootstrap/Main.unity";
        const string PanelPath = "Assets/UI/MainPanel.asset";

        public static void OpenClient()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (File.Exists(ContentPaths.FilePath(ScenePath))) EditorSceneManager.OpenScene(ContentPaths.Resolve(ScenePath));
            else CreateScene();
        }

        // Called explicitly after content import; never runs automatically over an edited scene.
        public static void CreateScene()
        {
            if (File.Exists(ContentPaths.FilePath(ScenePath))) throw new IOException("Client scene already exists; open " + ScenePath + " in Unity.");
            Directory.CreateDirectory(ContentPaths.FilePath("Assets/Scenes"));
            Directory.CreateDirectory(ContentPaths.FilePath("Assets/UI"));
            AssetDatabase.Refresh();
            FFOne.Editor.Integration.ClientPresentationSetup.Ensure();
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(ContentPaths.Resolve(PanelPath));
            if (!panel)
            {
                panel = ScriptableObject.CreateInstance<PanelSettings>();
                panel.name = "MainPanel";
                panel.scaleMode = PanelScaleMode.ConstantPixelSize;
                panel.referenceResolution = new Vector2Int(1920, 1080);
                panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
                panel.match = .5f;
                AssetDatabase.CreateAsset(panel, ContentPaths.Resolve(PanelPath));
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
            camera.tag = "MainCamera";
            camera.GetComponent<Camera>().clearFlags = CameraClearFlags.SolidColor;
            camera.GetComponent<Camera>().backgroundColor = Color.black;
            camera.GetComponent<Camera>().cullingMask = CameraLayers.WorldMask;
            var previewLight = new GameObject("Preview Light").AddComponent<Light>();
            previewLight.transform.rotation = Quaternion.LookRotation(new Vector3(.89370085f, -.30901706f, -.32528046f));
            previewLight.type = LightType.Directional;
            previewLight.cullingMask = CameraLayers.PreviewMask;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.65f, .65f, .65f);
            var client = new GameObject("FFOne Client");
            var document = client.AddComponent<PanelRenderer>();
            document.panelSettings = panel;
            var frontend = client.AddComponent<FrontendController>();
            var preview = client.AddComponent<PreviewStage>();
            var creation = client.AddComponent<CharacterCreationController>();

            var world = new GameObject("World");
            world.SetActive(false);
            var stream = world.AddComponent<WorldStreamer>();
            stream.terrainMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/World/Settings/Terrain.mat");
            stream.sun = new GameObject("World Sun").AddComponent<Light>();
            stream.sun.transform.SetParent(world.transform, false);
            stream.sun.transform.rotation = previewLight.transform.rotation;
            stream.sun.type = LightType.Directional;
            stream.sun.cullingMask = CameraLayers.WorldMask;
            stream.sun.shadowStrength = .65f;
            world.GetComponent<WorldNeighborWater>().Stream = stream;
            var cliffWind = world.AddComponent<WorldCliffWind>();
            cliffWind.ribbon = AssetDatabase.LoadAssetAtPath<Material>("Assets/Rendering/Effects/CliffWind.mat");
            cliffWind.wind = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/Audio/Ambience/World/ambience_cliff_wind.ogg");

            using (var serialized = new SerializedObject(frontend))
            {
                serialized.FindProperty("document").objectReferenceValue = document;
                serialized.FindProperty("rosterPreview").objectReferenceValue = preview;
                serialized.FindProperty("worldStreamer").objectReferenceValue = stream;
                serialized.FindProperty("lobbyCamera").objectReferenceValue = camera.GetComponent<Camera>();
                serialized.FindProperty("lobbyListener").objectReferenceValue = camera.GetComponent<AudioListener>();
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            using (var serialized = new SerializedObject(preview))
            {
                serialized.FindProperty("frontend").objectReferenceValue = frontend;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            using (var serialized = new SerializedObject(creation))
            {
                serialized.FindProperty("frontend").objectReferenceValue = frontend;
                serialized.FindProperty("preview").objectReferenceValue = preview;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(document);
            EditorSceneManager.SaveScene(scene, ContentPaths.Resolve(ScenePath));
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            PlayerSettings.productName = "FFOne";
            PlayerSettings.companyName = "DexLabs";
            PlayerSettings.defaultScreenWidth = 1920;
            PlayerSettings.defaultScreenHeight = 1080;
            PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
            PlayerSettings.defaultIsNativeResolution = true;
            PlayerSettings.runInBackground = true;
            PlayerSettings.resizableWindow = true;
            AssetDatabase.SaveAssets();
        }
    }
}
