using UnityEngine;

namespace FFOne.UI
{
    // Attach to the animated pivot of Nanos whose idles travel out of frame.
    [DisallowMultipleComponent]
    public sealed class NanoPortraitAnchor : MonoBehaviour
    {
        [SerializeField] Vector3 cameraOffset = new Vector3(0, .3f, 1);
        internal Vector3 CameraOffset => cameraOffset;
    }
}
