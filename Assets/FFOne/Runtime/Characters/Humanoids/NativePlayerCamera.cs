using System.Collections.Generic;
using UnityEngine;

namespace FFOne
{
    // Unity physics queries run on the main thread. Consume the returned span
    // before repeating a query on the same buffer. A full buffer may be truncated.
    internal sealed class WorldCastBuffer
    {
        RaycastHit[] hits = new RaycastHit[16];

        public System.ReadOnlySpan<RaycastHit> Sphere(Vector3 origin, float radius, Vector3 direction, float distance)
        {
            int count;
            while ((count = Physics.SphereCastNonAlloc(origin, radius, direction, hits, distance,
                ~(1 << 31), QueryTriggerInteraction.Ignore)) == hits.Length)
                System.Array.Resize(ref hits, hits.Length * 2);
            return new System.ReadOnlySpan<RaycastHit>(hits, 0, count);
        }

        public System.ReadOnlySpan<RaycastHit> Ray(Ray ray, float distance, QueryTriggerInteraction triggers, bool sorted = false)
        {
            int count;
            while ((count = Physics.RaycastNonAlloc(ray, hits, distance, ~(1 << 31), triggers)) == hits.Length)
                System.Array.Resize(ref hits, hits.Length * 2);
            // Preserve the relative order of equal-distance NPC triggers.
            if (sorted)
                for (int i = 1; i < count; i++)
                {
                    var hit = hits[i];
                    int j = i;
                    while (j > 0 && hits[j - 1].distance > hit.distance)
                    {
                        hits[j] = hits[j - 1];
                        j--;
                    }
                    hits[j] = hit;
                }
            return new System.ReadOnlySpan<RaycastHit>(hits, 0, count);
        }
    }

    internal sealed class ConversationCamera
    {
        readonly List<Renderer> hidden = new();
        Transform player, subject;
        float subjectHeight;
        GameObject companion;

        // Only undo overrides installed by this conversation. The avatar, equipment
        // and companion keep animating while the world camera faces the speaker.
        internal void Restore()
        {
            if (player is null) return;
            foreach (var renderer in hidden)
                if (renderer) renderer.forceRenderingOff = false;
            hidden.Clear();
            player = null;
            subject = null;
            companion = null;
        }

        void Hide(Transform root)
        {
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer.forceRenderingOff) continue;
                renderer.forceRenderingOff = true;
                hidden.Add(renderer);
            }
        }

        // NPC table height describes the interaction capsule. Sample the posed
        // meshes once so an idle gesture cannot move the camera up and down.
        static float VisibleHeight(Transform speaker, float capsuleHeight)
        {
            float top = 0;
            foreach (var mesh in speaker.GetComponentsInChildren<SkinnedMeshRenderer>())
                if (mesh.enabled && !mesh.forceRenderingOff)
                    top = Mathf.Max(top, mesh.bounds.max.y - speaker.position.y);
            return top > 0 ? Mathf.Min(top, capsuleHeight) : capsuleHeight;
        }

        internal void Frame(Camera view, Transform avatar, Transform speaker, float height,
            GameObject nano = null, bool tutorial = false)
        {
            if (player != avatar || companion != nano)
            {
                Restore();
                player = avatar;
                companion = nano;
                Hide(avatar);
                if (nano) Hide(nano.transform);
            }

            if (subject != speaker)
            {
                subject = speaker;
                subjectHeight = tutorial ? height : VisibleHeight(speaker, height);
            }
            height = Mathf.Max(1, subjectHeight);
            float slope = Mathf.Tan(view.fieldOfView * Mathf.Deg2Rad * .5f);
            // Tutorial pointers expect a full figure left of centre. In the world
            // the face sits just above centre, with room for a greeting above it.
            var focus = speaker.position + Vector3.up * (height * (tutorial ? .48f : .77f));
            var offset = speaker.forward * (height * (tutorial ? .79f : .88f) / slope);
            offset = NativePlayerCamera.ResolveOffset(view, avatar, focus, offset);
            float pan = tutorial ? Mathf.Atan(.2f * view.aspect * slope) * Mathf.Rad2Deg : 0;
            view.transform.SetPositionAndRotation(focus + offset,
                Quaternion.LookRotation(-offset) * Quaternion.Euler(0, pan, 0));
        }
    }

    public static class NativePlayerCamera
    {
        static readonly WorldCastBuffer cameraHits = new();

        public static Vector3 ResolveOffset(Camera camera, Transform player, Vector3 focus, Vector3 offset)
        {
            // Sweep the near plane as well as the camera centre. A centre ray
            // leaves the corners of the image inside rocks at grazing angles.
            float radius = Mathf.Max(.2f, camera.nearClipPlane * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f) * camera.aspect);
            float length = offset.magnitude;
            if (length < .001f) return offset;
            foreach (var hit in cameraHits.Sphere(focus, radius, offset / length, length))
            {
                if (hit.collider.transform.IsChildOf(player)) continue;
                length = Mathf.Min(length, Mathf.Max(.05f, hit.distance - .05f));
            }
            return offset.normalized * length;
        }
    }
}
