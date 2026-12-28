using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Tutorial;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    /// <summary>Update gameplay attributes without replacing authored models or cinematics.</summary>
    public static class TutorialActorAttributes
    {
        static JToken Npc(JObject xdt, int id) =>
            xdt["m_pNpcTable"]["m_pNpcData"].Single(row => (int)row["m_iNpcNumber"] == id);

        [MenuItem("FFOne/Tutorial/Sync Actor Attributes From XDT")]
        public static void RepairActorDefinitions()
        {
            var content = ContentAssets.Load<TutorialContent>("Tutorial/Content")
                ?? throw new InvalidDataException("Tutorial content is missing; no authored content replaced.");
            int changed = RefreshActorDefinitions(content, FFOne.Content.NativeData.Object("data/tables/xdt"));
            if (changed > 0) { EditorUtility.SetDirty(content); AssetDatabase.SaveAssetIfDirty(content); }
            Debug.Log($"FFOne tutorial actor definitions: {changed} repaired, {content.Actors.Length} verified against the accepted NPC table.");
        }

        public static int RefreshActorDefinitions(TutorialContent content, JObject xdt)
        {
            if (!content || content.Actors == null) throw new InvalidDataException("Tutorial actor definitions are missing.");
            // Resolve and validate every exact NPC row before changing any asset fields.
            // Model/name identities and authored cinematic bindings are independent of these attributes.
            var updates = content.Actors.Select(actor => {
                if (actor == null) throw new InvalidDataException("Null tutorial actor definition.");
                var row = Npc(xdt, actor.NpcType);
                return (Actor: actor, Values: new TutorialActorDefinition {
                    MaxHp = (int)row["m_iHP"]!, Style = (int)row["m_iNpcStyle"]!, Class = (int)row["m_iNpcType"]!,
                    Scale = (float)row["m_fScale"]!, AttackRange = (int)row["m_iAtkRange"]! / 100f,
                    Height = (int)row["m_iHeight"]! / 100f, Radius = (int)row["m_iRadius"]! / 100f,
                    WalkAnimationSpeed = (float?)row["m_fWalkAnimationSpeed"] ?? 1,
                    RunAnimationSpeed = (float?)row["m_fRunAnimationSpeed"] ?? 1
                });
            }).ToArray();
            int changed = 0;
            foreach (var update in updates)
            {
                var actor = update.Actor; var values = update.Values;
                if (actor.MaxHp == values.MaxHp && actor.Style == values.Style && actor.Class == values.Class
                    && actor.Scale == values.Scale && actor.AttackRange == values.AttackRange && actor.Height == values.Height && actor.Radius == values.Radius
                    && actor.WalkAnimationSpeed == values.WalkAnimationSpeed && actor.RunAnimationSpeed == values.RunAnimationSpeed) continue;
                actor.MaxHp = values.MaxHp; actor.Style = values.Style; actor.Class = values.Class;
                actor.Scale = values.Scale; actor.AttackRange = values.AttackRange; actor.Height = values.Height; actor.Radius = values.Radius;
                actor.WalkAnimationSpeed = values.WalkAnimationSpeed; actor.RunAnimationSpeed = values.RunAnimationSpeed;
                changed++;
            }
            return changed;
        }
    }
}
