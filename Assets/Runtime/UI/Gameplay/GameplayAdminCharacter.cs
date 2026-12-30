using System;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        // RustyFusion PC_CANDY_MAX and PC_FUSIONMATTER_MAX for developer accounts.
        const int AdminBalanceLimit = 999_999_999;

        internal int CurrentAdminValue(string key) => key switch
        {
            "level" => session.Snapshot.Level,
            "batteryW" => session.Snapshot.WeaponBattery,
            "batteryN" => session.Snapshot.NanoBattery,
            "taro" => session.Snapshot.Taros,
            "fm" => session.Snapshot.FusionMatter,
            "speed" when locationDebugWorld => locationDebugWorld.ChatRunSpeed,
            "jump" when locationDebugWorld => locationDebugWorld.ChatJumpSpeed,
            "fly" when locationDebugWorld => locationDebugWorld.ChatFlight ? 1 : 0,
            "invisible" => session.Snapshot.InvisibleToMobs ? 1 : 0,
            _ => -1
        };

        internal async Task<string> ApplyAdminValue(string key, int amount)
        {
            socialToken.ThrowIfCancellationRequested();
            if (!AdminAvailable || socialClient.World == null || socialClient.World.UserLevel > ChatCommandCatalog.Developer)
                throw new InvalidOperationException(T("Admin menu unavailable.", "Меню администратора недоступно."));
            int player = session.Snapshot.PlayerId;
            int current = CurrentAdminValue(key);
            if (player != socialClient.World.PlayerId || current < 0 || key == "level" && sendChat == null)
                throw new InvalidOperationException(T("Character unavailable.", "Персонаж недоступен."));

            int target = AdminCharacterTarget(key, current, amount, language == "ru");
            if (key == "invisible")
            {
                // The GM packet toggles the bit. Never send another toggle to confirm an existing state.
                if (target != current)
                    await AwaitChatReply(() => SendWorldChat("/invisible"), ProtocolWorld.SpecialStateSuccess,
                        p => MatchesAdminValueReply(key, player, target, p));
                return target == 1 ? T("Mobs now ignore you.", "Мобы вас не замечают.") :
                    T("Mobs can see you again.", "Мобы снова вас видят.");
            }
            if (key == "fly")
            {
                if (target == 1 && !locationDebugWorld.CanFly)
                    throw new InvalidOperationException(T("Cannot fly right now.", "Сейчас нельзя включить полёт."));
                // Flight is a local motor mode and has no server reply.
                await SendWorldChat(target == 1 ? "/fly on" : "/fly off");
                if (CurrentAdminValue(key) != target)
                    throw new InvalidOperationException(T("Flight mode did not change.", "Не удалось изменить режим полёта."));
                return target == 1 ? T("Flight enabled.", "Полёт включён.") : T("Flight disabled.", "Полёт выключен.");
            }

            await AwaitChatReply(() => SendWorldChat($"/{key} {target}"),
                key == "level" ? ProtocolWorld.PlayerLevelChanged : 0x310000c5u,
                p => MatchesAdminValueReply(key, player, target, p), key == "level" ? ProtocolChat.Failure : 0);

            return key switch
            {
                "level" => T($"Character level set to {target}.", $"Установлен уровень {target}."),
                "batteryW" => T($"+{amount} weapon boosts. Total {target}.", $"+{amount} бустов оружия. Всего {target}."),
                "batteryN" => T($"+{amount} Nano potions. Total {target}.", $"+{amount} зелий Нано. Всего {target}."),
                "speed" => T($"Run speed set to {target} cm/s.", $"Скорость бега — {target} см/с."),
                "jump" => T($"Jump speed set to {target} cm/s.", $"Скорость прыжка — {target} см/с."),
                "taro" => T($"+{amount} Taros. Balance {target}.", $"+{amount} таро. На счету {target}."),
                "fm" => T($"+{amount} Fusion Matter. Balance {target}.", $"+{amount} ед. материи слияния. Всего {target}."),
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
        }

        internal static int AdminCharacterTarget(string key, int current, int amount, bool ru)
        {
            switch (key)
            {
                case "level":
                    if (amount is < 1 or > 36)
                        throw new ArgumentException(ru ? "Укажите уровень от 1 до 36." : "Enter a level from 1 to 36.");
                    return amount;
                case "speed":
                case "jump":
                    const int max = NetworkWorldController.MaxChatMovementValue;
                    if (amount < 0 || amount > max)
                        throw new ArgumentException(ru ? $"Укажите скорость от 0 до {max} см/с." : $"Enter a speed from 0 to {max} cm/s.");
                    return amount;
                case "fly":
                case "invisible":
                    if (amount is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(amount));
                    return amount;
                case "batteryW":
                case "batteryN":
                case "taro":
                case "fm":
                    // GM_SET_VALUE accepts an absolute balance. Check the headroom before adding.
                    int limit = key is "batteryW" or "batteryN" ? 9999 : AdminBalanceLimit;
                    if (current < 0 || current >= limit)
                        throw new InvalidOperationException(ru ? "Баланс достиг предела." : "Balance limit reached.");
                    int remaining = limit - current;
                    if (amount < 1 || amount > remaining)
                        throw new ArgumentException(ru ? $"Можно добавить от 1 до {remaining}." : $"Add between 1 and {remaining}.");
                    return current + amount;
                default: throw new ArgumentOutOfRangeException(nameof(key));
            }
        }

        internal static bool MatchesAdminValueReply(string key, int player, int target, byte[] payload)
        {
            if (key == "invisible")
                return payload.Length == 8 && Protocol0104.Read32(payload, 0) == player &&
                    payload[4] == ProtocolWorld.InvisibleToMobsFlag &&
                    ((payload[5] & ProtocolWorld.InvisibleToMobsFlag) != 0) == (target == 1);
            if (key == "level")
                return payload.Length == 8 && Protocol0104.Read32(payload, 0) == player && Protocol0104.Read16(payload, 4) == target;
            int kind = key switch { "batteryW" => 2, "batteryN" => 3, "fm" => 4, "taro" => 5, "speed" => 6, "jump" => 7, _ => 0 };
            return kind != 0 && payload.Length == 12 && Protocol0104.Read32(payload, 0) == player &&
                Protocol0104.Read32(payload, 4) == kind && Protocol0104.Read32(payload, 8) == target;
        }
    }
}
