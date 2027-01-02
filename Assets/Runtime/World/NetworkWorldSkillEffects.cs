using System.Collections;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.Tutorial;
using UnityEngine;

namespace FFOne.World
{
    internal static class WorldCombatEffects
    {
        static WorldNanoEffectLibrary library;
        static bool attempted;
        internal static TutorialEffectPlayback Find(int id, int fallback = 0)
        {
            if (id <= 0) return null;
            if (!attempted) { attempted = true; library = Resources.Load<WorldNanoEffectLibrary>("WorldCombatEffects"); }
            if (library)
                foreach (var effect in library.Effects) if (effect && effect.Id == id) return effect;
            var published = WorldNanoEffectLibrary.Find(id);
            if (published) return published;
            var definition = EffectPrefabs.Load(EffectPrefabs.Resource(id));
            if (!definition) definition = EffectPrefabs.Load(EffectPrefabs.Resource(id, projectile: true));
            if (definition && definition.Id == id) return definition;
            return fallback > 0 ? Find(fallback) : null;
        }
    }
    public sealed partial class NetworkWorldController
    {
        internal sealed class SkillProjectile
        {
            internal int Particle, Impact, ParticleFallback, ImpactFallback;
            internal float Duration, Delay, Scale, ImpactScale;
            internal string SourceLink, TargetLink, ImpactSound;
        }
        static Dictionary<int, SkillProjectile> skillProjectiles;
        static Dictionary<int, SkillProjectile> ReadSkillProjectiles()
        {
            // The editable Unity table adds skill routes beyond the initial import.
            // Use the original effect whenever available, otherwise its published substitute.
            var rows = NativeData.Object("effects/skill-hits/projectiles")["projectiles"];
            return rows.ToDictionary(r => (int)r["id"], r => new SkillProjectile {
                Particle = (int)r["particle"], Impact = (int)r["impact"], Duration = (float)r["duration_seconds"],
                // BulletMoveScript.GetSuccScale applies this multiplier to the authored scale.
                Delay = (float)r["hide_seconds"], Scale = (float)r["scale"], ImpactScale = (float)r["impact_scale"] * 1.3f,
                SourceLink = (string)r["source_link"], TargetLink = (string)r["target_link"],
                ParticleFallback = (int?)r["particle_fallback"] ?? 0,
                ImpactFallback = (int?)r["impact_fallback"] ?? 0,
                ImpactSound = (string)r["impact_sound"] });
        }

        internal static SkillProjectile SkillProjectileFor(WorldSkillDefinition skill, bool casterHeal, int styleOffset = 0)
        {
            // SkillResultDistributor routes the healing half of Leech through skill 10.
            if (skill?.Type == 30 && casterHeal) skill = WorldSkillCatalog.Load().Find(10);
            if (skill == null || skill.TargetEffect <= 0) return null;
            skillProjectiles ??= ReadSkillProjectiles();
            return skillProjectiles.TryGetValue(skill.TargetEffect + styleOffset, out var row) ? row : null;
        }

        internal void PresentSkill(int skill, WorldEntityKind casterKind, int casterId, IReadOnlyList<NanoSkillEffect> results, int styleOffset = 0)
        {
            if (results.Count == 0 || !ownedRoot || !Player) return;
            // The authored drain impact already emits the potion and boost sprites.
            var definition = WorldSkillCatalog.Load().Find(skill);
            if (definition == null || definition.TargetEffect <= 0) return;
            var caster = SkillTarget(casterKind, casterId, out float sourceHeight);
            if (!caster) return;
            if (casterKind == WorldEntityKind.Player)
            {
                var nano = SkillNano(caster);
                if (nano && nano.Model)
                {
                    caster = nano.Model.transform;
                    sourceHeight = 0;
                }
            }
            foreach (var result in results)
            {
                if (result.Protected) continue;
                var row = SkillProjectileFor(definition, result.Kind == casterKind && result.Id == casterId, styleOffset);
                if (row == null) continue;
                var target = SkillTarget(result.Kind, result.Id, out float height);
                if (!target) continue;
                // MakeCorruptionSkillBullet follows the struck Nano. A recall leaves the avatar as target.
                if (result.Corruption != CorruptionOutcome.None)
                {
                    var nano = SkillNano(target);
                    if (nano && nano.NanoId == result.NanoId && nano.Model)
                    {
                        target = nano.Model.transform;
                        height = 0;
                    }
                }
                StartCoroutine(SkillFlight(ownedRoot, row, caster, sourceHeight, target, height, result));
            }
        }

        WorldNanoCompanion SkillNano(Transform target)
        {
            if (target == Player) return LocalNano;
            return target.TryGetComponent<NetworkEntityView>(out var actor) ? actor.Nano : null;
        }

        Transform SkillTarget(WorldEntityKind kind, int id, out float height)
        {
            height = .8f;
            if (kind == WorldEntityKind.Player && id == projectilePlayerId)
            {
                if (motor) height = motor.center.y;
                return Player;
            }
            var view = Replicas ? Replicas.FindActor(kind, id) : null;
            if (view && view.Definition != null) height = view.Definition.Height * .5f;
            return view ? view.transform : null;
        }

        static Transform Link(Transform root, string name) => !root || string.IsNullOrEmpty(name) || name == "\"" ? null :
            root.GetComponentsInChildren<Transform>(true).FirstOrDefault(node => node.name == name);

        IEnumerator SkillFlight(GameObject owner, SkillProjectile row, Transform source, float sourceHeight,
            Transform target, float targetHeight, NanoSkillEffect result)
        {
            var carried = WorldCombatEffects.Find(row.Particle, row.ParticleFallback);
            var impact = WorldCombatEffects.Find(row.Impact, row.ImpactFallback);
            if (!carried && !impact && string.IsNullOrEmpty(row.ImpactSound)) yield break;
            // BulletMoveScript starts a separate flight timer after the hidden phase.
            Vector3 position = source.position + Vector3.up * sourceHeight;
            if (row.Delay > 0) yield return new WaitForSeconds(row.Delay);
            if (!owner || owner != ownedRoot || !target) yield break;
            var fire = Link(source, row.SourceLink);
            if (fire) position = fire.position;
            else if (source) position = source.position + Vector3.up * sourceHeight;
            var anchor = Link(target, row.TargetLink);
            Vector3 Destination() => anchor ? anchor.position : target.position + Vector3.up * targetHeight;
            var flight = carried ? NativeCombatEffect.Spawn(owner.transform, carried, View, position, row.Scale) : null;
            Quaternion facing = Quaternion.identity;
            float remaining = row.Duration;
            while (owner && owner == ownedRoot && target)
            {
                Vector3 direction = Destination() - position;
                if (direction.sqrMagnitude > .000001f) facing = Quaternion.LookRotation(direction);
                if (flight) flight.transform.SetPositionAndRotation(position, facing);
                if (remaining <= 0) break;
                yield return null;
                if (!target) break;
                position = Vector3.Lerp(position, Destination(), Time.deltaTime / remaining);
                remaining -= Time.deltaTime;
            }
            if (flight) Destroy(flight);
            if (!owner || owner != ownedRoot || !target) yield break;
            Vector3 end = Destination();
            bool charging = result.Kind == WorldEntityKind.Npc && corruptionWarnings.ContainsKey(result.Id);
            if (impact && !charging && row.ImpactScale > 0)
                NativeCombatEffect.Spawn(owner.transform, impact, View, end, row.ImpactScale).transform.rotation = facing;
            if (!string.IsNullOrEmpty(row.ImpactSound)) PlaySkillSound(owner.transform, row.ImpactSound, end);
        }

        void PlaySkillSound(Transform parent, string cue, Vector3 point)
        {
            float volume = FFOne.UI.FrontendController.AudioGain(Preferences, "effects");
            NativeCombatEffect.PlayImpactSound(parent, cue, point, volume);
        }

        internal void PresentHealingTick(IReadOnlyList<NanoSkillEffect> results)
        {
            foreach (var effect in results)
            {
                if (!effect.Hp.HasValue) continue;
                var target = SkillTarget(effect.Kind, effect.Id, out float height);
                if (!target) continue;
                float scale = target.TryGetComponent<NetworkEntityView>(out var actor) && actor.Definition != null
                    ? actor.Definition.Radius * 2 : 1;
                NativeCombatEffect.Spawn(target, 54, scale, false, View, -1, target.position + Vector3.up * height);
            }
        }
    }
}
