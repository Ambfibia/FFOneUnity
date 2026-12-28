using System;
using System.Collections.Generic;

namespace FFOne.UI
{
    internal enum ChatCommandKind
    {
        Server, CashMall, Admin, Location, Taros, FusionMatter, Health, Warp, Item, Nano,
        WeaponBattery, NanoBattery, Speed, Jump, GoTo, QuestItem, Flight, Diagnostics, Gameplay, Administration
    }

    internal sealed class ChatCommand
    {
        internal readonly string Name, Arguments, Description, Example;
        internal readonly ChatCommandKind Kind;
        internal readonly int MaxUserLevel;

        internal ChatCommand(string name, string arguments, string description, string example, ChatCommandKind kind, int maxUserLevel)
        {
            Name = name;
            Arguments = arguments;
            Description = description;
            Example = name + (example.Length == 0 ? "" : " " + example);
            Kind = kind;
            MaxUserLevel = maxUserLevel;
        }

        internal string Usage(char prefix) => prefix + Name + (Arguments.Length == 0 ? "" : " " + Arguments);
        internal bool Available(char prefix, int level) =>
            (prefix == '/' || prefix == '!' && Kind == ChatCommandKind.Server) && level <= MaxUserLevel;
    }

    // Only FreeChat accepts the legacy ! prefix. Operator actions use dedicated 0104 requests.
    internal static class ChatCommandCatalog
    {
        internal const int Developer = 50;
        const int GM = 30;
        static readonly List<ChatCommand> english = Build(false);
        static readonly List<ChatCommand> russian = Build(true);

        internal static IReadOnlyList<ChatCommand> For(string language) => language == "ru" ? russian : english;

        static readonly ChatCommand permissionsEn = new("perms", "<ID>", "Shows permissions. Use a dot for yourself.", ".", ChatCommandKind.Server, int.MaxValue);
        static readonly ChatCommand permissionsRu = new("perms", "<ID>", "Показывает права игрока. Точка означает ваш персонаж.", ".", ChatCommandKind.Server, int.MaxValue);

        internal static ChatCommand HintFor(ChatCommand command, string language, int level) =>
            command.Name == "perms" && level >= 99 ? (language == "ru" ? permissionsRu : permissionsEn) : command;

        internal static ChatCommand Find(string token, string language)
        {
            if (string.IsNullOrEmpty(token) || token[0] is not ('/' or '!')) return null;
            string name = token.Substring(1);
            foreach (var command in For(language))
                if (command.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    (token[0] == '/' || command.Kind == ChatCommandKind.Server)) return command;
            return null;
        }

        static List<ChatCommand> Build(bool ru)
        {
            var commands = new List<ChatCommand>();
            void Add(string names, string description, string arguments = "", string example = "",
                int level = int.MaxValue, ChatCommandKind kind = ChatCommandKind.Server)
            {
                foreach (string name in names.Split(' '))
                    commands.Add(new ChatCommand(name, arguments, description, example, kind, level));
            }

            Add("help", ru ? "Показывает список серверных команд." : "Lists the server commands.");
            Add("ping", ru ? "Показывает задержку соединения с сервером." : "Shows your connection latency.");
            Add("about", ru ? "Показывает версию сервера и протокола." : "Shows the server and protocol versions.");
            Add("cashmall", ru ? "Открывает магазин." : "Opens the Cash Mall.", kind: ChatCommandKind.CashMall);
            Add("redeem", ru ? "Активирует ваш промокод без пробелов." : "Redeems your code. Enter it without spaces.",
                ru ? "<код>" : "<code>", "YOURCODE");
            Add("refresh", ru ? "Заново загружает объекты вокруг вас." : "Refreshes nearby entities.");
            Add("registerall", ru ? "Открывает все транспортные станции." : "Unlocks all transport stops.");
            Add("unregisterall", ru ? "Сбрасывает регистрацию всех станций." : "Clears all transport registrations.");
            Add("perms", ru ? "Показывает права игрока. Точка означает ваш персонаж. Укажите уровень для изменения прав."
                : "Shows permissions. Use a dot for yourself. Supply a level to change permissions.",
                ru ? "<ID> [уровень] [save]" : "<ID> [level] [save]", ".");

            Add("level levelx", ru ? "Задаёт уровень персонажа без выдачи Нано." : "Sets your level without granting Nanos.",
                "<1-36>", "10", Developer);
            Add("whois", ru ? "Показывает сведения о ближайшем NPC." : "Shows information about the nearest NPC.", level: Developer);
            Add("startquest", ru ? "Начинает миссию по её ID." : "Starts a mission by its ID.",
                ru ? "<ID миссии>" : "<mission ID>", "3", Developer);
            Add("deletequest", ru ? "Убирает миссию из списка завершённых." : "Removes a mission from your completed list.",
                ru ? "<ID миссии>" : "<mission ID>", "1", Developer);
            Add("admin", ru ? "Открывает меню администратора с предметами, Нано, картой и настройками меток."
                : "Opens the admin menu for items, Nanos, teleportation and world labels.", level: Developer, kind: ChatCommandKind.Admin);
            Add("viewloc viweloc", ru ? "Координаты над головами. Группы переключаются отдельно. Без аргументов переключает все."
                : "Shows coordinates above entities. Toggle each group separately or omit arguments for all.",
                ru ? "[группа] [on|off] [ID] [формат]" : "[group] [on|off] [ID] [format]", "npc on", Developer, ChatCommandKind.Location);
            Add("rule", ru ? "Показывает в чате справку о транспорте или объединении предметов." : "Shows vehicle or item combining instructions in chat.",
                "<1|2>", "1", Developer, ChatCommandKind.Diagnostics);
            Add("viewid", ru ? "Показывает ID и типы сущностей над ними." : "Toggles entity IDs and types above actors.",
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("viewcol", ru ? "Показывает коллайдер под прицелом и точку попадания." : "Shows the collider and hit point under your crosshair.",
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("viewnetinfo", ru ? "Показывает входящий трафик. history переключает историю пакетов." : "Shows inbound traffic. Use history to toggle recent packets.",
                "[history]", "history", Developer, ChatCommandKind.Diagnostics);
            Add("tasklog", ru ? "Выводит ID активных заданий." : "Lists your active task IDs.",
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("qinven", ru ? "Показывает ячейки, ID и количество предметов заданий." : "Lists quest inventory slots, IDs and quantities.",
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("hideui", ru ? "Скрывает HUD. Нажмите Enter и повторите команду, чтобы его вернуть." : "Hides the HUD. Press Enter and repeat to restore it.",
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("fly", ru ? "Переключает полёт. Пробел поднимает, Shift опускает." : "Toggles flight. Space ascends, Shift descends.",
                "[on|off]", "on", Developer, ChatCommandKind.Flight);
            Add("speed", ru ? "Задаёт скорость бега в см/с. Обычная скорость 800." : "Sets run speed in cm/s. Default 800.",
                "<0-16000>", "900", Developer, ChatCommandKind.Speed);
            Add("jump", ru ? "Задаёт базовую скорость прыжка в см/с. По умолчанию 568." : "Sets base jump speed in cm/s. Default 568.",
                "<0-16000>", "750", Developer, ChatCommandKind.Jump);
            Add("batteryW", ru ? "Устанавливает заряд оружия." : "Sets your weapon battery.",
                ru ? "<заряд>" : "<amount>", "100", Developer, ChatCommandKind.WeaponBattery);
            Add("batteryN", ru ? "Устанавливает заряд Нано." : "Sets your Nano battery.",
                ru ? "<заряд>" : "<amount>", "100", Developer, ChatCommandKind.NanoBattery);
            Add("taro taros", ru ? "Задаёт количество таро." : "Sets your Taros balance.",
                ru ? "<сумма>" : "<amount>", "1000", Developer, ChatCommandKind.Taros);
            Add("fm fusionmatter", ru ? "Задаёт количество материи слияния." : "Sets your Fusion Matter.",
                ru ? "<количество>" : "<amount>", "500", Developer, ChatCommandKind.FusionMatter);
            Add("hp health", ru ? "Задаёт текущее здоровье персонажа." : "Sets your current health.",
                "<HP>", "100", Developer, ChatCommandKind.Health);
            Add("warp", ru ? "Переносит в центр сектора карты по его индексам X и Y." : "Warps to the center of the specified map tile.",
                "<X> <Y>", "5 4", Developer, ChatCommandKind.Warp);
            Add("goto", ru ? "Переносит по серверным координатам в см. Высота по умолчанию 10000." : "Warps to server coordinates in cm. Default height 10000.",
                "<X> <Y> [Z]", "648846 194661 -5667", Developer, ChatCommandKind.GoTo);
            Add("item itemN", ru ? "Выдаёт предмет в свободную ячейку. Тип от 0 до 10, срок в секундах." : "Gives an item in a free slot. Type 0 to 10, duration in seconds.",
                ru ? "<тип> <ID> <кол-во> [сек]" : "<type> <ID> <count> [sec]", "0 1 1", Developer, ChatCommandKind.Item);
            Add("itemQ", ru ? "Задаёт количество предметов задания по ID." : "Sets the quantity of a quest item by ID.",
                ru ? "<ID> <кол-во>" : "<ID> <count>", "1 1", Developer, ChatCommandKind.QuestItem);
            Add("nano", ru ? "Выдаёт Нано по ID без изменения уровня." : "Gives you a Nano by ID without changing your level.",
                ru ? "<ID Нано>" : "<Nano ID>", "4", Developer, ChatCommandKind.Nano);

            Add("user", ru ? "Переключает вид обычного игрока. В этом режиме скрытые NPC не видны." : "Toggles player view, which hides invisible NPCs.",
                "[on|off]", "on", GM);
            Add("followme", ru ? "Ближайший NPC начинает следовать за вами." : "Makes the nearest NPC follow you.", level: GM);
            Add("unfollowme", ru ? "Ближайший NPC перестаёт следовать за вами." : "Stops the nearest NPC from following you.", level: GM);
            Add("queryai", ru ? "Показывает скрипт NPC по ID или у ближайшего NPC." : "Shows the AI script of the given or nearest NPC.",
                "[NPC ID]", "42", GM);
            Add("changeai", ru ? "Меняет скрипт ближайшего NPC. none отключает его." : "Changes the nearest NPC's script. Use none to clear it.",
                ru ? "<скрипт> [режим]" : "<script> [mode]", "none when_loaded", GM);
            Add("reload", ru ? "Перезагружает все Lua-скрипты сервера." : "Reloads all server Lua scripts.", level: GM);
            Add("ban_a", ru ? "Блокирует аккаунт по ID на заданный срок." : "Bans an account by ID for the given duration.",
                ru ? "<ID аккаунта> <срок> [причина]" : "<account ID> <time> [reason]", "42 1h spam", GM);
            Add("ban_i", ru ? "Отключает игрока и блокирует его аккаунт." : "Disconnects a player and bans their account.",
                ru ? "<ID игрока> <срок> [причина]" : "<player ID> <time> [reason]", "42 15m spam", GM);
            Add("unban", ru ? "Снимает блокировку аккаунта по ID." : "Lifts a ban by account ID.",
                ru ? "<ID аккаунта>" : "<account ID>", "42", GM);
            GameplayUiController.AddGameplayCommands(commands, ru);
            GameplayUiController.AddAdministrationCommands(commands, ru);
            return commands;
        }
    }
}
