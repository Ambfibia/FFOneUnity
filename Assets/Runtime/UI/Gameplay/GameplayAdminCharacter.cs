using FFOne.Content;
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
            "noclip" when locationDebugWorld => locationDebugWorld.NoClip ? 1 : 0,
            "invisible" => session.Snapshot.InvisibleToMobs ? 1 : 0,
            _ => -1
        };

        internal async Task<string> ApplyAdminValue(string key, int amount)
        {
            socialToken.ThrowIfCancellationRequested();
            if (!AdminAvailable || socialClient.World == null || socialClient.World.UserLevel > ChatCommandCatalog.Developer)
                throw new InvalidOperationException(T("ui.admin_character.admin_menu_unavailable"));
            int player = session.Snapshot.PlayerId;
            int current = CurrentAdminValue(key);
            if (player != socialClient.World.PlayerId || current < 0 || key == "level" && sendChat == null)
                throw new InvalidOperationException(T("ui.admin_character.character_unavailable"));

            int target = AdminCharacterTarget(key, current, amount, language == "ru");
            if (key == "noclip")
            {
                if (locationDebugWorld.SetNoClip(target == 1) != (target == 1))
                    throw new InvalidOperationException(T("ui.admin_character.cannot_fly_right_now"));
                return T(target == 1 ? "ui.admin_stats.noclip_on" : "ui.admin_stats.noclip_off");
            }
            if (key == "invisible")
            {
                // The GM packet toggles the bit. Never send another toggle to confirm an existing state.
                if (target != current)
                    await AwaitChatReply(() => SendWorldChat("/invisible"), ProtocolWorld.SpecialStateSuccess,
                        p => MatchesAdminValueReply(key, player, target, p));
                return target == 1 ? T("ui.admin_character.mobs_now_ignore_you") :
                    T("ui.admin_character.mobs_can_see_you_again");
            }
            if (key == "fly")
            {
                if (target == 1 && !locationDebugWorld.CanFly)
                    throw new InvalidOperationException(T("ui.admin_character.cannot_fly_right_now"));
                // Flight is a local motor mode and has no server reply.
                await SendWorldChat(target == 1 ? "/fly on" : "/fly off");
                if (CurrentAdminValue(key) != target)
                    throw new InvalidOperationException(T("ui.admin_character.flight_mode_did_not_change"));
                return target == 1 ? T("ui.admin_character.flight_enabled") : T("ui.admin_character.flight_disabled");
            }

            await AwaitChatReply(() => SendWorldChat($"/{key} {target}"),
                key == "level" ? ProtocolWorld.PlayerLevelChanged : 0x310000c5u,
                p => MatchesAdminValueReply(key, player, target, p), key == "level" ? ProtocolChat.Failure : 0);

            return key switch
            {
                "level" => T("ui.admin_character.character_level_set_to_target").Substitute("{target}", target.ToString()),
                "batteryW" => T("ui.admin_character.amount_weapon_boosts_total_target").Substitute("{amount}", amount.ToString()).Substitute("{target}", target.ToString()),
                "batteryN" => T("ui.admin_character.amount_nano_potions_total_target").Substitute("{amount}", amount.ToString()).Substitute("{target}", target.ToString()),
                "speed" => T("ui.admin_character.run_speed_set_to_target_cm_s").Substitute("{target}", target.ToString()),
                "jump" => T("ui.admin_character.jump_speed_set_to_target_cm_s").Substitute("{target}", target.ToString()),
                "taro" => T("ui.admin_character.amount_taros_balance_target").Substitute("{amount}", amount.ToString()).Substitute("{target}", target.ToString()),
                "fm" => T("ui.admin_character.amount_fusion_matter_balance_target").Substitute("{amount}", amount.ToString()).Substitute("{target}", target.ToString()),
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
        }

        internal static int AdminCharacterTarget(string key, int current, int amount, bool ru)
        {
            switch (key)
            {
                case "level":
                    if (amount is < 1 or > 36)
                        throw new ArgumentException(LocalizationCatalog.Lookup("ui.admin_character.enter_a_level_from_1_to_36", ru ? "ru" : "en"));
                    return amount;
                case "speed":
                case "jump":
                    const int max = NetworkWorldController.MaxChatMovementValue;
                    if (amount < 0 || amount > max)
                        throw new ArgumentException(LocalizationCatalog.Lookup("ui.admin_character.enter_a_speed_from_0_to_max", ru ? "ru" : "en").Substitute("{max}", max.ToString()));
                    return amount;
                case "fly":
                case "noclip":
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
                        throw new InvalidOperationException(LocalizationCatalog.Lookup("ui.admin_character.balance_limit_reached", ru ? "ru" : "en"));
                    int remaining = limit - current;
                    if (amount < 1 || amount > remaining)
                        throw new ArgumentException(LocalizationCatalog.Lookup("ui.admin_character.add_between_1_and_remaining", ru ? "ru" : "en").Substitute("{remaining}", remaining.ToString()));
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
