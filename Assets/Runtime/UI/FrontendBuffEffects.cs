using System;
using System.Linq;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        BuffState worldBuffs;
        readonly System.Collections.Generic.Dictionary<int, ShinyInterest> detectorShinies = new();
        NativeWorldShinies worldShinies;
        bool itemUserConfigured;
        void StartBuffEffects(WorldEntry entry)
        {
            worldBuffs = ProtocolBuff.FromEntry(entry, Time.unscaledTimeAsDouble);
            detectorShinies.Clear();
            networkWorld?.SetBuffState(worldBuffs); TickBuffEffects();
            if (entry.BootstrapPackets != null) foreach (var frame in entry.BootstrapPackets) ApplyBuffPacket(frame);
        }
        void StopBuffEffects()
        {
            if (worldShinies) { worldShinies.Clear(); Destroy(worldShinies.gameObject); worldShinies = null; }
            worldBuffs = null; itemUserConfigured = false;
            detectorShinies.Clear();
            networkWorld?.SetBuffState(null);
        }
        void TickBuffEffects()
        {
            if (worldBuffs == null) return;
            if (!worldShinies && networkWorld && networkWorld.Player)
            {
                var holder = new GameObject("Network E.G.G. interests");
                holder.transform.SetParent(networkWorld.transform, false);
                worldShinies = holder.AddComponent<NativeWorldShinies>();
                worldShinies.Initialize(networkWorld);
                foreach (var value in detectorShinies.Values) worldShinies.Apply(value);
            }
            if (worldShinies) worldShinies.Tick(gameplayState.Snapshot.Hp > 0, worldBuffs.Has(14), RequestShiny);
            if (!itemUserConfigured && gameplayUi != null)
            {
                gameplayUi.SetItemUser((slot, nano) => Session.UseItemAsync(slot, nano, worldLifetime.Token),
                    (slot, ids) => Session.SummonPresetAsync(slot, ids, worldLifetime.Token));
                itemUserConfigured = true;
            }
            gameplayUi?.TickItemUse();
            int conditions = worldBuffs.Condition;
            // DOT_DAMAGE_ONOFF reports contact immediately. The damage packet
            // and protection result still belong to the shard.
            if (networkWorld && networkWorld.PoisonContact) conditions |= GameplayHudController.Infection;
            gameplayUi?.Hud.ShowConditions(conditions, worldBuffs);
            networkWorld?.RefreshBuffPresentation();
        }
        System.Threading.Tasks.Task RequestShiny(int id) => Session.PickupShinyAsync(id, worldLifetime.Token);
        void ApplyBuffPacket(ProtocolFrame frame)
        {
            if (worldBuffs == null) return;
            if (frame.PacketType == ProtocolTravel.WarpOk) { detectorShinies.Clear(); if (worldShinies) worldShinies.Clear(); }
            if (ProtocolShiny.TryDecode(frame, out var shinyUpdates))
                foreach (var shiny in shinyUpdates)
                {
                    if (shiny.Removed) detectorShinies.Remove(shiny.Id); else detectorShinies[shiny.Id] = shiny;
                    if (worldShinies) worldShinies.Apply(shiny);
                }
            if (worldShinies && frame.PacketType is ProtocolShiny.PickupOk or ProtocolShiny.PickupFail)
                worldShinies.Acknowledged(frame, skill => audio?.PlayEggPickup(skill),
                    (skill, buff) => gameplayUi?.ShowEggPickup(skill, buff));
            gameplayUi?.ReceiveItemUse(frame);
            if (ProtocolItemUse.TryDecode(frame, out var item)) ApplyBuffConditions(item.Effects);
            if (ProtocolBuff.TryNanoCondition(frame, gameplayState.Snapshot.PlayerId, out int nanoCondition))
                worldBuffs.SetCondition(nanoCondition);
            if (ProtocolBuff.TryUpdate(frame, out var update)) worldBuffs.Apply(update, Time.unscaledTimeAsDouble);
            if (ProtocolBuff.TryEffects(frame, out var periodic))
            {
                ApplyBuffConditions(periodic);
                foreach (var effect in periodic)
                    if (effect.HealedHp > 0 && effect.Kind == WorldEntityKind.Player && effect.Id == gameplayState.Snapshot.PlayerId)
                        gameplayUi?.RecordEggHealing(effect.HealedHp);
            }
            if (ProtocolNpcSkill.TryDecode(frame, out var npc)) ApplyBuffConditions(npc);
            if (ProtocolNanoSkill.TryDecode(frame, out var nano))
            {
                ApplyBuffConditions(nano.Effects);
                if (nano.Effects.Any(e => e.Kind == WorldEntityKind.Player && e.Id == gameplayState.Snapshot.PlayerId && e.Resurrected)
                    && gameplayState.Snapshot.Hp == 0) _ = ReviveByGroupBuff();
            }
            TickBuffEffects();
        }
        void ApplyBuffConditions(System.Collections.Generic.IReadOnlyList<NanoSkillEffect> effects)
        {
            foreach (var effect in effects)
                if (effect.Kind == WorldEntityKind.Player && effect.Id == gameplayState.Snapshot.PlayerId && effect.Condition.HasValue)
                    worldBuffs.SetCondition(effect.Condition.Value);
        }
        async System.Threading.Tasks.Task ReviveByGroupBuff()
        {
            try { await Session.RevivePhoenixAsync(true, worldLifetime.Token); }
            catch (Exception error) { if (!(error is OperationCanceledException)) ShowError(error.Message); }
        }
    }
}
