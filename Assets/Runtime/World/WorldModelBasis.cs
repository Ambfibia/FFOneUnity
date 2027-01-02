using UnityEngine;

namespace FFOne.World
{
    // Geometry is authored Y-up. Existing map TRS and behaviour tracks remain in source space.
    public sealed class WorldModelBasis : MonoBehaviour
    {
        public bool SourceBasisApplied;
        public static readonly Quaternion SourceToAuthoring = Quaternion.Euler(-90, 0, 0);
        public static void ApplySource(GameObject instance)
        {
            var basis = instance.GetComponent<WorldModelBasis>();
            if (!basis || basis.SourceBasisApplied) return;
            var authoringToSource = Quaternion.Inverse(SourceToAuthoring);
            foreach (Transform child in instance.transform)
            {
                child.GetLocalPositionAndRotation(out var position, out var rotation);
                child.SetLocalPositionAndRotation(authoringToSource * position, authoringToSource * rotation);
            }
            basis.SourceBasisApplied = true;
        }
    }
}
