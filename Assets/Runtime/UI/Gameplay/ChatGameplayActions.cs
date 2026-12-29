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
            void Add(string name, string arguments, string example, string en, string russian)
            {
                commands.Add(new ChatCommand(name, arguments, ru ? russian : en, example,
                    ChatCommandKind.Gameplay, ChatCommandCatalog.Developer));
            }

            Add("nano_equip", ru ? "<ID Нано> <слот 0-2>" : "<Nano ID> <slot 0-2>", "1 0",
                "Equips a tuned Nano in a carry slot.", "Ставит настроенного Нано в выбранную ячейку.");
            Add("nano_unequip", ru ? "<слот 0-2>" : "<slot 0-2>", "0",
                "Returns a carried Nano to the bank.", "Возвращает Нано из ячейки в коллекцию.");
            Add("nano_active", ru ? "<слот 0-2 или -1>" : "<slot 0-2 or -1>", "0",
                "Summons a carried Nano. Use -1 to dismiss it.", "Вызывает Нано из ячейки. Значение -1 отзывает его.");
            Add("nanoArr", ru ? "<новый уровень до 36>" : "<higher level up to 36>", "10",
                "Raises your level and grants growth Nanos with their first power.",
                "Повышает уровень и выдаёт Нано за новые уровни с первой способностью.");
            Add("nanoskill", ru ? "<ID Нано> <ID навыка>" : "<Nano ID> <skill ID>", "1 2",
                "Tunes a Nano. Changing a power spends Fusion Matter and items.",
                "Настраивает Нано. Смена навыка расходует материю слияния и предметы.");
            Add("mission", ru ? "<ID миссии>" : "<mission ID>", "3",
                "Marks a mission complete without rewards.", "Отмечает миссию завершённой без награды.");
            Add("task", ru ? "<ID задания>" : "<task ID>", "1",
                "Completes an active task without rewards.", "Завершает активное задание без награды.");
            Add("equipitem", ru ? "<ячейка инвентаря 0-49>" : "<inventory slot 0-49>", "0",
                "Equips the item in this inventory slot.", "Надевает предмет из указанной ячейки инвентаря.");
        }

        internal bool IsChatGrowthNano(int id) => id > 0 && growthNano == id;
        internal void ReceiveChatGameplay(ProtocolFrame frame)
        {
            if (frame.PacketType == ProtocolAdministration.MissionEdit)
                ApplyAdminMissionEdit(frame.Payload);
            pendingChatReply?.Invoke(frame);
        }

        // The normal shard pump applies the post-state. Only advance a batch after the matching response.
        async Task AwaitChatReply(Func<Task> send, uint success, Func<byte[], bool> matches, uint failure = 0)
        {
            socialToken.ThrowIfCancellationRequested();
            if (disposed || pendingChatReply != null) throw new InvalidOperationException(T("Chat unavailable.", "Чат недоступен."));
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
                    throw new InvalidOperationException(T("The server rejected the command.", "Сервер отклонил команду."));
            }
            catch (OperationCanceledException) when (!socialToken.IsCancellationRequested)
            {
                throw new TimeoutException(T("No confirmation from the server.", "Сервер не подтвердил действие."));
            }
            finally { pendingChatReply = null; }
        }

        internal async Task SendChatGameplay(ChatCommand command, string[] args)
        {
            if (socialClient?.World == null || socialClient.World.UserLevel > command.MaxUserLevel)
                throw new InvalidOperationException(T("Access denied.", "Недостаточно прав."));
            ArgumentException Usage() => new ArgumentException(command.Usage('/') +
                T("\nExample  /", "\nПример  /") + command.Example);
            int count = command.Name is "nano_equip" or "nanoskill" ? 2 : 1;
            int second = 0;
            if (args.Length != count || !int.TryParse(args[0], out int id) ||
                count == 2 && !int.TryParse(args[1], out second)) throw Usage();
            var state = session.Snapshot;
            switch (command.Name)
            {
                case "nano_equip" when id > 0 && second is >= 0 and <= 2:
                    if (!state.Nanos.Any(n => n.Id == id && n.SkillId > 0) || state.NanoSlots.Contains(id))
                        throw new InvalidOperationException(T("Choose a tuned Nano that is not equipped.",
                            "Выберите настроенного Нано, которого нет в ячейках."));
                    await AwaitChatReply(() => socialClient.EquipNanoAsync(id, second, socialToken),
                        ProtocolGameplay.NanoEquipSuccess, p => p.Length == 8 && Protocol0104.Read16(p, 0) == id && Protocol0104.Read16(p, 2) == second);
                    break;
                case "nano_unequip" when id is >= 0 and <= 2:
                    if (state.NanoSlots[id] == 0) throw new InvalidOperationException(T("Empty slot.", "Ячейка пуста."));
                    await AwaitChatReply(() => socialClient.UnequipNanoAsync(id, socialToken),
                        ProtocolGameplay.NanoUnequipSuccess, p => p.Length == 8 && Protocol0104.Read16(p, 0) == id);
                    break;
                case "nano_active" when id is >= -1 and <= 2:
                    if (id >= 0 && (state.Hp <= 0 || state.VehicleMounted || state.NanoSlots[id] == 0))
                        throw new InvalidOperationException(T("Cannot summon this Nano.", "Нельзя вызвать этого Нано."));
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
                        throw new InvalidOperationException(T("The task is not active.", "Задание не активно."));
                    await AwaitChatReply(() => socialClient.CompleteOperatorTaskAsync(id, socialToken),
                        0x3100001e, p => p.Length == 4 && Protocol0104.Read32(p, 0) == id);
                    break;
                case "equipitem" when id >= 0 && id < state.Inventory.Count:
                    var item = state.Inventory[id];
                    int slot = item.ItemType;
                    if (slot is < 0 or > 6 || !session.CanMoveItem(ItemContainer.Inventory, id, ItemContainer.Equipment, slot) ||
                        GameplayUiCatalog.Load().Item(slot, item.ItemId, language)?.UnavailableTo(state) != false)
                        throw new InvalidOperationException(T("Cannot equip this item.", "Этот предмет нельзя надеть."));
                    await AwaitChatReply(() => socialClient.SendItemMoveAsync(ItemContainer.Inventory, id, ItemContainer.Equipment, slot, socialToken),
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
                    throw new InvalidOperationException(T($"Requires {cost} FM and {tune.Count} of item {tune.Item}.",
                        $"Требуется {cost} ед. материи слияния и {tune.Count} шт. предмета {tune.Item}."));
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
