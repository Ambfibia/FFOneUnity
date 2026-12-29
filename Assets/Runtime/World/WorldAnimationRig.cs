using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public sealed class WorldAnimationRig : MonoBehaviour
    {
        // Indices correspond to the clip's target paths. The instantiated prefab
        // keeps these references when a designer moves or renames a pivot.
        public Transform[] Pivots = Array.Empty<Transform>();

        struct Attachment
        {
            public Transform Child, Parent, Pivot;
            public Vector3 Position, Scale;
            public Quaternion Rotation;
        }

        readonly List<Attachment> attachments = new();

        internal void Attach(Transform child, Transform pivot, bool keepWorldPose)
        {
            if (child.parent == pivot) return;
            WorldObjectRange.MarkDynamic(child);
            attachments.Add(new Attachment
            {
                Child = child,
                Parent = child.parent,
                Pivot = pivot,
                Position = child.localPosition,
                Rotation = child.localRotation,
                Scale = child.localScale
            });
            child.SetParent(pivot, keepWorldPose);
        }

        internal void RestoreHierarchy()
        {
            // Unwind nested billboard substitutions before releasing the rig.
            // A platform or another component may have taken ownership since Awake.
            for (int i = attachments.Count - 1; i >= 0; i--)
            {
                var link = attachments[i];
                if (!link.Child || link.Child.parent != link.Pivot) continue;
                link.Child.SetParent(link.Parent ? link.Parent : null, false);
                link.Child.SetLocalPositionAndRotation(link.Position, link.Rotation);
                link.Child.localScale = link.Scale;
            }
            attachments.Clear();
        }
    }
}
