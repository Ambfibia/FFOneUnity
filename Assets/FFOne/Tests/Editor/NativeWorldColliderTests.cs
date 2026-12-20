using System.Linq;
using System.Reflection;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class NativeWorldColliderTests
    {
        // Preview scenes isolate editor objects. Copy the actual authored collider
        // geometry and transforms into the physics scene used by the controller.
        static Collider CopyCollider(Collider source, Transform parent)
        {
            var host = new GameObject(source.name);
            host.transform.SetParent(parent, false);
            host.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            host.transform.localScale = source.transform.lossyScale;
            var copy = (Collider)host.AddComponent(source.GetType());
            EditorUtility.CopySerialized(source, copy);
            return copy;
        }

        [Test]
        public void OriginalPlayerCapsulePassesTheTutorialJumpRoute()
        {
            EnvironmentCellBinding.Read("map_01_01", cell =>
            {
                var root = new GameObject("tutorial route collision regression");
                try
                {
                    foreach (var collider in cell.GetComponentsInChildren<Collider>(true))
                        if (collider.enabled && !collider.isTrigger && !(collider is TerrainCollider))
                            CopyCollider(collider, root.transform);
                    Physics.SyncTransforms();
                    var player = new GameObject("original OwnUser capsule"); player.transform.SetParent(root.transform, false);
                    player.transform.position = new Vector3(555.82f, -105, 654.2f);
                    var motor = player.AddComponent<CharacterController>(); NativePlayerMotor.Configure(motor);
                    var destination = new Vector3(566, -99, 665);
                    float vertical = 0; int jumps = 0;
                    // Walk and jump over the original rocks; no ground snaps or warps.
                    for (int tick = 0; tick < 800; tick++)
                    {
                        var direction = Vector3.ProjectOnPlane(destination - player.transform.position, Vector3.up);
                        if (motor.isGrounded && vertical <= 0 && direction.magnitude > .15f)
                        { vertical = 5.68f; jumps++; }
                        else vertical = Mathf.Max(-10, vertical - 10 / 60f);
                        motor.Move((direction.magnitude > .15f ? direction.normalized * .1f : Vector3.zero) + Vector3.up * (vertical / 60f) - Vector3.one * .000001f);
                        if (motor.isGrounded && Vector3.Distance(player.transform.position, destination) < 3) break;
                    }
                    Assert.That(jumps, Is.GreaterThan(0));
                    Assert.That(motor.isGrounded, Is.True, "The jump lesson requires landing before progressing.");
                    Assert.That(Vector3.Distance(player.transform.position, destination), Is.LessThan(3), "The original jump marker must be reachable using the production capsule and authored meshes.");
                }
                finally { Object.DestroyImmediate(root); }
                return true;
            });
        }

        [Test]
        public void OriginalPlayerCapsuleFitsANativeWidthPassage()
        {
            var root = new GameObject("native passage regression");
            try
            {
                foreach (float x in new[] { -.85f, .85f })
                {
                    var wall = new GameObject("wall"); wall.transform.SetParent(root.transform, false);
                    wall.transform.position = new Vector3(x, 1, 0);
                    wall.AddComponent<BoxCollider>().size = new Vector3(1, 2, 8);
                }
                var player = new GameObject("OwnUser"); player.transform.SetParent(root.transform, false);
                player.transform.position = new Vector3(0, 0, -3);
                var motor = player.AddComponent<CharacterController>(); NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                for (int tick = 0; tick < 120; tick++) motor.Move(Vector3.forward * .05f);
                Assert.That(player.transform.position.z, Is.GreaterThan(2.9f), "A 0.7 m passage admits the original 0.6 m capsule.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(907f, 685f)]
        [TestCase(908f, 682f)]
        public void PublishedTutorialBridgeHasAnUpwardSupportingFace(float x, float z)
        {
            EnvironmentCellBinding.Read("map_01_01", cell =>
            {
                var first = cell.Bindings.Single(b => !b.Visual && b.SourceNode == "BuildPlayer-Map_01_01#5931");
                var bridge = first.Target.GetComponent<MeshCollider>().sharedMesh;
                var placements = cell.GetComponentsInChildren<MeshCollider>(true).Where(c => c.sharedMesh == bridge).ToArray();
                Assert.That(placements.Length, Is.GreaterThanOrEqualTo(7));
                bool supported = false;
                var root = new GameObject("authored bridge collision regression");
                try
                {
                    foreach (var placement in placements)
                    {
                        var collider = CopyCollider(placement, root.transform);
                        Physics.SyncTransforms();
                        if (!collider.Raycast(new Ray(new Vector3(x, 14, z), Vector3.down), out var hit, 4)) continue;
                        Assert.That(hit.normal.y, Is.GreaterThan(.9f));
                        Assert.That(hit.point.y, Is.InRange(11f, 11.2f));
                        supported = true;
                    }
                    Assert.That(supported, Is.True, "The authored NPC spawn must hit the front face of the bridge floor.");
                }
                finally { Object.DestroyImmediate(root); }
                return true;
            });
        }

        [Test]
        public void TutorialWaterRetainsAnUpwardFrontFace()
        {
            EnvironmentCellBinding.Read("map_01_01", cell =>
            {
                var binding = cell.Bindings.Single(b => !b.Visual && b.SourceNode == "BuildPlayer-Map_01_01#5519");
                var source = binding.Target.GetComponent<MeshCollider>();
                var mesh = source.sharedMesh;
                var vertices = mesh.vertices;
                var indices = mesh.triangles;
                int triangle = Enumerable.Range(0, indices.Length / 3).First(i =>
                    Mathf.Abs(Vector3.Cross(vertices[indices[i * 3 + 1]] - vertices[indices[i * 3]],
                        vertices[indices[i * 3 + 2]] - vertices[indices[i * 3]]).y) > .1f) * 3;
                var point = (vertices[indices[triangle]] + vertices[indices[triangle + 1]] + vertices[indices[triangle + 2]]) / 3;
                var host = new GameObject("tutorial water collision regression");
                try
                {
                    var collider = CopyCollider(source, host.transform);
                    Physics.SyncTransforms();
                    point = collider.transform.TransformPoint(point);
                    Assert.That(collider.Raycast(new Ray(point + Vector3.up * 10, Vector3.down), out var hit, 20), Is.True);
                    Assert.That(hit.normal.y, Is.GreaterThan(.5f));
                }
                finally { Object.DestroyImmediate(host); }
                return true;
            });
        }

        [Test]
        public void StreamingWaitsForInitializationBeforeUsingItsDependencies()
        {
            var host = new GameObject("stream initialization regression");
            var catalog = ScriptableObject.CreateInstance<WorldCatalog>();
            try
            {
                var stream = host.AddComponent<WorldStreamer>();
                typeof(WorldStreamer).GetProperty(nameof(WorldStreamer.Catalog)).SetValue(stream, catalog);
                Assert.DoesNotThrow(() => typeof(WorldStreamer).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(stream, null));
                Assert.That(stream.IsReady, Is.False);
            }
            finally { Object.DestroyImmediate(host); Object.DestroyImmediate(catalog); }
        }
    }
}
