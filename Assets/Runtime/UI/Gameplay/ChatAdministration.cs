using System;
using System.Collections.Generic;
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
            void Add(string name, string description, string arguments = "", string example = "", int level = 30)
            {
                commands.Add(new ChatCommand(name, arguments, description, example, ChatCommandKind.Administration, level));
            }

            Add("chnum", ru ? "Показывает текущий канал." : "Shows your channel.", level: 50);
            Add("chinfo", ru ? "Показывает число игроков в каждом канале." : "Lists the player count in each channel.", level: 50);
            Add("chwarp", ru ? "Переводит в другой канал." : "Switches to another channel.",
                ru ? "<канал>" : "<channel>", "2", 50);
            Add("motd", ru ? "Задаёт сообщение при входе." : "Sets the login message.",
                ru ? "<тип> -текст" : "<type> -text", ru ? "0 -Добро пожаловать!" : "0 -Welcome!");
            foreach (string name in new[] { "announce", "bcast" })
                Add(name, ru ? "Объявление для зоны (0), канала (1), шарда (2) или всех (3)."
                    : "Announces to the area (0), channel (1), shard (2) or everyone (3).",
                    ru ? "<0–3> <тип> <сек> -текст" : "<0–3> <type> <sec> -text",
                    ru ? "0 0 5 -Привет!" : "0 0 5 -Hello!");
            Add("summon", ru ? "Создаёт от 1 до 100 временных NPC рядом с вами." : "Spawns 1 to 100 temporary NPCs near you.",
                ru ? "<тип NPC> [число]" : "<NPC type> [count]", "249 1");
            Add("groupsummon", ru ? "Создаёт временную группу NPC." : "Spawns a temporary NPC group.",
                ru ? "<ID группы>" : "<group ID>", "1");
            Add("summonshiny", ru ? "Создаёт предмет для подбора рядом с вами." : "Spawns a pickup near you.",
                ru ? "<тип>" : "<type>", "60");
            Add("unsummon", ru ? "Убирает призванного NPC по прицелу или ID." : "Removes a summoned NPC by aim or ID.", "[NPC ID]", "42");
            Add("invisible", ru ? "Переключает невидимость для мобов. Другие игроки вас видят." : "Toggles invisibility to mobs. Other players can still see you.");
            Add("invulnerable", ru ? "Переключает неуязвимость." : "Toggles invulnerability.");
            Add("gmmarker", ru ? "Показывает или скрывает значок GM." : "Toggles the GM marker.");
            Add("rateT", ru ? "Показывает или меняет процент награды в таро." : "Shows or sets Taros reward rates.", "[0–4 0–1000]", "1 100");
            Add("rateF", ru ? "Показывает или меняет процент награды в материи слияния." : "Shows or sets Fusion Matter reward rates.", "[0–4 0–1000]", "2 100");

            Add("warptopc", ru ? "Переносит вас к игроку по ID." : "Warps you to a player by ID.", "<ID>", "42");
            Add("unstick", ru ? "Помогает выбраться, если вы застряли." : "Moves you out of a stuck position.");
            string move = ru ? "Переносит первого игрока ко второму." : "Warps the first player to the second.";
            string fullName = ru ? "<имя> <фамилия>" : "<first> <last>";
            Add("teleport_i_i", move, "<ID> <ID>", "42 43");
            Add("teleport_ui_ui", move, "<UID> <UID>", "1001 1002");
            Add("teleport_i_n", move, "<ID> " + fullName, "42 Alex Hero");
            Add("teleport_n_n", move, fullName + " ; " + fullName, "Alex Hero;Sam Star");
            foreach (string suffix in new[] { "i", "ui", "n" })
            {
                string target = suffix == "i" ? "<ID>" : suffix == "ui" ? "<UID>" : fullName;
                string example = suffix == "i" ? "42" : suffix == "ui" ? "1001" : "Alex Hero";
                Add("locate_" + suffix, ru ? "Показывает карту и координаты игрока." : "Shows the player's map and coordinates.", target, example);
                Add("kick_" + suffix, ru ? "Отключает игрока от сервера." : "Disconnects a player.", target, example);
                Add("mute_" + suffix + "_on", ru ? "Запрещает игроку писать в свободный чат." : "Mutes a player's free chat.", target, example);
                Add("mute_" + suffix + "_off", ru ? "Возвращает игроку доступ к свободному чату." : "Restores a player's free chat.", target, example);
                Add("unstick_" + suffix, ru ? "Освобождает застрявшего игрока." : "Moves a stuck player to safety.", target, example);
                Add("teleport2me_" + suffix, ru ? "Переносит игрока к вам." : "Warps a player to you.", target, example);
                string Order(string who, string where) => suffix == "n" ? where + " " + who : who + " " + where;
                Add("teleportXYZ_" + suffix, ru ? "Переносит игрока по координатам в метрах." : "Warps a player to coordinates in metres.",
                    Order(target, "<X> <Y> <Z>"), Order(example, "6320 1872 -55"));
                Add("teleportMapXYZ_" + suffix, ru ? "Переносит в экземпляр той же карты. Координаты в метрах." : "Warps within the same map to an instance. Use metres.",
                    Order(target, ru ? "<инстанс> <X> <Y> <Z>" : "<instance> <X> <Y> <Z>"), Order(example, "0 6320 1872 -55"));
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
                throw new InvalidOperationException(T("Command unavailable.", "Команда недоступна."));
            int selected = IsVisible(administrationTarget) && administrationTarget.IsNpc ? administrationTarget.Entity.Id : 0;
            if (command.Name == "unsummon" && args.Length == 0 && selected == 0)
                throw new InvalidOperationException(T("Aim at a summoned NPC or supply its ID.", "Наведите прицел на призванного NPC или укажите его ID."));
            (int x, int y, int z) shiny = default;
            if (command.Name == "summonshiny")
            {
                if (!locationDebugWorld || !locationDebugWorld.Player)
                    throw new InvalidOperationException(T("Player position unavailable.", "Координаты игрока недоступны."));
                var p = WorldCoordinates.ToServer(locationDebugWorld.Player.position);
                shiny = (p.x + UnityEngine.Random.Range(200, 600), p.y + UnityEngine.Random.Range(200, 600), p.z);
            }
            try
            {
                await socialClient.SendAdministrationAsync(command.Name, args, selected, shiny, socialToken);
            }
            catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
            {
                throw new ArgumentException(command.Usage('/') + T("\nExample  /", "\nПример  /") + command.Example, error);
            }
            if (!disposed) ShowSystemChat(T("Request sent  /", "Запрос отправлен  /") + command.Name);
        }

        void ReceiveAdministration(ProtocolFrame frame)
        {
            string line = AdministrationReply(frame, language == "ru");
            if (line != null) ShowSystemChat(line);
        }

        internal static string AdministrationReply(ProtocolFrame frame, bool ru)
        {
            var p = frame.Payload;
            int Word(int offset) => Protocol0104.Read32(p, offset);
            switch (frame.PacketType)
            {
                case ProtocolAdministration.Announcement:
                    Protocol0104.RequireSize(p, 1032);
                    return (ru ? "Объявление  " : "Announcement  ") + Protocol0104.ReadUtf16(p, 8, 512);
                case ProtocolAdministration.Location:
                    Protocol0104.RequireSize(p, 96);
                    string player = Protocol0104.ReadUtf16(p, 40, 10) + " " + Protocol0104.ReadUtf16(p, 60, 18);
                    return $"{player}  ID {Word(8)}  UID {Protocol0104.Read64(p, 0)}  " +
                        (ru ? "карта " : "map ") + $"{Word(24)}  XYZ {Word(28)}, {Word(32)}, {Word(36)}";
                case ProtocolAdministration.Rates:
                    Protocol0104.RequireSize(p, 40);
                    // Index zero sets all categories. The four actual rates are multipliers.
                    string Rate(int i) => BitConverter.Int32BitsToSingle(Word(i * 4)).ToString("0.##%");
                    string Rates(int i) => $"{Rate(i)} / {Rate(i + 1)} / {Rate(i + 2)} / {Rate(i + 3)}";
                    return (ru ? "Бой / миссии / находки / гонки" : "Combat / missions / pickups / racing") +
                        $"\nTaros  {Rates(1)}\nFM  {Rates(6)}";
                case ProtocolAdministration.CurrentChannel:
                    Protocol0104.RequireSize(p, 4);
                    return (ru ? "Текущий канал  " : "Current channel  ") + Word(0);
                case ProtocolAdministration.Channels:
                    if (p == null || p.Length < 8 || (p.Length - 8) % 8 != 0 || Word(4) != (p.Length - 8) / 8)
                        throw new ProtocolException("Invalid channel list.");
                    var entries = new List<string>();
                    for (int i = 8; i < p.Length; i += 8) entries.Add($"{Word(i)} ({Word(i + 4)})");
                    return (ru ? "Каналы (игроков)  " : "Channels (players)  ") + string.Join(", ", entries);
                case ProtocolAdministration.ChannelChanged:
                    Protocol0104.RequireSize(p, 1);
                    return ru ? "Канал изменён." : "Channel changed.";
                case ProtocolAdministration.ChannelFailed:
                    Protocol0104.RequireSize(p, 4);
                    return Word(0) switch
                    {
                        2 => ru ? "Вы уже на этом канале." : "You are already in this channel.",
                        4 => ru ? "Канал заполнен." : "Channel is full.",
                        _ => ru ? "Канал недоступен." : "Channel unavailable."
                    };
                case ProtocolWorld.SpecialStateSuccess:
                    Protocol0104.RequireSize(p, 8);
                    string state = p[4] switch
                    {
                        1 => ru ? "Значок GM" : "GM marker",
                        ProtocolWorld.InvisibleToMobsFlag => ru ? "Невидимость для мобов" : "Invisible to mobs",
                        4 => ru ? "Неуязвимость" : "Invulnerability",
                        64 => (ru ? "Запрет чата для ID " : "Mute for ID ") + Word(0),
                        _ => null
                    };
                    if (state == null) return null;
                    return state + ((p[5] & p[4]) != 0 ? (ru ? "  вкл." : "  on") : (ru ? "  выкл." : "  off"));
                default:
                    return null;
            }
        }
    }
}
