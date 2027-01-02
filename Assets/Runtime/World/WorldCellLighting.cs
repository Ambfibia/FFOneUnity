using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.World
{
    // Authored on a cell root alongside its native RenderSettings. Samples contain
    // only values so a camera can still blend across a recently unloaded border.
    [DisallowMultipleComponent]
    public sealed class WorldCellLighting : MonoBehaviour
    {
        [Flags]
        internal enum OpenFaces
        {
            None = 0, MinX = 1, MaxX = 2, MinY = 4, MaxY = 8, MinZ = 16, MaxZ = 32
        }

        [Serializable]
        internal struct Room
        {
            [Tooltip("Coordinates in metres from the south-west corner of this cell.")]
            public Bounds bounds;
            [Tooltip("Continue below the lower face, keeping only the ceiling and walls as boundaries.")]
            public bool extendDown;
            [Tooltip("Faces excluded from the room, for shared doorways and floor boundaries.")]
            public OpenFaces openFaces;
            [Min(0)] public float exposure;
            [Tooltip("Allow outdoor wind inside this room, including in an otherwise enclosed instance.")]
            public bool allowWind;

            internal bool Contains(Vector3 point)
            {
                if (extendDown) point.y = Mathf.Max(bounds.min.y, point.y);
                if (!bounds.Contains(point)) return false;
                var min = bounds.min;
                var max = bounds.max;
                return ((openFaces & OpenFaces.MinX) == 0 || point.x > min.x) &&
                    ((openFaces & OpenFaces.MaxX) == 0 || point.x < max.x) &&
                    (extendDown || (openFaces & OpenFaces.MinY) == 0 || point.y > min.y) &&
                    ((openFaces & OpenFaces.MaxY) == 0 || point.y < max.y) &&
                    ((openFaces & OpenFaces.MinZ) == 0 || point.z > min.z) &&
                    ((openFaces & OpenFaces.MaxZ) == 0 || point.z < max.z);
            }
        }

        [Serializable]
        internal sealed class Settings
        {
            [Range(0, 1)] public float night;
            public Color districtTint = Color.white;
            public Color instanceTint = Color.white;
            [Tooltip("Leave empty to apply the instance tint to every instance in this cell.")]
            public int[] instanceIds = Array.Empty<int>();
            [Tooltip("Instance map IDs with outdoor wind in this cell. Enclosed rooms still need their own opt-in.")]
            public int[] windyInstances = Array.Empty<int>();
            public Color roomFog = new(.035f, .045f, .08f);
            [Min(0)] public float roomDensity = .014f;
            [Tooltip("The first matching room wins. Put smaller rooms before their surroundings.")]
            public Room[] rooms = Array.Empty<Room>();

            internal float Exposure(Vector3 local)
            {
                foreach (var room in rooms)
                    if (room.Contains(local)) return room.exposure;
                return 0;
            }

            internal bool AllowsWind(int map, Vector3 local, bool outdoors)
            {
                foreach (var room in rooms)
                    if (room.Contains(local)) return room.allowWind;
                return outdoors || map > 0 && Array.IndexOf(windyInstances, map) >= 0;
            }

            internal bool AppliesTo(int map) => instanceIds.Length == 0 || Array.IndexOf(instanceIds, map) >= 0;
        }

        [SerializeField] Settings settings = new();

        internal static Settings Read(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
                if (root.TryGetComponent<WorldCellLighting>(out var lighting) && lighting.isActiveAndEnabled)
                    return lighting.settings;
            return null;
        }
    }
}
