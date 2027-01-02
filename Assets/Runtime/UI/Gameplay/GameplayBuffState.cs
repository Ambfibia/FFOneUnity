using System;
using FFOne.Network;
using FFOne.World;
using UnityEngine;

namespace FFOne.UI
{
    public sealed partial class GameplayUiState
    {
        public int ConditionFlags { get; private set; }
        internal (int Id, Vector3 Position)? RadarTarget { get; private set; }

        internal GameplayUiState WithRadarTarget((int Id, int X, int Y, int Z) target)
        {
            var next = (GameplayUiState)MemberwiseClone();
            next.RadarTarget = target.Id == 0 ? null :
                (target.Id, WorldCoordinates.FromServer(target.X, target.Y, target.Z));
            return next;
        }

        public bool HasBuff(int id) => id >= 1 && id <= 25 && (ConditionFlags & (1 << (id - 1))) != 0;
        internal GameplayUiState WithUsedItem(ItemUseUpdate update)
        {
            var next = (GameplayUiState)MemberwiseClone();
            var inventory = new GameplayItemState[Inventory.Count];
            for (int i = 0; i < inventory.Length; i++) inventory[i] = Inventory[i];
            var item = update.Remaining;
            inventory[update.Slot] = new GameplayItemState(update.Slot, item.Type, item.Id, item.Option, item.TimeLimit);
            next.Inventory = System.Array.AsReadOnly(inventory); return next;
        }
        internal GameplayUiState WithBuffEffect(NanoSkillEffect effect)
        {
            var next = this;
            if (effect.WeaponBattery.HasValue) next = next.WithHealth(next.Hp, effect.WeaponBattery);
            if (effect.NanoBattery.HasValue) next = next.WithNanos(System.Array.Empty<GameplayNanoState>(), battery: effect.NanoBattery);
            if (effect.NanoStamina.HasValue)
            {
                int id = effect.NanoId ?? (next.ActiveNanoSlot >= 0 ? next.NanoSlots[next.ActiveNanoSlot] : 0);
                foreach (var nano in next.Nanos) if (nano.Id == id && id > 0)
                { next = next.WithNanos(new[] { new GameplayNanoState(nano.BankIndex, nano.Id, nano.SkillId, effect.NanoStamina.Value) }, active: effect.NanoDeactivated ? -1 : null); break; }
            }
            if (effect.Condition.HasValue) next = next.WithCondition(effect.Condition.Value);
            return next;
        }
        internal GameplayUiState WithCondition(int flags)
        { var next = (GameplayUiState)MemberwiseClone(); next.ConditionFlags = flags; return next; }
    }
    public sealed partial class GameplayUiSession
    {
        internal BuffState Buffs { get; private set; } = new();
        internal event Action<int> PeriodicHealing;
        internal event Action GroupRevivalRequested;
        internal event Action<int, int, int, int> NanoRelocation;

        bool ApplyBuffFrame(ProtocolFrame frame)
        {
            if (frame.PacketType == ProtocolItemUse.TravelVouchers)
            {
                var result = ProtocolItemUse.ReadTravelVouchers(frame.Payload);
                if (result.item != null)
                    Inventory.FinishUse(ProtocolItemUse.Success, false, result.item.Slot);
                Publish(Snapshot.WithTravelVouchers(result.active, result.item));
                return true;
            }
            if (frame.PacketType is ProtocolItemUse.PresetFailed or ProtocolItemUse.ConversionFailed)
            {
                Protocol0104.RequireSize(frame.Payload, 4);
                Inventory.FinishUse(frame.PacketType == ProtocolItemUse.PresetFailed
                    ? ProtocolItemUse.PresetApplied : ProtocolItemUse.NanoConverted, true);
                return true;
            }
            if (frame.PacketType == ProtocolItemUse.NanoConverted)
            {
                var result = ProtocolItemUse.ReadConversion(frame.Payload);
                foreach (var nano in Snapshot.Nanos)
                {
                    if (nano.Id != result.id) continue;
                    var changed = new GameplayNanoState(nano.BankIndex, nano.Id, nano.SkillId, nano.Stamina, result.style);
                    Publish(Snapshot.WithUsedItem(result.item).WithNanos(new[] { changed }));
                    Inventory.FinishUse(ProtocolItemUse.NanoConverted, false, result.item.Slot);
                    return true;
                }
                throw new ProtocolException("Converted Nano is absent from the book.");
            }
            if (frame.PacketType == ProtocolItemUse.PresetApplied)
            {
                var result = ProtocolItemUse.ReadPreset(frame.Payload);
                ValidateActive(result.active, result.ids);
                // Publish the bag and all three slots together, even for cyclic swaps.
                Publish(Snapshot.WithUsedItem(result.item).WithNanos(System.Array.Empty<GameplayNanoState>(), result.ids, result.active));
                Inventory.FinishUse(ProtocolItemUse.PresetApplied, false, result.item.Slot);
                return true;
            }
            if (frame.PacketType == ProtocolBuff.RadarTarget)
            {
                // Like player movement, marker movement doesn't invalidate inventory and mission views.
                Snapshot = Snapshot.WithRadarTarget(ProtocolBuff.ReadRadarTarget(frame.Payload));
                Changed?.Invoke(Snapshot);
                return true;
            }
            if (ProtocolItemUse.TryDecode(frame, out var item))
            {
                if (item.Failed)
                {
                    Inventory.FinishUse(ProtocolItemUse.Success, true);
                    return true;
                }
                var usedState = Snapshot;
                if (item.Own && item.PlayerId == usedState.PlayerId) usedState = usedState.WithUsedItem(item);
                foreach (var effect in item.Effects)
                    if (effect.Kind == WorldEntityKind.Player && effect.Id == usedState.PlayerId)
                    { usedState = usedState.WithBuffEffect(effect); if (effect.Hp.HasValue) usedState = usedState.WithHealth(effect.Hp.Value); }
                Publish(usedState);
                if (item.Own && item.PlayerId == usedState.PlayerId)
                    Inventory.FinishUse(ProtocolItemUse.Success, false, item.Slot);
                return true;
            }
            if (ProtocolBuff.TryUpdate(frame, out var buff))
            {
                Buffs.Apply(buff, Time.unscaledTimeAsDouble);
                Publish(Snapshot.WithCondition(buff.Condition));
                return true;
            }
            if (ProtocolBuff.TryNanoCondition(frame, Snapshot.PlayerId, out int nanoCondition))
            { Publish(Snapshot.WithCondition(nanoCondition)); return true; }
            if (!ProtocolBuff.TryEffects(frame, out var effects)) return false;
            var next = Snapshot;
            int healing = 0;
            foreach (var effect in effects)
                if (effect.Kind == WorldEntityKind.Player && effect.Id == next.PlayerId)
                {
                    healing += effect.HealedHp;
                    if (effect.Hp.HasValue) next = next.WithHealth(effect.Hp.Value);
                    // FFOne keeps the combat interval alive on local infection ticks.
                    if (ProtocolBuff.IsInfectionTick(frame, next.PlayerId))
                        Combat.Record(UnityEngine.Time.realtimeSinceStartup, damaged: true);
                    if (effect.Condition.HasValue) next = next.WithCondition(effect.Condition.Value);
                    if (effect.NanoStamina.HasValue && next.ActiveNanoSlot >= 0)
                    {
                        int id = next.NanoSlots[next.ActiveNanoSlot];
                        foreach (var nano in next.Nanos) if (nano.Id == id)
                        { next = next.WithNanos(new[] { new GameplayNanoState(nano.BankIndex, nano.Id, nano.SkillId, effect.NanoStamina.Value) }, active: effect.NanoDeactivated ? -1 : null); break; }
                    }
                }
            Publish(next);
            if (healing > 0) PeriodicHealing?.Invoke(healing);
            return true;
        }
    }
}
