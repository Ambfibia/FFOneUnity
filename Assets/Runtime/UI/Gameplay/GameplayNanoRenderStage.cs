using System;
using System.Collections.Generic;
using FFOne.Content;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#if UNITY_EDITOR
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
#endif
using UnityEngine.UIElements;

namespace FFOne.UI
{
    /// <summary>Source NanoClothes/cnSimpleCharRenderCamera presentation, composited into UI Toolkit.</summary>
    public sealed class GameplayNanoRenderStage : MonoBehaviour
    {
        const float PortraitFov = 45;
        static readonly Quaternion PortraitTilt = Quaternion.Euler(-10, 0, 0);
        internal static readonly Vector3 BeltCameraPosition = Vector3.up * .3f + PortraitTilt * (Vector3.forward * .8f);

        sealed class Slot
        {
            public string Resource;
            public Image Target;
            public NativeModelAssets.Request Request;
            public GameObject Model;
            public Camera Camera;
            public RenderTexture Texture;
            public Animation Animation;
            public float CameraOffset;
            public Transform PortraitAnchor;
            public Vector3 CameraPosition;
            public string Idle;
            public float LastIdleTime;
            public Vector2Int PendingSize;
            public int ResizeStableFrames;
            public readonly List<Material> Materials = new List<Material>();
        }
        readonly Slot[] slots = { new Slot(), new Slot(), new Slot() };
        bool disposed;
        bool windowPreview;
#if UNITY_EDITOR
        Scene previewScene;
#endif

        internal static GameplayNanoRenderStage CreateJournalStage() =>
            CreatePreviewStage("Mission Journal Nano", new Vector3(0, -5000, 0));

        internal static GameplayNanoRenderStage CreateInventoryStage() =>
            CreatePreviewStage("Inventory Nano render stage", new Vector3(6000, 1000, 0));

        static GameplayNanoRenderStage CreatePreviewStage(string stageName, Vector3 position)
        {
            var owner = new GameObject(stageName) { hideFlags = HideFlags.HideAndDontSave };
            var stage = owner.AddComponent<GameplayNanoRenderStage>();
            stage.windowPreview = true;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                stage.previewScene = EditorSceneManager.NewPreviewScene();
                SceneManager.MoveGameObjectToScene(owner, stage.previewScene);
            }
#endif
            owner.transform.position = position;
            return stage;
        }

#if UNITY_EDITOR
        internal void RenderEditorFrame()
        {
            if (!disposed && !Application.isPlaying && previewScene.IsValid()) LateUpdate();
        }
#endif

        public void Bind(int index, Image target, string resource, float cameraOffset)
        {
            var slot = slots[index];
            slot.CameraOffset = cameraOffset;
            if (slot.Resource == resource && slot.Target == target) return;
            Release(slot);
            slot.Target = target; slot.Resource = resource;
            if (!string.IsNullOrEmpty(resource)) slot.Request = NativeModelAssets.LoadAsync(resource);
        }

        void LateUpdate()
        {
            bool editing = !Application.isPlaying;
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                if (slot.Request != null && slot.Request.isDone && !slot.Model)
                {
                    var prefab = slot.Request.asset as GameObject;
                    if (!prefab)
                    {
                        Debug.LogError("Nano preview model could not load: " + slot.Resource);
                        slot.Request.Dispose(); slot.Request = null; continue;
                    }
                    slot.Model = Instantiate(prefab, transform);
                    slot.Model.name = "HUD Nano " + i;
                    slot.Model.transform.localPosition = new Vector3(i * 5, 0, 0);
                    slot.Model.transform.localRotation = Quaternion.identity;
                    foreach (var child in slot.Model.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 30;
                    foreach (var collider in slot.Model.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                    // NanoMoveControllerClone.SetMatterial only repairs zero emission on
                    // its UI clones. Keep the library materials untouched.
                    var copies = new Dictionary<Material, Material>();
                    var renderers = slot.Model.GetComponentsInChildren<Renderer>(true);
                    foreach (var renderer in renderers)
                    {
                        var materials = renderer.sharedMaterials;
                        for (int m = 0; m < materials.Length; m++)
                        {
                            var original = materials[m];
                            if (!original || !original.HasProperty("_Emission")) continue;
                            Color emission = original.GetColor("_Emission");
                            if (emission.r != 0 || emission.g != 0 || emission.b != 0) continue;
                            if (!copies.TryGetValue(original, out var copy))
                            {
                                copy = new Material(original) { name = original.name + " (Nano HUD)", hideFlags = HideFlags.DontSave };
                                copy.SetColor("_Emission", new Color(.25f, .25f, .25f, 0));
                                copies.Add(original, copy); slot.Materials.Add(copy);
                            }
                            materials[m] = copy;
                        }
                        renderer.sharedMaterials = materials;
                    }
                    slot.Animation = slot.Model.GetComponentInChildren<Animation>();
                    slot.PortraitAnchor = slot.Model.transform;
                    slot.CameraPosition = windowPreview
                        ? FitPortrait(slot.Model, slot.Animation, renderers, out slot.PortraitAnchor)
                        : BeltCameraPosition;
                    if (slot.Animation)
                    {
                        foreach (AnimationState state in slot.Animation) state.wrapMode = WrapMode.Loop;
                        slot.Animation.cullingType = AnimationCullingType.AlwaysAnimate;
                        var stand = slot.Animation[FFOne.World.NanoClipNames.Resolve(slot.Resource, "stand1")];
                        (stand?.clip ?? slot.Animation.clip)?.SampleAnimation(slot.Model, 0);
                        if (!editing) NextIdle(slot);
                    }
                    var cameraOwner = new GameObject("HUD Nano camera " + i);
                    cameraOwner.transform.SetParent(transform, false);
                    cameraOwner.transform.rotation = Quaternion.LookRotation(PortraitTilt * Vector3.back);
                    slot.Camera = cameraOwner.AddComponent<Camera>();
#if UNITY_EDITOR
                    if (editing) slot.Camera.scene = previewScene;
#endif
                    slot.Camera.cullingMask = 1 << 30;
                    slot.Camera.fieldOfView = PortraitFov; slot.Camera.nearClipPlane = .3f; slot.Camera.farClipPlane = 1000;
                    // Retrobution renders straight into the framebuffer with Depth clear.
                    // A transparent target is required for UI Toolkit composition instead.
                    slot.Camera.clearFlags = CameraClearFlags.SolidColor; slot.Camera.backgroundColor = Color.clear;
                    slot.Camera.allowHDR = false; slot.Camera.allowMSAA = true;
                    slot.Camera.allowDynamicResolution = false;
                    var pipeline = slot.Camera.GetUniversalAdditionalCameraData();
                    pipeline.renderPostProcessing = false; pipeline.antialiasing = AntialiasingMode.None;
                }
                if (!slot.Camera) continue;
                var target = slot.Target;
                bool visible = target?.panel != null && target.visible && target.worldBound.width > 0 && target.worldBound.height > 0;
                slot.Camera.enabled = visible && !editing;
                if (slot.Animation) slot.Animation.enabled = visible && !editing;
                if (!visible) continue;
                if (!editing && slot.Animation && slot.Idle != null)
                {
                    float time = slot.Animation[slot.Idle].normalizedTime;
                    // Imported native clips currently lack the original `end` event.
                    // Restore its stand-mode transition at each completed clip cycle.
                    if (time >= 1 || time < slot.LastIdleTime) NextIdle(slot);
                    else slot.LastIdleTime = time;
                }
                var size = PreviewRenderQuality.Resolution(target);
                bool resize = !slot.Texture;
                if (slot.Texture && (Mathf.Abs(slot.Texture.width - size.x) > 1 || Mathf.Abs(slot.Texture.height - size.y) > 1))
                {
                    if (slot.PendingSize != size) { slot.PendingSize = size; slot.ResizeStableFrames = 1; }
                    else slot.ResizeStableFrames++;
                    resize = slot.ResizeStableFrames >= 3;
                }
                else slot.ResizeStableFrames = 0;
                if (resize)
                {
                    var next = PreviewRenderQuality.Create(size, windowPreview ? name + " " + i : "Animated Nano HUD " + i);
                    if (!next.Create()) { ReleaseObject(next); continue; }
                    var previous = slot.Texture;
                    slot.Texture = next;
                    slot.Camera.targetTexture = slot.Texture;
                    if (!windowPreview)
                    {
                        slot.Camera.projectionMatrix = BeltProjection(target.layout.size, slot.Camera.nearClipPlane, slot.Camera.farClipPlane);
                        target.image = slot.Texture;
                    }
                    slot.ResizeStableFrames = 0;
                    if (previous)
                    {
                        if (target.image == previous) target.image = null;
                        previous.Release();
                        ReleaseObject(previous);
                    }
                }
                slot.Camera.transform.position = slot.PortraitAnchor.position + slot.CameraPosition + Vector3.up * slot.CameraOffset;
                if (windowPreview && target.image != slot.Texture)
                {
                    var request = new UniversalRenderPipeline.SingleCameraRequest { destination = slot.Texture };
                    if (RenderPipeline.SupportsRenderRequest(slot.Camera, request))
                        RenderPipeline.SubmitRenderRequest(slot.Camera, request);
                    else slot.Camera.Render();
                    target.image = slot.Texture;
                }
            }
        }

        // Extend only the top of the original square frustum. The belt, stamina
        // drop and model scale stay anchored to the same pixels during a jump.
        internal static Matrix4x4 BeltProjection(Vector2 size, float near, float far)
        {
            float half = near * Mathf.Tan(PortraitFov * .5f * Mathf.Deg2Rad);
            return Matrix4x4.Frustum(-half, half, -half, half * (2 * size.y / size.x - 1), near, far);
        }

        // Fit the square inventory and journal cameras once, before the first
        // frame. Imported renderer bounds also include attacks and withdrawal.
        internal static Vector3 FitPortrait(GameObject model, Animation animation, Renderer[] renderers, out Transform pivot)
        {
            // A travelling idle needs a moving pivot. Keep a fixed camera offset
            // there so that changes to prefab scale remain visible in the portrait.
            var anchor = model.GetComponentInChildren<NanoPortraitAnchor>();
            pivot = anchor ? anchor.transform : model.transform;
            if (anchor) return anchor.CameraOffset;

            var focus = Vector3.up * .3f;
            if (!animation) return BeltCameraPosition;
            var local = Matrix4x4.TRS(model.transform.position + focus, PortraitTilt, Vector3.one).inverse;
            float slope = Mathf.Tan(PortraitFov * .5f * Mathf.Deg2Rad) * .9f;
            float upper = 0, lower = 0, distance = .8f;
            var baked = new Mesh();
            using var pooled = UnityEngine.Pool.ListPool<Vector3>.Get(out var vertices);
            try
            {
                foreach (AnimationState state in animation)
                {
                    if (state.name is not ("stand1" or "Stand1" or "stand2" or "stand3")) continue;
                    for (int i = 0; i < 8; i++)
                    {
                        state.clip.SampleAnimation(model, state.length * i / 8);
                        foreach (var renderer in renderers)
                        {
                            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                            var matrix = local * renderer.localToWorldMatrix;
                            if (renderer is SkinnedMeshRenderer skin && skin.sharedMesh)
                            {
                                skin.BakeMesh(baked);
                                baked.GetVertices(vertices);
                                foreach (var vertex in vertices) Include(matrix.MultiplyPoint3x4(vertex));
                            }
                            else if (renderer is MeshRenderer)
                            {
                                var bounds = renderer.localBounds;
                                for (int corner = 0; corner < 8; corner++)
                                    Include(matrix.MultiplyPoint3x4(new Vector3(
                                        (corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                                        (corner & 2) == 0 ? bounds.min.y : bounds.max.y,
                                        (corner & 4) == 0 ? bounds.min.z : bounds.max.z)));
                            }
                        }
                    }
                }
            }
            finally { ReleaseObject(baked); }

            // Constrain the camera by the top and bottom frustum planes. Preserve
            // the original height and distance wherever the idle poses already fit.
            distance = Mathf.Max(distance, (upper + lower) * .5f);
            float rise = Mathf.Clamp(0, upper - distance, distance - lower) * slope;
            return focus + PortraitTilt * new Vector3(0, rise, distance);

            void Include(Vector3 vertex)
            {
                upper = Mathf.Max(upper, vertex.z + vertex.y / slope);
                lower = Mathf.Max(lower, vertex.z - vertex.y / slope);
                distance = Mathf.Max(distance, vertex.z + Mathf.Abs(vertex.x) / slope);
            }
        }

        public static float StaminaCameraOffset(float? stamina, bool active) => stamina.HasValue && !active && stamina.Value < .2f
            ? .48f * (1 - Mathf.Clamp01(stamina.Value / .2f)) : 0;

        static void NextIdle(Slot slot)
        {
            string idle = FFOne.World.NanoClipNames.Resolve(slot.Resource, "stand" + UnityEngine.Random.Range(1, 4));
            if (!slot.Animation[idle]) idle = FFOne.World.NanoClipNames.Resolve(slot.Resource, "stand1");
            if (!slot.Animation[idle]) return;
            slot.Idle = idle; slot.LastIdleTime = 0;
            slot.Animation[idle].time = 0;
            slot.Animation.CrossFade(idle, .1f);
        }

        static void Release(Slot slot)
        {
            // The renderer may have detached its tree before OnDestroy runs.
            if (slot.Target?.panel != null && slot.Texture && slot.Target.image == slot.Texture) slot.Target.image = null;
            if (slot.Camera) { slot.Camera.enabled = false; slot.Camera.targetTexture = null; ReleaseObject(slot.Camera.gameObject); }
            if (slot.Model) { slot.Model.SetActive(false); ReleaseObject(slot.Model); }
            if (slot.Texture) { slot.Texture.Release(); ReleaseObject(slot.Texture); }
            foreach (var material in slot.Materials) ReleaseObject(material);
            slot.Materials.Clear(); slot.Idle = null;
            slot.Request?.Dispose(); slot.Request = null;
            slot.Camera = null; slot.PortraitAnchor = null; slot.Model = null; slot.Texture = null; slot.Animation = null;
            slot.Resource = null; slot.Target = null;
        }

        static void ReleaseObject(UnityEngine.Object value)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying) { DestroyImmediate(value); return; }
#endif
            Destroy(value);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (this) enabled = false;
            foreach (var slot in slots) Release(slot);
#if UNITY_EDITOR
            if (previewScene.IsValid())
            {
                EditorSceneManager.ClosePreviewScene(previewScene);
                return;
            }
#endif
            if (this) ReleaseObject(gameObject);
        }
        void OnDestroy()
        {
            // Scene/application teardown can destroy this stage before the
            // frontend disposes its HUD. Mark released ownership in either order.
            if (disposed) return;
            disposed = true;
            foreach (var slot in slots) Release(slot);
        }
    }
}
