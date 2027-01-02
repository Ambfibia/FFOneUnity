using UnityEngine;

namespace FFOne.World
{
    // All motors have finished Update. Position the world view before the HUD and billboards.
    [DefaultExecutionOrder(-1100)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera), typeof(AudioListener))]
    internal sealed class WorldCameraHandoff : MonoBehaviour
    {
        NetworkWorldController world;
        Camera lobbyCamera, view;
        AudioListener lobbyListener, listener;
        bool restoreCamera, restoreListener;
        bool resumeView, resumeListener;

        internal static Camera Create(string name, Transform parent, Camera lobbyCamera, AudioListener lobbyListener,
            NetworkWorldController world = null)
        {
            var root = new GameObject(name);
            root.SetActive(false);
            root.transform.SetParent(parent, false);
            root.tag = "MainCamera";
            var handoff = root.AddComponent<WorldCameraHandoff>();
            handoff.world = world;
            handoff.lobbyCamera = lobbyCamera;
            handoff.lobbyListener = lobbyListener;
            var camera = root.GetComponent<Camera>();
            camera.cullingMask = CameraLayers.WorldMask;
            root.SetActive(true);
            return camera;
        }

        void Awake()
        {
            view = GetComponent<Camera>();
            listener = GetComponent<AudioListener>();
            // Claim the lobby pair before either world component starts.
            SuspendView();
        }

        void OnEnable()
        {
            restoreCamera = lobbyCamera && lobbyCamera.enabled;
            restoreListener = lobbyListener && lobbyListener.enabled;
            if (restoreCamera) lobbyCamera.enabled = false;
            if (restoreListener) lobbyListener.enabled = false;
            if (resumeView && view) view.enabled = true;
            if (resumeListener && listener) listener.enabled = true;
        }

        void LateUpdate()
        {
            if (world && world.isActiveAndEnabled) world.ResolveCameraFrame();
        }

        void SuspendView()
        {
            resumeView = view && view.enabled;
            resumeListener = listener && listener.enabled;
            if (resumeView) view.enabled = false;
            if (resumeListener) listener.enabled = false;
        }

        void OnDisable()
        {
            SuspendView();
            if (restoreCamera && lobbyCamera) lobbyCamera.enabled = true;
            if (restoreListener && lobbyListener) lobbyListener.enabled = true;
            restoreCamera = restoreListener = false;
        }
    }
}
