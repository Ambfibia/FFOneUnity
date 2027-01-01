using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.World;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    public static class WorldCellPublication
    {
        public static (int visuals, int colliders, int animations, int effects) Prepare(string tile)
        {
            return EnvironmentCellBinding.Read(tile, cell =>
            {
                var geometry = cell.GeometryCounts();
                return (geometry.visuals, geometry.colliders,
                    cell.GetComponentsInChildren<WorldSceneAnimation>(true).Length,
                    cell.GetComponentsInChildren<WorldSceneEffect>(true).Length +
                    cell.GetComponentsInChildren<WorldBarrierPanel>(true).Length);
            });
        }

        public static void RebuildAll()
        {
            foreach (var tile in EnvironmentWorldWorkspace.TileIds())
                EnvironmentWorldWorkspace.Publish(tile);
        }

        internal static void ValidateObjects(Scene cell)
        {
            void Require(Component owner, bool valid, string field)
            {
                if (!valid)
                    throw new InvalidDataException($"Invalid {field} in {cell.name} on {owner.name} ({owner.GetType().Name})");
            }

            void Check(Component owner, Transform[] items, string field, bool required = true)
            {
                Require(owner, items != null && (!required || items.Length > 0) &&
                    items.All(t => t && t.gameObject.scene == cell), field);
            }

            foreach (var panel in cell.GetComponentsInChildren<WorldBarrierPanel>(true))
            {
                Check(panel, new[] { panel.Generator, panel.Glow, panel.Marker, panel.Surface }, "barrier");
                Check(panel, panel.Waves, "waves");
            }
            foreach (var effect in cell.GetComponentsInChildren<WorldSceneEffect>(true))
            {
                Require(effect, effect.Particles.All(p => p.Definition && p.Definition.Prefab &&
                    p.Keys != null && p.Keys.Length > 0), "particles");
                Require(effect, effect.Elements.All(e => e.Definition), "elements");
                Check(effect, effect.SpinTargets, "rotation targets", false);
                Require(effect, effect.SpinTargets.Length == 0 || effect.SpinClip, "rotation clip");
            }
            foreach (var animation in cell.GetComponentsInChildren<WorldSceneAnimation>(true))
            {
                var clip = animation.Clip;
                var rig = animation.Rig;
                Require(animation, clip && (rig || clip.Channels.Length == 0), "animation clip or rig");
                Require(animation, !rig || rig.Pivots.Length == clip.TargetPaths.Length &&
                    rig.Pivots.All(t => t && t.IsChildOf(rig.transform)), "animation pivots");
                Require(animation, clip.Channels.All(c => c.Clip && (uint)c.Target < clip.TargetPaths.Length) &&
                    clip.Materials.All(m => (uint)m.Target < clip.TargetPaths.Length && m.Curve.Times.Length > 0),
                    "animation channel");
                foreach (var target in animation.Targets)
                {
                    Require(animation, (uint)target.Slot < clip.TargetPaths.Length &&
                        target.Path == clip.TargetPaths[target.Slot], "animation path");
                    Require(animation, !target.Billboard || target.Billboard.gameObject.scene == cell, "billboard");
                    Check(animation, target.Models, target.Path, !target.Billboard);
                }
                Check(animation, animation.Visibility, "visibility", false);
            }
            foreach (var board in cell.GetComponentsInChildren<WorldBillboard>(true))
            {
                Check(board, board.Models, "models");
                Check(board, board.Visibility, "visibility", false);
            }
            foreach (var platform in cell.GetComponentsInChildren<MovingWorldPlatform>(true))
            {
                Require(platform, platform.Clip && platform.Mode >= 0 && platform.Mode <= 10, "platform motion");
                Check(platform, platform.Models, "models");
            }
            foreach (var trigger in cell.GetComponentsInChildren<WorldTrigger>(true))
            {
                var volume = trigger.Volume;
                Require(trigger, volume && volume.gameObject == trigger.gameObject && volume.enabled && volume.isTrigger,
                    "trigger collider");
                bool valid = volume switch
                {
                    SphereCollider sphere => sphere.radius > 0 && float.IsFinite(sphere.radius),
                    BoxCollider box => box.size.x > 0 && box.size.y > 0 && box.size.z > 0 && float.IsFinite(box.size.sqrMagnitude),
                    CapsuleCollider capsule => capsule.radius > 0 && capsule.height > 0 &&
                        float.IsFinite(capsule.radius) && float.IsFinite(capsule.height),
                    _ => false
                };
                Require(trigger, valid, "trigger shape");
            }
            var ringKeys = new HashSet<string>();
            foreach (var ring in cell.GetComponentsInChildren<WorldRaceRing>(true))
            {
                Require(ring, !string.IsNullOrWhiteSpace(ring.Key) && ringKeys.Add(ring.Key), "ring");
                Check(ring, ring.Models, "models");
            }
            foreach (var launcher in cell.GetComponentsInChildren<WorldSceneLauncher>(true))
            {
                Require(launcher, launcher.MaximumPower >= launcher.MinimumPower, "launcher");
                Check(launcher, launcher.Models, "models");
            }
            foreach (var slope in cell.GetComponentsInChildren<WorldSceneSlope>(true))
            {
                Check(slope, slope.Models, "models");
                Check(slope, slope.Waypoints, "waypoints");
                Require(slope, slope.Waypoints.Length >= 2 && slope.Speed > 0, "slope path");
            }
            foreach (var pad in cell.GetComponentsInChildren<WorldSceneJumpPad>(true))
            {
                Check(pad, pad.Models, "models");
                Require(pad, pad.Power > 0 && float.IsFinite(pad.Power), "jump pad");
            }
            foreach (var route in cell.GetComponentsInChildren<WorldSceneZipline>(true))
                Require(route, float.IsFinite(route.Speed) && route.Speed != 0 && route.From != route.To, "zipline");
        }
    }
}
