using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.UI;
using UnityEngine;

namespace FFOne.Gameplay
{
    internal enum RevivalChoice { Nearest = 1, Phoenix = 3, Group = 4, Item = 6 }

    internal sealed class RevivalActions
    {
        const float Countdown = 60;
        const double ReplyTimeout = 10;
        readonly Func<RevivalChoice, int, Task> send;
        IReadOnlyList<GameplayItemState> inventory;
        int itemSlot = -1;
        float elapsed;
        double deadline;
        bool defeated, ready, attempted, pending, groupGranted;
        int requestVersion;

        internal bool HasPhoenix { get; private set; }
        internal bool HasItem => itemSlot >= 0;
        internal bool CanRequest => defeated && ready && !pending;
        internal int SecondsRemaining => Mathf.CeilToInt(Countdown - elapsed);
        internal event Action TimedOut;
        internal event Action<string> Failed;

        internal RevivalActions(FusionClient client, CancellationToken token)
            : this((choice, slot) => choice switch
            {
                RevivalChoice.Phoenix => client.RevivePhoenixAsync(false, token),
                RevivalChoice.Group => client.RevivePhoenixAsync(true, token),
                RevivalChoice.Item => client.ReviveWithItemAsync(slot, token),
                _ => client.ReviveAsync(token)
            }) { }

        internal RevivalActions(Func<RevivalChoice, int, Task> send) => this.send = send;

        internal void Observe(GameplayUiState state)
        {
            defeated = state.IsActive && state.Hp == 0;
            HasPhoenix = defeated && state.HasBuff(5);
            if (!defeated)
            {
                ready = pending = attempted = groupGranted = false;
                elapsed = 0;
                inventory = null;
                itemSlot = -1;
                return;
            }

            if (ReferenceEquals(inventory, state.Inventory)) return;
            inventory = state.Inventory;
            itemSlot = -1;
            // The original client selects the last matching item in bag order.
            for (int i = inventory.Count - 1; i >= 0; i--)
            {
                var item = inventory[i];
                if (item.IsEmpty || item.ItemType != 7 || GameplayUiCatalog.Load().Item(7, item.ItemId)?.GeneralKind != 10)
                    continue;
                itemSlot = item.Slot;
                break;
            }
        }

        // A later packet in the same batch can already restore HP.
        internal void GrantGroupRevival()
        {
            if (defeated && !pending) groupGranted = true;
        }

        internal void Advance(bool worldReady, float delta, double now)
        {
            if (!defeated) return;
            ready = worldReady;
            if (ready) elapsed = Mathf.Min(Countdown, elapsed + delta);
            if (pending && now > deadline)
            {
                pending = false;
                TimedOut?.Invoke();
            }
            if (groupGranted && CanRequest) TryRequest(RevivalChoice.Group, now);
            else if (!attempted && elapsed >= Countdown && CanRequest)
            {
                attempted = true;
                TryRequest(RevivalChoice.Nearest, now);
            }
        }

        internal bool TryRequest(RevivalChoice choice, double now)
        {
            if (!CanRequest || choice == RevivalChoice.Group && !groupGranted ||
                choice == RevivalChoice.Phoenix && !HasPhoenix ||
                choice == RevivalChoice.Item && !HasItem) return false;
            groupGranted = false;
            pending = true;
            deadline = now + ReplyTimeout;
            _ = SendAsync(choice, ++requestVersion);
            return true;
        }

        async Task SendAsync(RevivalChoice choice, int version)
        {
            try { await send(choice, itemSlot); }
            catch (Exception error)
            {
                if (!pending || version != requestVersion) return;
                pending = false;
                if (error is not OperationCanceledException) Failed?.Invoke(error.Message);
            }
        }
    }
}
