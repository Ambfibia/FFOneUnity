using FFOne.Content;
using FFOne.Tutorial;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.SceneManagement;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    [CustomEditor(typeof(TutorialCinematicStage))]
    sealed class TutorialCinematicStageEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var stage = (TutorialCinematicStage)target;
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || !stage.Timeline))
                if (GUILayout.Button("Edit and preview in Timeline")) TutorialCinematicPreview.Open(stage);
            DrawDefaultInspector();
        }

        [OnOpenAsset(0)]
        static bool OpenScene(EntityId id, int line)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return false;
            var asset = EditorUtility.EntityIdToObject(id);
            if (asset is GameObject prefab && prefab.TryGetComponent<TutorialCinematicStage>(out var stage))
            {
                TutorialCinematicPreview.Open(stage);
                return true;
            }
            if (asset is UnityEngine.Timeline.TimelineAsset timeline)
            {
                var content = AssetDatabase.LoadAssetAtPath<TutorialContent>(ContentPaths.ResourcePath("Tutorial/Content"));
                if (!content) return false;
                foreach (var entry in content.Cinematics)
                {
                    if (!entry || entry.Timeline != timeline) continue;
                    TutorialCinematicPreview.Open(entry);
                    return true;
                }
            }
            return false;
        }
    }

    // Prefab Mode owns edits and Undo. The environment is a separate preview
    // scene, so saving the prefab can never serialize a copy of the world.
    public sealed class TutorialCinematicPreview : EditorWindow
    {
        TutorialCinematicStage stage;
        Scene environment;
        RenderTexture frame;
        double nextFrame;
        double lastSample = double.NaN;
        bool lockedByPreview;
        Texture2D[] panels;

        public static void Open(TutorialCinematicStage prefab)
        {
            var path = AssetDatabase.GetAssetPath(prefab);
            var current = PrefabStageUtility.GetCurrentPrefabStage();
            if (current != null && current.prefabContentsRoot == prefab.gameObject) path = current.assetPath;
            if (string.IsNullOrEmpty(path)) return;
            if (current == null || current.assetPath != path)
                current = PrefabStageUtility.OpenPrefab(path);
            if (current == null) return;
            var instance = current.prefabContentsRoot.GetComponent<TutorialCinematicStage>();
            if (!instance || !instance.Director || !instance.Shot || !instance.PlayerStart)
            {
                Debug.LogError("Assign the stage director, camera and actor mark before previewing.", instance);
                return;
            }
            Selection.activeGameObject = instance.gameObject;
            var timeline = TimelineEditor.GetOrCreateWindow();
            timeline.SetTimeline(instance.Director);
            var window = GetWindow<TutorialCinematicPreview>("Shot preview");
            window.minSize = new Vector2(320, 180);
            window.stage = instance;
            if (!timeline.locked)
            {
                timeline.locked = true;
                window.lockedByPreview = true;
            }
            window.OpenEnvironment();
            timeline.playbackControls.SetCurrentTime(0);
            // Prefab Mode restores its own Scene view and focus on entry.
            EditorApplication.delayCall += () =>
            {
                if (!instance || !window || window.stage != instance || !timeline) return;
                var main = EditorGUIUtility.GetMainWindowPosition();
                if (!window.docked && (!main.Contains(window.position.center) || window.position.height > window.position.width))
                {
                    float width = Mathf.Clamp(main.width / 3, 320, 720);
                    float height = width * 9 / 16;
                    window.position = new Rect(main.xMax - width - 24, main.yMax - height - 48, width, height);
                }
                var view = SceneView.lastActiveSceneView;
                if (view && instance.PlayerStart) view.Frame(new Bounds(instance.PlayerStart.position, Vector3.one * 8), true);
                timeline.Focus();
            };
        }

        void OpenEnvironment()
        {
            if (!environment.IsValid()) environment = EnvironmentWorldWorkspace.OpenPreview(TutorialController.WorldTileId);
            EditorSceneManager.SetSceneCullingMask(environment,
                EditorSceneManager.GetSceneCullingMask(stage.gameObject.scene));
            // Scrubbing can evaluate several poses before the next game frame.
            // Recompute skinning for each explicit camera render in Prefab Mode.
            foreach (var renderer in stage.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                renderer.forceMatrixRecalculationPerRender = true;
        }

        void OnEnable()
        {
            PrefabStage.prefabStageClosing += Closing;
            EditorApplication.playModeStateChanged += ChangeMode;
        }

        void Closing(PrefabStage closing)
        {
            if (stage && closing.scene == stage.gameObject.scene) Close();
        }

        void ChangeMode(PlayModeStateChange mode)
        {
            if (mode == PlayModeStateChange.ExitingEditMode) Close();
        }

        void OnDisable()
        {
            PrefabStage.prefabStageClosing -= Closing;
            EditorApplication.playModeStateChanged -= ChangeMode;
            if (lockedByPreview && stage && TimelineEditor.inspectedDirector == stage.Director)
            {
                var timeline = TimelineEditor.GetWindow();
                if (timeline) timeline.locked = false;
            }
            if (frame)
            {
                frame.Release();
                DestroyImmediate(frame);
                frame = null;
            }
            if (environment.IsValid()) EditorSceneManager.ClosePreviewScene(environment);
        }

        void Update()
        {
            if (!stage || !stage.Director || !stage.Shot || EditorApplication.timeSinceStartup < nextFrame) return;
            if (!environment.IsValid()) OpenEnvironment();
            var director = stage.Director;
            bool playing = director.state == PlayState.Playing;
            bool moved = director.time != lastSample;
            nextFrame = EditorApplication.timeSinceStartup + (playing || moved ? 1.0 / 30 : .1);
            // Timeline normally defers sampling until the next player loop.
            // A standalone shot preview can repaint before a Scene or Game view.
            if (TimelineEditor.inspectedDirector == director && AnimationMode.InAnimationMode())
            {
                if (playing) EditorApplication.QueuePlayerLoopUpdate();
                else if (moved) director.Evaluate();
                lastSample = director.time;
            }
            else lastSample = double.NaN;
            if (!frame) frame = new RenderTexture(960, 540, 24) { hideFlags = HideFlags.HideAndDontSave };
            Render(stage.Shot, frame);
            Repaint();
        }

        static void Render(Camera shot, RenderTexture target)
        {
            var previous = RenderTexture.active;
            var oldTarget = shot.targetTexture;
            var oldMask = shot.overrideSceneCullingMask;
            try
            {
                shot.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(shot.gameObject.scene);
                shot.targetTexture = target;
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                if (RenderPipeline.SupportsRenderRequest(shot, request)) RenderPipeline.SubmitRenderRequest(shot, request);
                else shot.Render();
            }
            finally
            {
                RenderTexture.active = previous;
                if (shot)
                {
                    shot.targetTexture = oldTarget;
                    shot.overrideSceneCullingMask = oldMask;
                }
            }
        }

        void OnGUI()
        {
            if (!stage || !frame)
            {
                EditorGUILayout.HelpBox("Open a tutorial cinematic from its Timeline or stage prefab.", MessageType.Info);
                return;
            }
            var area = new Rect(0, 0, position.width, position.height);
            EditorGUI.DrawRect(area, Color.black);
            float width = Mathf.Min(area.width, area.height * frame.width / frame.height);
            var image = new Rect(0, 0, width, width * frame.height / frame.width) { center = area.center };
            GUI.DrawTexture(image, frame, ScaleMode.StretchToFill, false);
            if (stage.Pan) DrawPanorama(image);
            if (stage.Fade > 0) EditorGUI.DrawRect(image, new Color(0, 0, 0, Mathf.Clamp01(stage.Fade)));
            var color = new Color(0, 0, 0, Mathf.Clamp01(stage.Bars));
            float height = image.height * DexterShipTimeline.BlackBarRatio;
            EditorGUI.DrawRect(new Rect(image.x, image.y, width, height), color);
            EditorGUI.DrawRect(new Rect(image.x, image.yMax - height, width, height), color);
            if (stage.Characters > 0 && !string.IsNullOrEmpty(stage.Caption))
            {
                string text = LocalizationCatalog.Lookup(stage.Caption, "en");
                var style = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.RoundToInt(width / 32) };
                style.normal.textColor = new Color(1, 1, 1, stage.Opacity);
                GUI.Label(new Rect(image.x, image.yMax - height * 2, width, height),
                    text.Substring(0, Mathf.RoundToInt(Mathf.Clamp01(stage.Characters) * text.Length)), style);
            }
        }

        void DrawPanorama(Rect image)
        {
            if (panels == null)
            {
                panels = new Texture2D[TutorialPanPlayer.FrameCount];
                for (int i = 0; i < panels.Length; i++)
                    panels[i] = ContentAssets.Load<Texture2D>("ui/en/gameplay/intro/tutorialpan_0" + (i + 1));
            }
            var viewport = new Rect(Vector2.zero, image.size);
            var time = TutorialPanPlayer.ShotTime(viewport, stage.PanSeconds);
            GUI.BeginGroup(image);
            for (int i = 0; i < panels.Length; i++)
                GUI.DrawTexture(TutorialPanPlayer.FrameRect(viewport, i, time), panels[i]);
            GUI.EndGroup();
        }
    }
}
