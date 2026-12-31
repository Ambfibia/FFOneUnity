using System;
using System.Collections.Generic;
using FFOne.Content;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        NetworkEntityView administrationTarget;

        internal static void AddAdministrationCommands(List<ChatCommand> commands, bool ru)
        {
            string Text(string key) => LocalizationCatalog.Lookup(key, ru ? "ru" : "en");
            void Add(string name, string description, string arguments = "", string example = "", int level = 30)
            {
                commands.Add(new ChatCommand(name, arguments, description, example, ChatCommandKind.Administration, level));
            }

            Add("chnum", Text("ui.command.chnum.description"), level: 50);
            Add("chinfo", Text("ui.command.chinfo.description"), level: 50);
            Add("chwarp", Text("ui.command.chwarp.description"),
                Text("ui.command.chwarp.arguments"), "2", 50);
            Add("motd", Text("ui.command.motd.description"),
                Text("ui.command.motd.arguments"), Text("ui.command.motd.example"));
            foreach (string name in new[] { "announce", "bcast" })
                Add(name, Text("ui.command.announce.description"),
                    Text("ui.command.announce.arguments"),
                    Text("ui.command.announce.example"));
            Add("summon", Text("ui.command.summon.description"),
                Text("ui.command.summon.arguments"), "249 1");
            Add("groupsummon", Text("ui.command.groupsummon.description"),
                Text("ui.command.groupsummon.arguments"), "1");
            Add("summonshiny", Text("ui.command.summonshiny.description"),
                Text("ui.command.summonshiny.arguments"), "60");
            Add("unsummon", Text("ui.command.unsummon.description"), "[NPC ID]", "42");
            Add("invisible", Text("ui.command.invisible.description"));
            Add("invulnerable", Text("ui.command.invulnerable.description"));
            Add("gmmarker", Text("ui.command.gmmarker.description"));
            Add("rateT", Text("ui.command.ratet.description"), "[0–4 0–1000]", "1 100");
            Add("rateF", Text("ui.command.ratef.description"), "[0–4 0–1000]", "2 100");

            Add("warptopc", Text("ui.command.warptopc.description"), "<ID>", "42");
            Add("unstick", Text("ui.command.unstick.description"));
            string move = Text("ui.command.teleport.description");
            string fullName = Text("ui.command.teleport.full_name");
            Add("teleport_i_i", move, "<ID> <ID>", "42 43");
            Add("teleport_ui_ui", move, "<UID> <UID>", "1001 1002");
            Add("teleport_i_n", move, "<ID> " + fullName, "42 Alex Hero");
            Add("teleport_n_n", move, fullName + " ; " + fullName, "Alex Hero;Sam Star");
            foreach (string suffix in new[] { "i", "ui", "n" })
            {
                string target = suffix == "i" ? "<ID>" : suffix == "ui" ? "<UID>" : fullName;
                string example = suffix == "i" ? "42" : suffix == "ui" ? "1001" : "Alex Hero";
                Add("locate_" + suffix, Text("ui.command.locate.description"), target, example);
                Add("kick_" + suffix, Text("ui.command.kick.description"), target, example);
                Add("mute_" + suffix + "_on", Text("ui.command.mute_on.description"), target, example);
                Add("mute_" + suffix + "_off", Text("ui.command.mute_off.description"), target, example);
                Add("unstick_" + suffix, Text("ui.command.unstick_player.description"), target, example);
                Add("teleport2me_" + suffix, Text("ui.command.teleport2me.description"), target, example);
                string Order(string who, string where) => suffix == "n" ? where + " " + who : who + " " + where;
                Add("teleportXYZ_" + suffix, Text("ui.command.teleportxyz.description"),
                    Order(target, "<X> <Y> <Z>"), Order(example, "6320 1872 -55"));
                Add("teleportMapXYZ_" + suffix, Text("ui.command.teleportmapxyz.description"),
                    Order(target, Text("ui.command.teleportmapxyz.arguments")), Order(example, "0 6320 1872 -55"));
            }
        }

        // Opening NanoCom suspends aiming and clears the HUD target.
        void CaptureAdministrationTarget(bool active)
        {
            administrationTarget = active && IsVisible(targetActor) ? targetActor : null;
        }

        async Task SendAdministration(ChatCommand command, string[] args)
        {
            if (socialClient?.World == null || !command.Available('/', socialClient.World.UserLevel))
                throw new InvalidOperationException(T("ui.chat_administration.command_unavailable"));
            int selected = IsVisible(administrationTarget) && administrationTarget.IsNpc ? administrationTarget.Entity.Id : 0;
            if (command.Name == "unsummon" && args.Length == 0 && selected == 0)
                throw new InvalidOperationException(T("ui.chat_administration.aim_at_a_summoned_npc_or_supply"));
            (int x, int y, int z) shiny = default;
            if (command.Name == "summonshiny")
            {
                if (!locationDebugWorld || !locationDebugWorld.Player)
                    throw new InvalidOperationException(T("ui.chat_administration.player_position_unavailable"));
                var p = WorldCoordinates.ToServer(locationDebugWorld.Player.position);
                shiny = (p.x + UnityEngine.Random.Range(200, 600), p.y + UnityEngine.Random.Range(200, 600), p.z);
            }
            try
            {
                await socialClient.SendAdministrationAsync(command.Name, args, selected, shiny, socialToken);
            }
            catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
            {
                throw new ArgumentException(command.Usage('/') + T("ui.chat_administration.example") + command.Example, error);
            }
            if (!disposed) ShowSystemChat(ChatLine.Localized("ui.hud.chat.command.requested",
                text => text.Replace("{command}", command.Name)));
        }

        void ReceiveAdministration(ProtocolFrame frame)
        {
            ShowSystemChat(AdministrationReply(frame, language == "ru"));
        }

        internal static ChatLine AdministrationReply(ProtocolFrame frame, bool ru)
        {
            var p = frame.Payload;
            int Word(int offset) => Protocol0104.Read32(p, offset);
            switch (frame.PacketType)
            {
                case ProtocolAdministration.Announcement:
                    Protocol0104.RequireSize(p, 1032);
                    return new ChatLine(LocalizationCatalog.Lookup("ui.command.announcement", ru ? "ru" : "en") +
                        Protocol0104.ReadUtf16(p, 8, 512));
                case ProtocolAdministration.Location:
                    Protocol0104.RequireSize(p, 96);
                    string player = Protocol0104.ReadUtf16(p, 40, 10) + " " + Protocol0104.ReadUtf16(p, 60, 18);
                    string id = Word(8).ToString(), uid = Protocol0104.Read64(p, 0).ToString(), map = Word(24).ToString();
                    string position = $"{Word(28)}, {Word(32)}, {Word(36)}";
                    return ChatLine.Localized("ui.hud.chat.command.location", text => text
                        .Replace("{id}", id).Replace("{uid}", uid).Replace("{map}", map)
                        .Replace("{position}", position).Replace("{player}", player));
                case ProtocolAdministration.Rates:
                    Protocol0104.RequireSize(p, 40);
                    // Index zero sets all categories. The four actual rates are multipliers.
                    string Rate(int i) => BitConverter.Int32BitsToSingle(Word(i * 4)).ToString("0.##%");
                    string Rates(int i) => $"{Rate(i)} / {Rate(i + 1)} / {Rate(i + 2)} / {Rate(i + 3)}";
                    string taros = Rates(1), fm = Rates(6);
                    return ChatLine.Localized("ui.hud.chat.command.rates", text => text.Replace("{taros}", taros).Replace("{fm}", fm));
                case ProtocolAdministration.CurrentChannel:
                    Protocol0104.RequireSize(p, 4);
                    string channel = Word(0).ToString();
                    return ChatLine.Localized("ui.hud.chat.command.channel", text => text.Replace("{channel}", channel));
                case ProtocolAdministration.Channels:
                    if (p == null || p.Length < 8 || (p.Length - 8) % 8 != 0 || Word(4) != (p.Length - 8) / 8)
                        throw new ProtocolException("Invalid channel list.");
                    var entries = new List<string>();
                    for (int i = 8; i < p.Length; i += 8) entries.Add($"{Word(i)} ({Word(i + 4)})");
                    string channels = string.Join(", ", entries);
                    return ChatLine.Localized("ui.hud.chat.command.channels", text => text.Replace("{channels}", channels));
                case ProtocolAdministration.ChannelChanged:
                    Protocol0104.RequireSize(p, 1);
                    return ChatLine.Localized("ui.hud.chat.command.changed");
                case ProtocolAdministration.ChannelFailed:
                    Protocol0104.RequireSize(p, 4);
                    return ChatLine.Localized(Word(0) switch
                    {
                        2 => "ui.hud.chat.command.same_channel",
                        4 => "ui.hud.chat.command.full",
                        _ => "ui.hud.chat.command.unavailable"
                    });
                case ProtocolWorld.SpecialStateSuccess:
                    Protocol0104.RequireSize(p, 8);
                    string key = p[4] switch
                    {
                        1 => "ui.hud.chat.command.marker",
                        ProtocolWorld.InvisibleToMobsFlag => "ui.hud.chat.command.invisible",
                        4 => "ui.hud.chat.command.invulnerable",
                        64 => "ui.hud.chat.command.mute",
                        _ => null
                    };
                    if (key == null) return default;
                    string state = LocalizationCatalog.Lookup((p[5] & p[4]) != 0 ? "ui.command.state.on" : "ui.command.state.off",
                        ru ? "ru" : "en");
                    string target = Word(0).ToString();
                    return ChatLine.Localized(key, text => text.Replace("{id}", target).Replace("{state}", state));
                default:
                    return default;
            }
        }
    }
}
