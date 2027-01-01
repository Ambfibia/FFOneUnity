using System;
using System.Collections.Generic;
using FFOne.Content;

namespace FFOne.UI
{
    internal enum ChatCommandKind
    {
        Server, CashMall, Admin, Location, Taros, FusionMatter, Health, Warp, Item, Nano,
        WeaponBattery, NanoBattery, Speed, Jump, GoTo, QuestItem, Flight, Wind, Diagnostics, Gameplay, Administration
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
            Example = example.Length == 0 ? name : example.WithPrefix(name + " ");
            Kind = kind;
            MaxUserLevel = maxUserLevel;
        }

        internal string Usage(char prefix) => Arguments.Length == 0 ? prefix + Name : Arguments.WithPrefix(prefix + Name + " ");
        internal bool Available(char prefix, int level) =>
            (prefix == '/' || prefix == '!' && Kind == ChatCommandKind.Server) && level <= MaxUserLevel;
    }

    // Only FreeChat accepts the legacy ! prefix. Operator actions use dedicated 0104 requests.
    internal static class ChatCommandCatalog
    {
        internal const int Developer = 50;
        internal static bool HasAdminAccess(int? level) => level is >= 0 and <= Developer;
        const int GM = 30;
        static List<ChatCommand> english, russian;

        internal static IReadOnlyList<ChatCommand> For(string language) =>
            language == "ru" ? russian ??= Build(true) : english ??= Build(false);

        internal static void RefreshTranslations()
        {
            english = russian = null;
        }

        internal static ChatCommand HintFor(ChatCommand command, string language, int level) =>
            command.Name == "perms" && level >= 99
                ? new ChatCommand("perms", "<ID>", LocalizationCatalog.Lookup("ui.command.perms.player", language),
                    ".", ChatCommandKind.Server, int.MaxValue)
                : command;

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
            string Text(string key) => LocalizationCatalog.Lookup(key, ru ? "ru" : "en");
            void Add(string names, string description, string arguments = "", string example = "",
                int level = int.MaxValue, ChatCommandKind kind = ChatCommandKind.Server)
            {
                foreach (string name in names.Split(' '))
                    commands.Add(new ChatCommand(name, arguments, description, example, kind, level));
            }

            Add("help", Text("ui.command.help.description"));
            Add("ping", Text("ui.command.ping.description"));
            Add("about", Text("ui.command.about.description"));
            Add("cashmall", Text("ui.command.cashmall.description"), kind: ChatCommandKind.CashMall);
            Add("redeem", Text("ui.command.redeem.description"),
                Text("ui.command.redeem.arguments"), "YOURCODE");
            Add("refresh", Text("ui.command.refresh.description"));
            Add("registerall", Text("ui.command.registerall.description"));
            Add("unregisterall", Text("ui.command.unregisterall.description"));
            Add("perms", Text("ui.command.perms.description"),
                Text("ui.command.perms.arguments"), ".");

            Add("level levelx", Text("ui.command.level.description"),
                "<1-36>", "10", Developer);
            Add("whois", Text("ui.command.whois.description"), level: Developer);
            Add("startquest", Text("ui.command.startquest.description"),
                Text("ui.command.startquest.arguments"), "3", Developer);
            Add("deletequest", Text("ui.command.deletequest.description"),
                Text("ui.command.deletequest.arguments"), "1", Developer);
            Add("admin", Text("ui.command.admin.description"), level: Developer, kind: ChatCommandKind.Admin);
            Add("wind", ru ? "Задать силу ветра на одну минуту" : "Set wind strength for one minute",
                "<0-10>", "6", Developer, ChatCommandKind.Wind);
            Add("timescale", ru ? "Игровых минут за реальную секунду" : "Game minutes per real second",
                ru ? "<минуты>" : "<minutes>", "0.2", Developer);
            Add("viewloc viweloc", Text("ui.command.viewloc.description"),
                Text("ui.command.viewloc.arguments"), "npc on", Developer, ChatCommandKind.Location);
            Add("rule", Text("ui.command.rule.description"),
                "<1|2>", "1", Developer, ChatCommandKind.Diagnostics);
            Add("viewid", Text("ui.command.viewid.description"),
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("viewcol", Text("ui.command.viewcol.description"),
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("viewnetinfo", Text("ui.command.viewnetinfo.description"),
                "[history]", "history", Developer, ChatCommandKind.Diagnostics);
            Add("tasklog", Text("ui.command.tasklog.description"),
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("qinven", Text("ui.command.qinven.description"),
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("hideui", Text("ui.command.hideui.description"),
                level: Developer, kind: ChatCommandKind.Diagnostics);
            Add("fly", Text("ui.command.fly.description"),
                "[on|off]", "on", Developer, ChatCommandKind.Flight);
            Add("speed", Text("ui.command.speed.description"),
                "<0-16000>", "900", Developer, ChatCommandKind.Speed);
            Add("jump", Text("ui.command.jump.description"),
                "<0-16000>", "750", Developer, ChatCommandKind.Jump);
            Add("batteryW", Text("ui.command.batteryw.description"),
                Text("ui.command.batteryw.arguments"), "100", Developer, ChatCommandKind.WeaponBattery);
            Add("batteryN", Text("ui.command.batteryn.description"),
                Text("ui.command.batteryn.arguments"), "100", Developer, ChatCommandKind.NanoBattery);
            Add("taro taros", Text("ui.command.taro.description"),
                Text("ui.command.taro.arguments"), "1000", Developer, ChatCommandKind.Taros);
            Add("fm fusionmatter", Text("ui.command.fm.description"),
                Text("ui.command.fm.arguments"), "500", Developer, ChatCommandKind.FusionMatter);
            Add("hp health", Text("ui.command.hp.description"),
                "<HP>", "100", Developer, ChatCommandKind.Health);
            Add("warp", Text("ui.command.warp.description"),
                "<X> <Y>", "5 4", Developer, ChatCommandKind.Warp);
            Add("goto", Text("ui.command.goto.description"),
                "<X> <Y> [Z]", "648846 194661 -5667", Developer, ChatCommandKind.GoTo);
            Add("item itemN", Text("ui.command.item.description"),
                Text("ui.command.item.arguments"), "0 1 1", Developer, ChatCommandKind.Item);
            Add("itemQ", Text("ui.command.itemq.description"),
                Text("ui.command.itemq.arguments"), "1 1", Developer, ChatCommandKind.QuestItem);
            Add("nano", Text("ui.command.nano.description"),
                Text("ui.command.nano.arguments"), "4", Developer, ChatCommandKind.Nano);

            Add("user", Text("ui.command.user.description"),
                "[on|off]", "on", GM);
            Add("followme", Text("ui.command.followme.description"), level: GM);
            Add("unfollowme", Text("ui.command.unfollowme.description"), level: GM);
            Add("queryai", Text("ui.command.queryai.description"),
                "[NPC ID]", "42", GM);
            Add("changeai", Text("ui.command.changeai.description"),
                Text("ui.command.changeai.arguments"), "none when_loaded", GM);
            Add("reload", Text("ui.command.reload.description"), level: GM);
            Add("ban_a", Text("ui.command.ban_a.description"),
                Text("ui.command.ban_a.arguments"), "42 1h spam", GM);
            Add("ban_i", Text("ui.command.ban_i.description"),
                Text("ui.command.ban_i.arguments"), "42 15m spam", GM);
            Add("unban", Text("ui.command.unban.description"),
                Text("ui.command.unban.arguments"), "42", GM);
            GameplayUiController.AddGameplayCommands(commands, ru);
            GameplayUiController.AddAdministrationCommands(commands, ru);
            return commands;
        }
    }
}
