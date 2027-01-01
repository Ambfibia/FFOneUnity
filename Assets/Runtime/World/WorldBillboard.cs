using System;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-250)]
    public sealed class WorldBillboard : MonoBehaviour
    {
        [Range(0, 4)] public int Mode;
        public Transform[] Models = Array.Empty<Transform>();
        [Tooltip("Optional visibility sources. Defaults to the models on this billboard.")]
        public Transform[] Visibility = Array.Empty<Transform>();

        Camera view;
        Renderer[] renderers;
        WorldStreamer.CellPreparation preparation;
        internal bool Ready => renderers != null;

        internal static WorldBillboard Attach(Transform target, int mode, Camera view = null)
        {
            if (!target.TryGetComponent<WorldBillboard>(out var board))
                board = target.gameObject.AddComponent<WorldBillboard>();
            board.Mode = mode;
            if (view) board.view = view;
            return board;
        }

        void Awake()
        {
            // Scene models must attach before the visual animations that share
            // their pivots. Effect prefabs already own their children.
            if (Models.Length != 0) preparation = WorldStreamer.PreparationFor(gameObject.scene);
            if (preparation == null) Bind();
        }

        void OnEnable() => preparation?.Register();
        void OnDisable() => preparation?.Unregister();

        void Update()
        {
            if (preparation == null || !preparation.TryBegin()) return;
            var cell = preparation;
            preparation = null;
            try { Bind(); cell.Unregister(); }
            catch (Exception error) { cell.Unregister(error); }
        }

        void Bind()
        {
            foreach (var model in Models)
            {
                if (!model) throw new InvalidOperationException("Missing billboard model on " + name);
                WorldObjectRange.MarkDynamic(model);
                if (model != transform && !transform.IsChildOf(model)) model.SetParent(transform, true);
            }
            WorldObjectRange.MarkDynamic(transform);
            // Effect prefabs already own their renderers under the camera-facing pivot.
            var sources = Visibility.Length > 0 ? Visibility : Models;
            renderers = sources.Length > 0
                ? WorldObjectRange.RenderersOf(sources)
                : GetComponentsInChildren<Renderer>(true);
            if (!view) view = WorldStreamer.ViewFor(gameObject.scene);
        }

        void LateUpdate()
        {
            // Modes 2–4 keep the authored orientation.
            if (!Ready || Mode > 1 || renderers.Length > 0 && !WorldObjectRange.AnyVisible(renderers)) return;
            if (!view) view = WorldStreamer.ViewFor(gameObject.scene);
            if (!view) return;
            if (Mode == 0)
            {
                transform.rotation = view.transform.rotation;
                return;
            }
            var forward = view.transform.forward;
            forward.y = 0;
            if (forward.sqrMagnitude > .00001f) transform.rotation = Quaternion.LookRotation(forward);
        }
    }
}
