using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    internal sealed class WorldCameraHandoff : MonoBehaviour
    {
        Camera lobbyCamera;
        AudioListener lobbyListener;
        bool restoreCamera, restoreListener;

        internal static Camera Create(string name, Transform parent, Camera lobbyCamera, AudioListener lobbyListener)
        {
            var root = new GameObject(name);
            root.SetActive(false);
            root.transform.SetParent(parent, false);
            root.tag = "MainCamera";
            var handoff = root.AddComponent<WorldCameraHandoff>();
            handoff.lobbyCamera = lobbyCamera;
            handoff.lobbyListener = lobbyListener;
            var view = root.AddComponent<Camera>();
            view.cullingMask = CameraLayers.WorldMask;
            root.AddComponent<AudioListener>();
            root.SetActive(true);
            return view;
        }

        void OnEnable()
        {
            restoreCamera = lobbyCamera && lobbyCamera.enabled;
            restoreListener = lobbyListener && lobbyListener.enabled;
            if (restoreCamera) lobbyCamera.enabled = false;
            if (restoreListener) lobbyListener.enabled = false;
        }

        void OnDisable()
        {
            if (restoreCamera && lobbyCamera) lobbyCamera.enabled = true;
            if (restoreListener && lobbyListener) lobbyListener.enabled = true;
            restoreCamera = restoreListener = false;
        }
    }
}
