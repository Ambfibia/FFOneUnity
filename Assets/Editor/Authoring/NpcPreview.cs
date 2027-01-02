using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    internal sealed class NpcPreview
    {
        const string Template = "Assets/Editor/Authoring/NpcPreview.uxml";
        static readonly float[] Speeds = { .25f, .5f, 1, 1.5f, 2 };
        readonly Func<GameObject> loadPrefab;
        readonly JToken draft;
        readonly VisualElement view, playback;
        readonly Label message, seconds;
        readonly Image image;
        readonly DropdownField motion, speed;
        readonly Button play, source, icon;
        readonly Slider time;
        readonly IVisualElementScheduledItem tick, reload;
        PreviewRenderUtility preview;
        GameObject prefab, target;
        Bounds bounds;
        AnimationClip[] clips;
        (Transform bone, Vector3 position, Quaternion rotation, Vector3 scale)[] rest;
        AnimationClip clip;
        double lastTime;
        float position, yaw = 15, pitch = 5, zoom = 1;
        Vector2 pan;
        bool playing, dirty;

        internal static void AddForNpc(VisualElement parent, AuthoringStore store, JToken npc)
        {
            if ((int)npc["m_iHNpc"] != 0)
            {
                var draft = store.Hnpc()["appearances"].FirstOrDefault(a => (int)a["index"] == (int)npc["m_iHNpcNum"]);
                if (draft != null) Add(parent, () => null, draft);
                return;
            }
            int mesh = (int)npc["m_iMesh"];
            var models = store.Xdt("m_pNpcTable")["m_pNpcTable"]["m_pNpcMeshData"];
            if (mesh > 0 && store.ModelRoutes().TryGetValue((string)models[mesh]["m_pstrMMeshModelString"], out string address))
                Add(parent, () => NativeModelAssets.Load(address));
            else if ((int)npc["m_iNpcType"] < 100)
                parent.Add(new HelpBox("Для выбранного меша нет модели Unity.", HelpBoxMessageType.Warning));
        }

        internal static void Add(VisualElement parent, Func<GameObject> prefab, JToken draft = null)
        {
            var view = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Template).CloneTree();
            view.AddToClassList("npc-preview");
            view.userData = new NpcPreview(view, prefab, draft);
            parent.Add(view);
        }

        internal static void Refresh(VisualElement parent)
        {
            if (parent.Q(className: "npc-preview")?.userData is NpcPreview viewer)
                viewer.reload.ExecuteLater(80);
        }

        NpcPreview(VisualElement view, Func<GameObject> loadPrefab, JToken draft)
        {
            this.view = view;
            this.loadPrefab = loadPrefab;
            this.draft = draft;
            image = view.Q<Image>();
            image.scaleMode = ScaleMode.ScaleToFit;
            playback = view.Q(className: "npc-playback");
            message = view.Q<Label>(className: "npc-message");
            seconds = view.Q<Label>(className: "npc-seconds");
            motion = view.Q<DropdownField>(className: "npc-motion");
            speed = view.Q<DropdownField>(className: "npc-speed");
            speed.choices = Speeds.Select(value => $"{value}×").ToList();
            speed.index = 2;
            time = view.Q<Slider>();
            play = view.Q<Button>(className: "npc-play");
            source = view.Q<Button>(className: "npc-source");
            icon = view.Q<Button>(className: "npc-icon");
            ShowTools(false);
            source.clicked += () => EditorGUIUtility.PingObject(prefab);
            icon.clicked += () => IconWindow.OpenModel(prefab, draft);
            view.Q<Button>(className: "npc-reset").clicked += () =>
            {
                yaw = 15;
                pitch = 5;
                zoom = 1;
                pan = Vector2.zero;
                dirty = true;
                if (preview == null) reload.ExecuteLater(0);
            };
            motion.RegisterValueChangedCallback(_ => SelectClip(motion.index));
            play.clicked += () => Play(!playing);
            time.RegisterValueChangedCallback(evt =>
            {
                Play(false);
                position = evt.newValue;
                dirty = true;
            });
            BindOrbit();
            tick = view.schedule.Execute(Tick).Every(33);
            tick.Pause();
            // Debounce list selection and changes in the character constructor.
            reload = view.schedule.Execute(Load);
            reload.Pause();
            view.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                EditorApplication.playModeStateChanged += PlayModeChanged;
                AssemblyReloadEvents.beforeAssemblyReload += Release;
                reload.ExecuteLater(100);
            });
            view.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                EditorApplication.playModeStateChanged -= PlayModeChanged;
                AssemblyReloadEvents.beforeAssemblyReload -= Release;
                Release();
            });
        }

        void PlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredEditMode) reload.ExecuteLater(100);
            else if (state == PlayModeStateChange.ExitingEditMode)
                Fail("Просмотр доступен в режиме редактирования.");
        }

        void BindOrbit()
        {
            image.RegisterCallback<GeometryChangedEvent>(_ => dirty = true);
            image.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0 && evt.button != 1) return;
                image.CapturePointer(evt.pointerId);
                evt.StopPropagation();
            });
            image.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!image.HasPointerCapture(evt.pointerId)) return;
                if ((evt.pressedButtons & 2) != 0)
                    pan += new Vector2(evt.deltaPosition.x, -evt.deltaPosition.y) / image.contentRect.height;
                else
                {
                    yaw += evt.deltaPosition.x * .7f;
                    pitch = Mathf.Clamp(pitch + evt.deltaPosition.y * .5f, -85, 85);
                }
                dirty = true;
                evt.StopPropagation();
            });
            image.RegisterCallback<PointerUpEvent>(evt => image.ReleasePointer(evt.pointerId));
            image.RegisterCallback<WheelEvent>(evt =>
            {
                float next = Mathf.Clamp(zoom * Mathf.Exp(-evt.delta.y * .04f), .45f, 5);
                // Keep the part being inspected under the pointer as the user zooms.
                Vector2 cursor = (evt.localMousePosition - image.contentRect.center) / image.contentRect.height;
                cursor.y = -cursor.y;
                pan = cursor + (pan - cursor) * (next / zoom);
                zoom = next;
                dirty = true;
                evt.StopPropagation();
            });
        }

        void ShowTools(bool loaded)
        {
            source.EnableInClassList("npc-hidden", !loaded || !prefab);
            icon.EnableInClassList("npc-hidden", !loaded);
            playback.EnableInClassList("npc-hidden", !loaded || !clip);
            message.EnableInClassList("npc-hidden", loaded);
        }

        internal static void ApplyAppearance(GameObject root, JToken appearance)
        {
            var avatar = root.AddComponent<NativeAvatarPreview>();
            avatar.ApplyHnpc((int)appearance["index"], appearance);
            if (!avatar.IsReady) throw new InvalidOperationException(avatar.LastError);
        }

        void Load()
        {
            Release();
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                    throw new InvalidOperationException("Просмотр доступен в режиме редактирования.");
                prefab = loadPrefab();
                if (!prefab && draft == null)
                    throw new InvalidOperationException("Модель Unity не найдена.");
                preview = new PreviewRenderUtility();
                var root = new GameObject("NPC preview") { hideFlags = HideFlags.HideAndDontSave };
                preview.AddSingleGO(root);
                if (draft != null) ApplyAppearance(root, draft);
                else
                {
                    var model = Object.Instantiate(prefab, root.transform, false);
                    model.SetActive(true);
                    var animator = model.GetComponentInChildren<Animator>();
                    if (animator)
                    {
                        target = animator.gameObject;
                        animator.fireEvents = false;
                        animator.enabled = false;
                        clips = Motions(animator);
                        if (clips.Length > 0) BindClips();
                    }
                }
                var renderers = root.GetComponentsInChildren<Renderer>().Where(r => r.enabled &&
                    (r is MeshRenderer || r is SkinnedMeshRenderer)).ToArray();
                if (renderers.Length == 0) throw new InvalidOperationException("У модели нет видимых мешей.");
                foreach (var skin in renderers.OfType<SkinnedMeshRenderer>()) skin.updateWhenOffscreen = true;
                bounds = renderers[0].bounds;
                foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);
                preview.camera.orthographic = true;
                preview.camera.clearFlags = CameraClearFlags.SolidColor;
                preview.camera.backgroundColor = new Color32(0, 15, 29, 255);
                preview.lights[0].intensity = 1.1f;
                preview.lights[0].transform.rotation = Quaternion.Euler(35, 155, 0);
                ShowTools(true);
                dirty = true;
                tick.Resume();
            }
            catch (Exception ex) { Fail(ex.Message); }
        }

        internal static AnimationClip[] Motions(Animator animator)
        {
            var actor = animator.GetComponent<NativeNpcAnimator>();
            IEnumerable<AnimationClip> available;
            if (actor) available = actor.GetMotions();
            else
            {
                var controller = animator.runtimeAnimatorController;
                if (!controller) return Array.Empty<AnimationClip>();
                available = controller.animationClips;
            }
            return available.Where(c => c && c.length > 0 && !c.name.StartsWith("Motion.", StringComparison.Ordinal))
                .Distinct().OrderByDescending(c => c.name.StartsWith("stand1", StringComparison.OrdinalIgnoreCase))
                .ThenBy(c => c.name, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        void BindClips()
        {
            rest = target.GetComponentsInChildren<Transform>(true)
                .Select(t => (t, t.localPosition, t.localRotation, t.localScale)).ToArray();
            // Docking another tab detaches the panel. Keep its clip and scrub position,
            // while letting the isolated preview scene go when it is off-screen.
            int previous = Array.FindIndex(clips, c => c.name == motion.value);
            float previousTime = position;
            bool resume = playing;
            motion.choices = clips.Select(c => c.name).ToList();
            int index = Math.Max(0, previous);
            motion.SetValueWithoutNotify(motion.choices[index]);
            SelectClip(index);
            if (previous >= 0)
            {
                position = Mathf.Min(previousTime, clip.length);
                Play(resume);
            }
            clip.SampleAnimation(target, position);
        }

        void SelectClip(int index)
        {
            if (clips == null || index < 0 || index >= clips.Length) return;
            // Many clips key only part of the rig. Never inherit a pose from another clip.
            foreach (var (bone, translation, rotation, scale) in rest)
            {
                bone.SetLocalPositionAndRotation(translation, rotation);
                bone.localScale = scale;
            }
            clip = clips[index];
            position = 0;
            time.SetValueWithoutNotify(0);
            time.highValue = clip.length;
            Play(true);
            dirty = true;
        }

        void Play(bool active)
        {
            playing = active;
            play.text = active ? "Пауза" : "Старт";
            lastTime = EditorApplication.timeSinceStartup;
        }

        void Tick()
        {
            if (preview == null || !dirty && !playing) return;
            var rect = image.contentRect;
            if (!(rect.width > 1 && rect.height > 1) || !image.worldBound.Overlaps(view.panel.visualTree.worldBound)) return;
            try
            {
                if (clip)
                {
                    double now = EditorApplication.timeSinceStartup;
                    if (playing) position = (position + (float)(now - lastTime) * Speeds[speed.index]) % clip.length;
                    lastTime = now;
                    clip.SampleAnimation(target, position);
                    time.SetValueWithoutNotify(position);
                    seconds.text = $"{position:0.00} / {clip.length:0.00}";
                }
                var camera = preview.camera;
                camera.orthographicSize = Mathf.Max(bounds.extents.y, bounds.extents.x * rect.height / rect.width, .1f) * 1.2f / zoom;
                float distance = bounds.extents.magnitude * 2 + 1;
                camera.farClipPlane = distance * 3;
                camera.transform.position = bounds.center + Quaternion.Euler(-pitch, yaw, 0) * Vector3.forward * distance;
                camera.transform.LookAt(bounds.center);
                camera.transform.Translate(-2 * camera.orthographicSize * (Vector3)pan, Space.Self);
                preview.BeginPreview(new Rect(0, 0, rect.width, rect.height), GUIStyle.none);
                try { preview.Render(true); }
                finally { image.image = preview.EndPreview(); }
                image.MarkDirtyRepaint();
                dirty = false;
            }
            catch (Exception ex) { Fail(ex.Message); }
        }

        void Fail(string reason)
        {
            Release();
            ShowTools(false);
            message.text = reason;
        }

        void Release()
        {
            tick.Pause();
            reload.Pause();
            image.image = null;
            preview?.Cleanup();
            preview = null;
            rest = null;
            clips = null;
            clip = null;
            target = null;
            prefab = null;
        }
    }
}
