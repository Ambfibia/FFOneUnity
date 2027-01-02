using System.Collections.Generic;
using FFOne.Network;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        readonly Dictionary<int, DecalProjector> eruptions = new();

        readonly Dictionary<int, GameObject> corruptionWarnings = new();
        static readonly string[] CorruptionSounds = { "CorruptionAtypeCasting", "CorruptionBtypeCasting", "CorruptionCtypeCasting" };

        internal void ReceiveCorruptionReady(byte[] payload)
        {
            Protocol0104.RequireSize(payload, 20);
            int npc = Protocol0104.Read32(payload, 0), style = Protocol0104.Read16(payload, 6);
            if (style < 0 || style >= CorruptionSounds.Length) throw new ProtocolException("Unknown corruption style.");
            CancelEruption(npc);
            var caster = Replicas ? Replicas.FindNpc(npc) : null;
            if (!caster || caster.Definition == null) return;
            var center = Link(caster.transform, "center");
            var group = new GameObject("Corruption warning " + npc);
            group.transform.SetParent(center ? center : caster.transform, false);
            if (center) group.transform.localRotation = Quaternion.Euler(90, 0, 0);
            corruptionWarnings[npc] = group;
            void Add(int id)
            {
                var definition = WorldCombatEffects.Find(id);
                if (definition) NativeCombatEffect.Spawn(group.transform, definition, View, null, caster.Definition.Radius * 2);
            }
            Add(530 + style);
            if (caster.Definition.Sound == 2) Add(592);
            PlaySkillSound(caster.transform, CorruptionSounds[style], caster.transform.position);
        }

        internal void ReceiveEruption(ProtocolFrame frame)
        {
            var p = frame.Payload;
            if (frame.PacketType == 0x31000025)
            {
                Protocol0104.RequireSize(p, 4);
                CancelEruption(Protocol0104.Read32(p, 0));
                return;
            }
            if (frame.PacketType == 0x31000020) Protocol0104.RequireSize(p, 20);
            else if (p == null || p.Length < 28) throw new ProtocolException("Missing NPC skill hit header.");
            int npc = Protocol0104.Read32(p, 0), skill = Protocol0104.Read16(p, 4);
            var caster = Replicas ? Replicas.FindNpc(npc) : null;
            if (!caster || caster.Definition == null || skill <= 0 || caster.Definition.EruptionSkill != skill) return;
            var point = WorldCoordinates.FromServer(Protocol0104.Read32(p, 8), Protocol0104.Read32(p, 12), Protocol0104.Read32(p, 16));
            CancelEruption(npc);
            if (frame.PacketType == 0x31000020)
            {
                float diameter = (WorldSkillCatalog.Load().Find(skill)?.Area ?? 0) * 2f * 1.414f * 1.3f;
                if (diameter <= 0) return;
                var mark = ProjectEruption(ownedRoot.transform, point, diameter);
                mark.name = "Eruption warning " + npc;
                eruptions[npc] = mark;
                Destroy(mark.gameObject, 3);
                PlaySkillSound(caster.transform, "MegaAttackSpell", caster.transform.position);
            }
            else
            {
                var effect = WorldCombatEffects.Find(766);
                if (effect) NativeCombatEffect.Spawn(ownedRoot.transform, effect, View, point, .6f);
                PlaySkillSound(caster.transform, "MegaAttackMissile", point);
            }
        }

        internal void CancelEruption(int npc)
        {
            if (corruptionWarnings.Remove(npc, out var warning) && warning) Destroy(warning);
            if (eruptions.Remove(npc, out var mark) && mark) Destroy(mark.gameObject);
        }
        internal void ClearEruptions()
        {
            foreach (var warning in corruptionWarnings.Values) if (warning) Destroy(warning);
            corruptionWarnings.Clear();
            foreach (var mark in eruptions.Values) if (mark) Destroy(mark.gameObject);
            eruptions.Clear();
        }

        internal static DecalProjector ProjectEruption(Transform parent, Vector3 point, float diameter)
        {
            var prefab = Resources.Load<GameObject>("EruptionWarning");
            var projector = Instantiate(prefab, point, prefab.transform.rotation, parent).GetComponent<DecalProjector>();

            // Keep the original bounds above and below the server's target. The
            // projector's local Z axis points down, through the visible terrain.
            // URP 17.7 maps slope to 180 * ((1 - normal.y) / 2)^2. The prefab's
            // 40.5 cutoff retains the old ground threshold of normal.y > .05.
            float above = Mathf.Max(1, diameter * .5f);
            const float below = 8;
            projector.size = new Vector3(diameter, diameter, above + below);
            projector.pivot = Vector3.forward * ((below - above) * .5f);
            return projector;
        }
    }
}
