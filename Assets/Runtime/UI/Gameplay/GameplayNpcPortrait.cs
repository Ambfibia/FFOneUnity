using System;
using System.Collections.Generic;
using FFOne.Content;
using FFOne.Integration;
using FFOne.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    // Render the live actor, including the pose and equipment already applied by replication.
    internal sealed class GameplayNpcPortrait : IDisposable
    {
        readonly Image image;
        readonly Func<Transform> resolve;
        readonly int width, height;
        readonly float distance, elevation, angle;
        readonly bool frameHead, includeEffects;
        readonly Vector3? worldOrbit;
        readonly EventCallback<AttachToPanelEvent> onAttach;
        readonly EventCallback<DetachFromPanelEvent> onDetach;
        Transform previous;
        readonly Dictionary<GameObject, int> originalLayers = new();
        readonly List<Renderer> renderers = new();
        const int Layer = CameraLayers.Portrait;
        Camera camera;
        GeneratedRenderResources cameraOwner;
        RenderTexture target, composite;
        Material compositor;
        Transform head;
        Transform neck;
        bool playerHud;

        internal static GameplayNpcPortrait ForPlayer(Image image, Func<NetworkEntityView> resolve)
        {
            return new GameplayNpcPortrait(image, resolve, 128, 128, .5f, 1.4f, -20) { playerHud = true };
        }

        public GameplayNpcPortrait(Image image, Func<NetworkEntityView> resolve, int width, int height,
            float distance, float elevation, float angle, bool frameHead = false,
            Vector3? worldOrbit = null, bool includeEffects = false)
            : this(image, () => resolve() is { } actor && actor ? actor.transform : null, width, height,
                distance, elevation, angle, frameHead, worldOrbit, includeEffects)
        {
        }

        internal GameplayNpcPortrait(Image image, Func<Transform> resolve, int width, int height,
            float distance, float elevation, float angle, bool frameHead = false,
            Vector3? worldOrbit = null, bool includeEffects = false)
        {
            this.image = image; this.resolve = resolve; this.width = width; this.height = height;
            this.distance = distance; this.elevation = elevation; this.angle = angle;
            this.frameHead = frameHead;
            this.worldOrbit = worldOrbit;
            this.includeEffects = includeEffects;
            onAttach = _ => Attach();
            onDetach = _ => Release();
            if (image.panel != null) Attach();
            image.RegisterCallback(onAttach);
            image.RegisterCallback(onDetach);
        }

        void Attach()
        {
            if (camera || !Application.isPlaying) return;
            if (cameraOwner) Release();
            try
            {
                var root = new GameObject("NPC portrait: " + image.name);
                cameraOwner = GeneratedRenderResources.For(root);
                cameraOwner.Destroyed += CameraDestroyed;
                camera = root.AddComponent<Camera>();
                ConfigureCamera();
            }
            catch
            {
                Release();
                throw;
            }
        }

        void ConfigureCamera()
        {
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = Color.clear;
            camera.cullingMask = 1 << Layer; camera.fieldOfView = 45;
            camera.nearClipPlane = worldOrbit.HasValue ? .3f : .2f;
            camera.farClipPlane = 5; camera.depth = -20;
            PreviewRenderQuality.Configure(camera);
            target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { name = image.name };
            if (!target.Create()) { Release(); return; }
            camera.targetTexture = target;
            var shader = includeEffects ? Resources.Load<Shader>("StationPortraitComposite") : null;
            if (shader)
            {
                compositor = cameraOwner.Own(new Material(shader) { hideFlags = HideFlags.HideAndDontSave });
                composite = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) { name = image.name + " composite" };
                if (!composite.Create()) { Release(); return; }
            }
            image.image = composite ? composite : target;
            RenderPipelineManager.beginCameraRendering += BeforeRender;
            RenderPipelineManager.endCameraRendering += AfterRender;
        }

        void BeforeRender(ScriptableRenderContext context, Camera rendering)
        {
            if (rendering != camera) return;
            RestoreLayers();
            var actor = resolve();
            if (!actor || !actor.gameObject.activeInHierarchy) return;
            var root = actor;
            Quaternion orbit = worldOrbit.HasValue
                ? Quaternion.Euler(worldOrbit.Value)
                : root.rotation * Quaternion.Euler(0, angle, 0);
            Vector3 direction = orbit * Vector3.forward;
            float height=elevation;
            // A live HNPC's root is at its feet. Bind the head once its async rig is present.
            if (frameHead)
            {
                if (previous != actor) { previous = actor; head = null; }
                if(!head)
                    foreach(var bone in root.GetComponentsInChildren<Transform>())
                        if(bone.name=="Bip01 Head"){head=bone;break;}
                if(head) height=head.position.y-root.position.y-.12f;
            }
            if (playerHud)
            {
                if (previous != actor) { previous = actor; neck = null; }
                if (!neck)
                    foreach (var bone in root.GetComponentsInChildren<Transform>())
                        if (bone.name == "Bip01 Neck") { neck = bone; break; }
                if (!neck) return;
                AvatarPreviewCamera.Apply(camera, AvatarPreviewView.Hud, neck.position, root.rotation);
            }
            else camera.transform.SetPositionAndRotation(root.position + direction * distance + Vector3.up * height,
                Quaternion.LookRotation(-direction, Vector3.up));
            actor.GetComponentsInChildren(false, renderers);
            foreach (var renderer in renderers)
            {
                bool mesh = renderer is MeshRenderer or SkinnedMeshRenderer;
                bool effect = includeEffects && (renderer is ParticleSystemRenderer or TrailRenderer or LineRenderer);
                if ((!mesh && !effect) || !renderer.enabled) continue;
                var go = renderer.gameObject;
                if (originalLayers.TryAdd(go, go.layer)) go.layer = Layer;
            }
        }

        void AfterRender(ScriptableRenderContext context, Camera rendering)
        {
            if (rendering != camera) return;
            RestoreLayers();
            if (!composite || !compositor) return;
            var previousTarget = RenderTexture.active;
            try { Graphics.Blit(target, composite, compositor); }
            finally { RenderTexture.active = previousTarget; }
        }

        void RestoreLayers()
        {
            foreach (var entry in originalLayers) if (entry.Key) entry.Key.layer = entry.Value;
            originalLayers.Clear();
        }

        public void Dispose()
        {
            if (!image.resourcesReleased)
            {
                image.UnregisterCallback(onAttach);
                image.UnregisterCallback(onDetach);
            }
            Release();
        }

        void CameraDestroyed() => Release(destroyCamera: false);

        void Release(bool destroyCamera = true)
        {
            RenderPipelineManager.beginCameraRendering -= BeforeRender;
            RenderPipelineManager.endCameraRendering -= AfterRender;
            RestoreLayers();
            renderers.Clear();
            previous = head = neck = null;
            if (!image.resourcesReleased && (target && image.image == target || composite && image.image == composite))
                image.image = null;
            if (camera) { camera.enabled = false; camera.targetTexture = null; }
            if (cameraOwner)
            {
                cameraOwner.Destroyed -= CameraDestroyed;
                if (destroyCamera) UnityEngine.Object.Destroy(cameraOwner.gameObject);
            }
            if (target) { target.Release(); UnityEngine.Object.Destroy(target); }
            if (composite) { composite.Release(); UnityEngine.Object.Destroy(composite); }
            cameraOwner = null; camera = null; target = null; composite = null; compositor = null;
        }
    }
}
