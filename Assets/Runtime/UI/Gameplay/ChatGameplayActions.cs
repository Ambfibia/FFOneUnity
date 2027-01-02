using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        Action<ProtocolFrame> pendingChatReply;
        int growthNano;

        internal static void AddGameplayCommands(List<ChatCommand> commands, bool ru)
        {
            string Text(string key) => LocalizationCatalog.Lookup(key, ru ? "ru" : "en");
            void Add(string name, string arguments, string example, string description)
            {
                commands.Add(new ChatCommand(name, arguments, description, example,
                    ChatCommandKind.Gameplay, ChatCommandCatalog.Developer));
            }

            Add("nano_equip", Text("ui.command.nano_equip.arguments"), "1 0",
                Text("ui.command.nano_equip.description"));
            Add("nano_unequip", Text("ui.command.nano_unequip.arguments"), "0",
                Text("ui.command.nano_unequip.description"));
            Add("nano_active", Text("ui.command.nano_active.arguments"), "0",
                Text("ui.command.nano_active.description"));
            Add("nanoArr", Text("ui.command.nanoarr.arguments"), "10",
                Text("ui.command.nanoarr.description"));
            Add("nanoskill", Text("ui.command.nanoskill.arguments"), "1 2",
                Text("ui.command.nanoskill.description"));
            Add("mission", Text("ui.command.mission.arguments"), "3",
                Text("ui.command.mission.description"));
            Add("task", Text("ui.command.task.arguments"), "1",
                Text("ui.command.task.description"));
            Add("equipitem", Text("ui.command.equipitem.arguments"), "0",
                Text("ui.command.equipitem.description"));
        }

        internal bool IsChatGrowthNano(int id) => id > 0 && growthNano == id;
        internal void ReceiveChatGameplay(ProtocolFrame frame)
        {
            if (frame.PacketType == ProtocolAdministration.MissionEdit)
                ApplyAdminMissionEdit(frame.Payload);
            if (frame.PacketType == ProtocolAdministration.NpcDialogueEdit)
                ApplyAdminDialogue(frame.Payload);
            if (frame.PacketType == ProtocolAdministration.Achievement)
                ReceiveAchievement(frame.Payload);
            pendingChatReply?.Invoke(frame);
        }

        // The normal shard pump applies the post-state. Only advance a batch after the matching response.
        async Task AwaitChatReply(Func<Task> send, uint success, Func<byte[], bool> matches, uint failure = 0)
        {
            socialToken.ThrowIfCancellationRequested();
            if (disposed || pendingChatReply != null) throw new InvalidOperationException(T("ui.chat_gameplay_actions.chat_unavailable"));
            var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(socialToken);
            using var registration = timeout.Token.Register(() => reply.TrySetCanceled());
            pendingChatReply = frame =>
            {
                if (frame.PacketType == success && matches(frame.Payload)) reply.TrySetResult(true);
                else if (failure != 0 && frame.PacketType == failure) reply.TrySetResult(false);
            };
            try
            {
                await send();
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                if (!await reply.Task)
                    throw new InvalidOperationException(T("ui.chat_gameplay_actions.the_server_rejected_the_command"));
            }
            catch (OperationCanceledException) when (!socialToken.IsCancellationRequested)
            {
                throw new TimeoutException(T("ui.chat_gameplay_actions.no_confirmation_from_the_server"));
            }
            finally { pendingChatReply = null; }
        }

        internal async Task SendChatGameplay(ChatCommand command, string[] args)
        {
            if (socialClient?.World == null || socialClient.World.UserLevel > command.MaxUserLevel)
                throw new InvalidOperationException(T("ui.chat_gameplay_actions.access_denied"));
            if (stationRequest != null && command.Name is "nano_equip" or "nano_unequip" or "nanoArr" or "nanoskill")
                throw new InvalidOperationException(T("ui.chat_gameplay_actions.chat_unavailable"));
            ArgumentException Usage() => new ArgumentException(command.Usage('/') +
                T("ui.chat_gameplay_actions.example") + command.Example);
            int count = command.Name is "nano_equip" or "nanoskill" ? 2 : 1;
            int second = 0;
            if (args.Length != count || !int.TryParse(args[0], out int id) ||
                count == 2 && !int.TryParse(args[1], out second)) throw Usage();
            var state = session.Snapshot;
            switch (command.Name)
            {
                case "nano_equip" when id > 0 && second is >= 0 and <= 2:
                    if (!state.Nanos.Any(n => n.Id == id && n.SkillId > 0) || state.NanoSlots.Contains(id))
                        throw new InvalidOperationException(T("ui.chat_gameplay_actions.choose_a_tuned_nano_that_is_not"));
                    await AwaitChatReply(() => socialClient.EquipNanoAsync(id, second, socialToken),
                        ProtocolGameplay.NanoEquipSuccess, p => p.Length == 8 && Protocol0104.Read16(p, 0) == id && Protocol0104.Read16(p, 2) == second);
                    break;
                case "nano_unequip" when id is >= 0 and <= 2:
                    if (state.NanoSlots[id] == 0) throw new InvalidOperationException(T("ui.chat_gameplay_actions.empty_slot"));
                    await AwaitChatReply(() => socialClient.UnequipNanoAsync(id, socialToken),
                        ProtocolGameplay.NanoUnequipSuccess, p => p.Length == 8 && Protocol0104.Read16(p, 0) == id);
                    break;
                case "nano_active" when id is >= -1 and <= 2:
                    if (id >= 0 && (state.Hp <= 0 || state.VehicleMounted || state.NanoSlots[id] == 0))
                        throw new InvalidOperationException(T("ui.chat_gameplay_actions.cannot_summon_this_nano"));
                    await AwaitChatReply(() => socialClient.ActivateNanoAsync(id, socialToken),
                        ProtocolGameplay.NanoActiveSuccess, p => p.Length == 8 && Protocol0104.Read16(p, 0) == id);
                    break;
                case "nanoArr" when id > state.Level && id <= 36:
                    await GrantGrowthNanos(state, id);
                    break;
                case "nanoskill" when id > 0 && second > 0:
                    var tune = GameplayUiCatalog.Load().Tunes(id).FirstOrDefault(t => t.Skill == second);
                    var nano = state.Nanos.FirstOrDefault(n => n.Id == id);
                    if (tune == null || !nano.IsOwned || nano.SkillId == second) throw Usage();
                    await TuneChatNano(id, tune, nano.SkillId != 0);
                    break;
                case "mission" when id is >= 1 and <= 2048:
                    if (!WorldMissionCatalog.Load().Tasks.Any(t => t.MissionId == id)) throw Usage();
                    await AwaitChatReply(() => socialClient.CompleteOperatorMissionAsync(id, socialToken),
                        0x310000de, p => p.Length == 4 && Protocol0104.Read32(p, 0) == id);
                    break;
                case "task" when id > 0:
                    if (!state.RunningQuests.Any(q => q.TaskId == id))
                        throw new InvalidOperationException(T("ui.chat_gameplay_actions.the_task_is_not_active"));
                    await AwaitChatReply(() => socialClient.CompleteOperatorTaskAsync(id, socialToken),
                        0x3100001e, p => p.Length == 4 && Protocol0104.Read32(p, 0) == id);
                    break;
                case "equipitem" when id >= 0 && id < state.Inventory.Count:
                    var item = state.Inventory[id];
                    int slot = item.ItemType;
                    if (slot is < 0 or > 6 || !CanRequestItemMove ||
                        !session.Inventory.CanMoveTo(ItemContainer.Inventory, id, ItemContainer.Equipment, slot) ||
                        GameplayUiCatalog.Load().Item(slot, item.ItemId, language)?.UnavailableTo(state) != false)
                        throw new InvalidOperationException(T("ui.chat_gameplay_actions.cannot_equip_this_item"));
                    await AwaitChatReply(() => session.Inventory.MoveAsync(ItemContainer.Inventory, id, ItemContainer.Equipment, slot),
                        ProtocolInventory.MoveSuccess, p => p.Length == 40 && Protocol0104.Read32(p, 0) == (int)ItemContainer.Inventory &&
                            Protocol0104.Read32(p, 4) == id && Protocol0104.Read32(p, 20) == (int)ItemContainer.Equipment &&
                            Protocol0104.Read32(p, 24) == slot && Protocol0104.Read16(p, 30) == item.ItemId);
                    break;
                default: throw Usage();
            }
        }

        async Task GrantGrowthNanos(GameplayUiState state, int target)
        {
            var grants = GameplayUiSession.GrowthNanoIds(state.Level, target);
            await AwaitChatReply(() => socialClient.SendFreeChatAsync("/level " + target, socialToken), 0x310000ca,
                p => p.Length == 8 && Protocol0104.Read32(p, 0) == state.PlayerId && Protocol0104.Read16(p, 4) == target);
            foreach (int id in grants)
            {
                if (session.Snapshot.Nanos.Any(n => n.Id == id)) continue;
                var first = GameplayUiCatalog.Load().Tunes(id).FirstOrDefault();
                try
                {
                    if (first != null) growthNano = id;
                    await AwaitChatReply(() => socialClient.GiveOwnNanoAsync(id, socialToken), ProtocolGameplay.NanoCreate,
                        p => p.Length == 28 && Protocol0104.Read16(p, 20) == id, 0x31000054);
                    if (first != null) await TuneChatNano(id, first, false);
                }
                finally { growthNano = 0; }
            }
        }

        async Task TuneChatNano(int id, GameplayUiCatalog.NanoTune tune, bool retune)
        {
            int[] slots = Array.Empty<int>();
            if (retune)
            {
                var state = session.Snapshot;
                int cost = GameplayUiCatalog.Load().TuningPrice(state.Level);
                slots = ChatTuningSlots(state.Inventory, tune.Item, tune.Count);
                if (slots == null || cost > state.FusionMatter)
                    throw new InvalidOperationException(T("ui.chat_gameplay_actions.requires_cost_fm_and_count_of_item").Substitute("{cost}", cost.ToString()).Substitute("{count}", tune.Count.ToString()).Substitute("{item}", tune.Item.ToString()));
            }
            // 0104 tuning uses the tune row on the request and its skill ID on the reply.
            await AwaitChatReply(() => socialClient.TuneNanoAsync(id, tune.Id, slots, socialToken), 0x31000029,
                p => p.Length == 168 && Protocol0104.Read16(p, 0) == id && Protocol0104.Read16(p, 2) == tune.Skill, 0x31000055);
        }

        internal static int[] ChatTuningSlots(IEnumerable<GameplayItemState> inventory, int material, int required)
        {
            var slots = new List<int>();
            foreach (var item in inventory)
            {
                if (required <= 0 || slots.Count == 10) break;
                if (item.ItemType != 7 || item.ItemId != material || item.IsEmpty) continue;
                slots.Add(item.Slot);
                required -= item.Quantity;
            }
            return required > 0 ? null : slots.ToArray();
        }
    }

    public sealed partial class GameplayUiSession
    {
        internal static int[] GrowthNanoIds(int current, int target) =>
            ContentAssets.Read<NativeDataDocument, int[]>(NativeData.Resource("data/tables/xdt"), document =>
            {
                int growth = Child(document, Child(document, 0, "m_pAvatarTable"), "m_pAvatarGrowData");
                return SelectGrowthNanos(document.Children(growth)
                    .Select(row => (Number(document, row, "m_iLevel"), Number(document, row, "m_iNanoID"))), current, target);
            });

        internal static int[] SelectGrowthNanos(IEnumerable<(int Level, int Nano)> rows, int current, int target) =>
            rows.Where(row => row.Level > current && row.Level <= target && row.Nano > 0)
                .OrderBy(row => row.Level).Select(row => row.Nano).Distinct().ToArray();
    }
}
