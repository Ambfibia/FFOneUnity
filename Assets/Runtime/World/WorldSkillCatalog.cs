using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using FFOne.Content;

namespace FFOne.World
{
    public sealed class WorldSkillDefinition
    {
        public int Id, Type, TargetType, TargetingType, TargetCount, TargetEffect;
        public float Range, Area, Angle, Cooldown, Duration;
        public bool Passive;
        internal bool IsRecall => Type is 27 or 28;
        public int[] MovementPower;
        internal int StaminaCost, BoostedStaminaCost;

        internal bool CanActivate(int stamina, bool boosted)
        {
            // cnAvatarAttack accepts the last partial charge. The shard
            // clamps the authored drain to the stamina actually remaining.
            return !Passive && stamina > 0 && (boosted ? BoostedStaminaCost : StaminaCost) > 0;
        }
    }
    public sealed class WorldSkillCatalog
    {
        readonly Dictionary<int, WorldSkillDefinition> skills = new();
        static WorldSkillCatalog cached;
        public static WorldSkillCatalog Load() => cached ??= ContentAssets.Read<NativeDataDocument, WorldSkillCatalog>(NativeData.Resource("data/tables/xdt"), Read);
        public WorldSkillDefinition Find(int id) => skills.TryGetValue(id, out var skill) ? skill : null;
        public static WorldSkillCatalog Read(NativeDataDocument d) => ReadRows(new NativeDataDocument.RowReader(d));

        static WorldSkillCatalog ReadRows(NativeDataDocument.RowReader d)
        {
            var result = new WorldSkillCatalog(); int table = Child(d, Child(d, 0, "m_pSkillTable"), "m_pSkillData");
            if (table >= 0) foreach (int row in d.Children(table))
            {
                int id = Number(d, row, "m_iSkillNumber"); if (id <= 0) continue;
                result.skills[id] = new WorldSkillDefinition { Id = id, Type = Number(d, row, "m_iSkillType"), TargetType = Number(d, row, "m_iTargetType"),
                    TargetingType = Number(d, row, "m_iEffectTarget"), TargetCount = Number(d, row, "m_iTargetNumber"), TargetEffect = Number(d, row, "m_iTargetEffect"),
                    Range = Number(d, row, "m_iEffectRange") / 100f, Area = Number(d, row, "m_iEffectArea") / 100f,
                    Angle = Number(d, row, "m_iEffectAngle"), Cooldown = Number(d, row, "m_iCoolTime") / 10f,
                    Passive = Number(d, row, "m_iBatteryDrainType") == 2 };
                var definition = result.skills[id];
                int costs = Child(d, row, "m_iBatteryDrainUse");
                if (costs >= 0)
                {
                    // RustyFusion uses the first tier normally and the last while the slot is boosted.
                    var tiers = d.Children(costs);
                    definition.StaminaCost = NumberAt(d, tiers.FirstOrDefault());
                    definition.BoostedStaminaCost = NumberAt(d, tiers.LastOrDefault());
                }
                int durations = Child(d, row, "m_iDurationTime");
                if (durations >= 0)
                    definition.Duration = d.Children(durations).Select(i => int.TryParse(d.Nodes[i].Value, out int ticks) ? ticks / 10f : 0).FirstOrDefault();
                int values = Child(d, row, "m_iValueA");
                // Dash can use a caster-only request (target type 3). Effect target 2 moves the caster.
                if (definition.Type is 29 or 40 && definition.TargetingType == 2 && Number(d, row, "m_iEffectType") == 1 && values >= 0)
                    definition.MovementPower = d.Children(values).Select(i => int.TryParse(d.Nodes[i].Value, out int power) ? power : 0).ToArray();
            }
            return result;
        }
        static int Child(NativeDataDocument.RowReader d, int p, string key) => d.Child(p, key);
        static int Number(NativeDataDocument.RowReader d, int p, string key)
        {
            return NumberAt(d, Child(d, p, key));
        }
        static int NumberAt(NativeDataDocument.RowReader d, int i)
        {
            return i >= 0 && int.TryParse(d.Nodes[i].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
        }
    }
}
