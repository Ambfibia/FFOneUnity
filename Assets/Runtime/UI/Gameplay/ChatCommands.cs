using System;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        Task SendWorldChat(string submitted)
        {
            string text = submitted.Trim();
            if (!text.StartsWith("/") && !text.StartsWith("!")) return sendChat(submitted);
            var words = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var command = ChatCommandCatalog.Find(words[0], language);
            if (command == null || command.Kind == ChatCommandKind.Server) return sendChat(text);
            if (chatUserLevel > command.MaxUserLevel)
                throw new InvalidOperationException(LocalizationCatalog.Lookup("ui.chat.command.gm.access", language)
                    .Substitute("{level}", command.MaxUserLevel.ToString()));

            ArgumentException Usage() => new ArgumentException(command.Usage('/') +
                T("ui.chat_commands.example") + command.Example);

            var args = words[1..];
            switch (command.Kind)
            {
                case ChatCommandKind.Admin:
                    if (args.Length != 0) throw Usage();
                    if (!Windows.Open(GameplayWindow.Admin)) throw new InvalidOperationException(T("ui.chat_commands.admin_menu_unavailable"));
                    return Task.CompletedTask;
                case ChatCommandKind.Location:
                    if (!SetLocationDebug(args)) throw Usage();
                    return Task.CompletedTask;
                case ChatCommandKind.Diagnostics:
                    if (!SetChatDiagnostics(command.Name, args)) throw Usage();
                    return Task.CompletedTask;
                case ChatCommandKind.Flight:
                    string mode = args.FirstOrDefault()?.ToLowerInvariant();
                    if (args.Length > 1 || mode is not (null or "on" or "off")) throw Usage();
                    if (!locationDebugWorld) throw new InvalidOperationException(T("ui.chat_commands.world_unavailable"));
                    bool flying = locationDebugWorld.SetChatFlight(mode == null ? null : mode == "on");
                    ShowSystemChat(ChatLine.Localized(flying ? "ui.hud.chat.command.fly_on" : "ui.hud.chat.command.fly_off"));
                    return Task.CompletedTask;
                case ChatCommandKind.Gameplay:
                    return SendChatGameplay(command, args);
                case ChatCommandKind.Administration:
                    return SendAdministration(command, args);
            }

            int[] values = new int[args.Length];
            for (int i = 0; i < values.Length; i++)
                if (!int.TryParse(args[i], out values[i])) throw Usage();

            switch (command.Kind)
            {
                case ChatCommandKind.Wind when values.Length == 1 && values[0] is >= 0 and <= 10:
                    if (!locationDebugWorld || !locationDebugWorld.Wind)
                        throw new InvalidOperationException(T("ui.chat_commands.world_unavailable"));
                    locationDebugWorld.Wind.OverrideWind(values[0]);
                    return Task.CompletedTask;
                case ChatCommandKind.Warp when values.Length == 2:
                    if (WorldTileReference.IsTutorialOnly(values[0], values[1]) ||
                        !WorldTileReference.Published(values[0], values[1])) throw Usage();
                    try { return socialClient.OperatorWarpAsync(values[0], values[1], socialToken); }
                    catch (OverflowException) { throw Usage(); }
                case ChatCommandKind.GoTo when values.Length is 2 or 3:
                    if (!NetworkWorldController.HasCoverage(0, WorldCoordinates.FromServer(values[0], values[1], 0)))
                        throw Usage();
                    return socialClient.OperatorGotoAsync(values[0], values[1], values.Length == 3 ? values[2] : 10000, socialToken);
                case ChatCommandKind.Nano when values.Length == 1 && GameplayUiCatalog.Load().NanoIds.Contains(values[0]):
                    return socialClient.GiveOwnNanoAsync(values[0], socialToken);
                case ChatCommandKind.Item when values.Length is 3 or 4 && values[0] is >= 0 and <= 10 &&
                    values[1] is > 0 and <= short.MaxValue && values[2] is > 0 and <= ushort.MaxValue && (values.Length == 3 || values[3] >= 0):
                    return GiveChatItem(values[0], values[1], values[2], values.Length == 4 ? values[3] : 0, false);
                case ChatCommandKind.QuestItem when values.Length == 2 && values[0] is > 0 and <= short.MaxValue &&
                    values[1] is > 0 and <= ushort.MaxValue:
                    return GiveChatItem(8, values[0], values[1], 0, true);
            }
            int kind = command.Kind switch
            {
                ChatCommandKind.Health => 1,
                ChatCommandKind.WeaponBattery => 2,
                ChatCommandKind.NanoBattery => 3,
                ChatCommandKind.FusionMatter => 4,
                ChatCommandKind.Taros => 5,
                ChatCommandKind.Speed => 6,
                ChatCommandKind.Jump => 7,
                _ => 0
            };
            if (kind == 0 || values.Length != 1 || values[0] < 0 ||
                kind >= 6 && values[0] > NetworkWorldController.MaxChatMovementValue) throw Usage();
            return socialClient.SetOwnOperatorValueAsync(kind, values[0], socialToken);
        }

        Task GiveChatItem(int type, int id, int count, int seconds, bool quest)
        {
            var slots = quest ? session.Snapshot.QuestInventory : session.Snapshot.Inventory;
            int slot = -1;
            for (int i = 0; i < slots.Count; i++)
            {
                if (quest && slots[i].ItemId == id) { slot = i; break; }
                if (slots[i].IsEmpty && slot < 0) slot = i;
            }
            if (slot < 0) throw new InvalidOperationException(LocalizationCatalog.Lookup("ui.chat.command.gm.inventory_full", language));
            return AwaitChatReply(() => socialClient.GiveOwnItemAsync(slot, type, id, count, seconds, quest, socialToken),
                0x31000061, p => p.Length == 20 && Protocol0104.Read32(p, 0) == (quest ? 2 : 1) &&
                    Protocol0104.Read32(p, 4) == slot && Protocol0104.Read16(p, 8) == type && Protocol0104.Read16(p, 10) == id,
                0x31000062);
        }
    }
}
