using UnityEngine;

namespace FFOne.Integration
{
    public enum AvatarPreviewView { Selection, Creation, Roster, Hud, Inventory }

    public static class AvatarPreviewCamera
    {
        const float HeadOffset = .12f;

        // Primary sharedassets0: Camera0..3 1529/1527/1531/1533,
        // Selection RTCamera1525, Creation RTCamera1540. The height offset is
        // applied AFTER LookAt, exactly as cnSimpleCharRenderCamera.Update.
        public static void Apply(Camera camera, AvatarPreviewView kind, Vector3 target, Quaternion avatarRotation,
            float zoom = 3, Vector3? head = null)
        {
            bool portrait = kind is AvatarPreviewView.Roster or AvatarPreviewView.Hud;
            float distance = kind switch
            {
                AvatarPreviewView.Roster or AvatarPreviewView.Hud => .5f,
                AvatarPreviewView.Inventory => 2.65f,
                AvatarPreviewView.Creation => 2 * zoom / 3,
                _ => 2
            };
            float height = kind switch {
                AvatarPreviewView.Roster => HeadOffset, AvatarPreviewView.Hud => .2f,
                AvatarPreviewView.Creation => .7f, AvatarPreviewView.Inventory => 1, _ => .75f
            };
            if (kind == AvatarPreviewView.Creation && head.HasValue)
            {
                // Blend from the original full-body pose to the same face anchor as the roster portrait.
                float closeUp = Mathf.InverseLerp(3, 1, zoom);
                target = Vector3.Lerp(target, head.Value, closeUp);
                height = Mathf.Lerp(height, HeadOffset, closeUp);
            }
            Quaternion angle = kind == AvatarPreviewView.Hud ? avatarRotation * Quaternion.Euler(0, -20, 0)
                : Quaternion.Euler(portrait ? 0 : -10, 0, 0);
            camera.fieldOfView = 45;
            camera.nearClipPlane = kind == AvatarPreviewView.Hud ? .001f : portrait ? .01f : .3f;
            camera.farClipPlane = kind == AvatarPreviewView.Hud ? 100 : 1000;
            camera.ResetProjectionMatrix();
            if (kind == AvatarPreviewView.Selection)
            {
                // Extend only the lower edge of the old 550 x 583 preview.
                // Preserve both the pixel size of the actor and the top edge.
                const float originalFraction = 583f / 631;
                var lens = camera.projectionMatrix;
                lens.m00 *= originalFraction;
                lens.m11 *= originalFraction;
                lens.m12 = originalFraction - 1;
                camera.projectionMatrix = lens;
            }
            camera.transform.position = target + angle * Vector3.forward * distance;
            camera.transform.LookAt(target);
            camera.transform.position += Vector3.up * height;
        }
    }
}
