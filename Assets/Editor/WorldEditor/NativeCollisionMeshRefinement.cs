using System.Collections.Generic;
using FFOne.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.Editor
{
    public static class NativeCollisionMeshRefinement
    {
        public static bool Refine(Mesh mesh, float maximumEdge = 256)
        {
            var vertices = new List<Vector3>(mesh.vertices);
            var indices = new List<int>(mesh.triangles);
            if (!CollisionTriangles.Refine(vertices, indices, maximumEdge)) return false;
            if (vertices.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            return true;
        }
    }
}
