using System;
using System.IO;
using System.Linq;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-200)]
    public sealed class WorldSceneAnimation : MonoBehaviour
    {
        [Serializable]
        public sealed class Target
        {
            public int Slot;
            public string Path;
            public Transform Billboard;
            public Transform[] Models = Array.Empty<Transform>();
        }

        public WorldAnimationClip Clip;
        public WorldAnimationRig Rig;
        public Target[] Targets = Array.Empty<Target>();
        public Transform[] Visibility = Array.Empty<Transform>();
        public bool PlayAutomatically = true;
        public bool AnimateOnlyIfVisible, AnimatePhysics, Loop;

        WorldAnimationPlayer player;
        WorldAnimationRig instance;
        static readonly ProfilerMarker bindAnimation = new("FFOne.World.BindAnimation");
        WorldStreamer loadingStream;
        int activationFrame;
        internal bool Preparing => loadingStream;
        internal Exception PreparationError { get; private set; }
        internal bool Ready => player != null;
        internal int TransformChannels => player?.TransformChannels ?? 0;
        internal int MaterialCurves => player?.MaterialCurves ?? 0;

        void Awake()
        {
            // Physics and always-running animations still need their authored start order.
            if (AnimateOnlyIfVisible && !AnimatePhysics)
            {
                var stream = WorldStreamer.ForScene(gameObject.scene);
                if (stream && !stream.Tutorial && stream.CanMove)
                {
                    loadingStream = stream;
                    activationFrame = Time.frameCount;
                    return;
                }
            }
            Bind();
        }

        void Bind()
        {
            using var marker = bindAnimation.Auto();
            AttachModels();
            player = new WorldAnimationPlayer(this, instance);
        }

        void Update()
        {
            if (loadingStream)
            {
                if (Time.frameCount == activationFrame || !loadingStream.TryBeginAnimationSetup()) return;
                loadingStream = null;
                try { Bind(); }
                catch (Exception error) { PreparationError = error; }
            }
            if (PlayAutomatically) player?.Update(Time.deltaTime);
        }

        void OnDestroy()
        {
            player = null;
            // During scene teardown Unity owns the whole hierarchy. Only undo
            // temporary parenting when removing this component from a live object.
            if (!instance || !gameObject.activeInHierarchy || !gameObject.scene.isLoaded) return;
            instance.RestoreHierarchy();
            CoreUtils.Destroy(instance.gameObject);
            instance = null;
        }

        void AttachModels()
        {
            if (!Clip) throw new InvalidDataException("Missing animation clip on " + name);
            if (!Rig && Clip.Channels.Length != 0)
                throw new InvalidDataException("Missing animation rig on " + name);
            instance = Rig ? Instantiate(Rig, transform, false) : null;
            if (instance && instance.Pivots.Length != Clip.TargetPaths.Length)
                throw new InvalidDataException("Rig and clip targets disagree on " + name);

            foreach (var target in Targets)
            {
                if ((uint)target.Slot >= Clip.TargetPaths.Length || Clip.TargetPaths[target.Slot] != target.Path)
                    throw new InvalidDataException("Invalid target on " + name + " / " + target.Path);
                if (target.Models.Any(model => !model))
                    throw new InvalidDataException("Missing animation model on " + name + " / " + target.Path);
                if (!instance) continue;
                var pivot = instance.Pivots[target.Slot];
                if (!pivot) throw new InvalidDataException("Missing pivot on " + name + " / " + target.Path);
                // A billboard and its motion share one pivot. Preserve the scene reference
                // already held by the camera-facing behaviour, including its children.
                if (target.Billboard)
                {
                    var billboard = target.Billboard;
                    instance.Attach(billboard, pivot.parent, false);
                    billboard.SetLocalPositionAndRotation(pivot.localPosition, pivot.localRotation);
                    billboard.localScale = pivot.localScale;
                    while (pivot.childCount > 0) instance.Attach(pivot.GetChild(0), billboard, false);
                    instance.Pivots[target.Slot] = pivot = billboard;
                }
                foreach (var model in target.Models)
                    if (model != pivot && !pivot.IsChildOf(model)) instance.Attach(model, pivot, true);
            }
        }
    }
}
