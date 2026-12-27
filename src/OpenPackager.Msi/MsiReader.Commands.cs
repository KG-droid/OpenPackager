using System.Text.RegularExpressions;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

// Firewall rules and scheduled tasks that a package, ours included, adds with the tools of Windows. A command counts only when
// every part of it is understood. Anything else stays a custom action.
public static partial class MsiReader
{
    private const string Tool = @"^\s*""?(?:\[\w+\]\\?(?:System32\\)?)?";
    [GeneratedRegex(Tool + @"netsh(?:\.exe)?""?\s+advfirewall\s+firewall\s+(?<verb>add|delete)\s+rule\s+(?<rest>.*?)\s*$", RegexOptions.IgnoreCase)] private static partial Regex RuleCommand();
    [GeneratedRegex(@"\G\s*(?<name>[a-z]+)=(?:""(?<value>[^""]*)""|(?<value>[^\s""]+))(?=\s|$)", RegexOptions.IgnoreCase)] private static partial Regex RulePart();
    [GeneratedRegex(Tool + @"schtasks(?:\.exe)?""?\s+(?<rest>/.*?)\s*$", RegexOptions.IgnoreCase)] private static partial Regex TaskCommand();
    [GeneratedRegex(@"\G\s*/(?<name>[a-z]+)(?:\s+(?:""(?<value>(?:\\""|[^""])*)""|(?<value>[^\s/""]\S*)))?(?=\s|$)", RegexOptions.IgnoreCase)] private static partial Regex TaskPart();
    // What only says when: at installation, and not whether.
    [GeneratedRegex(@"^\s*(?:(?:NOT|AND|OR|\(|\)|Installed|REINSTALL|\$[\w.]+\s*=\s*3|REMOVE\s*(?:<>|~=|=|~<>)\s*""ALL"")\s*)*$", RegexOptions.IgnoreCase)] private static partial Regex PlainCondition();
    [GeneratedRegex(@"\[\\(.)\]")] private static partial Regex Escaped();
    [GeneratedRegex(@"^""(?<program>[^""]+)""\s*(?<rest>.*)$|^(?<program>[^\s""]+)(?:\s+(?<rest>.*))?$", RegexOptions.Singleline)] private static partial Regex Run();

    private static Dictionary<string, string>? Parts(Regex part, string text)
    {
        var (found, at) = (new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), 0);
        while (at < text.Length)
        {
            if (part.Match(text, at) is not { Success: true, Length: > 0 } match || !found.TryAdd(match.Groups["name"].Value, match.Groups["value"].Value)) return null;
            at = match.Index + match.Length;
        }
        return found;
    }

    private static void ReadCommands(MsiDatabase database, PackageProject project)
    {
        var commands = project.CustomActions.Where(a => a is { Kind: CustomActionKind.RunCommand, Sequence: CustomActionSequence.Execute }).ToList();
        var rows = new Lazy<Dictionary<string, List<ImportedRow>>>(() => ((string[])["CustomAction", "InstallExecuteSequence"]).SelectMany(t => database.ReadTable(t).Select(r => (Name: r.Text("Action"), Row: Copy(t, r))))
            .GroupBy(r => r.Name).ToDictionary(g => g.Key, g => g.Select(r => r.Row).ToList()));
        foreach (var action in commands.Where(a => a.Timing != CustomActionTiming.Rollback && PlainCondition().IsMatch(a.Condition)))
        {
            if (Read(action) is not { } item) continue;
            // Our own rules and tasks come with commands that take them away again.
            var own = commands.Where(a => a == action || (action.Name.StartsWith("fw_", StringComparison.Ordinal) || action.Name.StartsWith("task_", StringComparison.Ordinal)) && a.Name.StartsWith(action.Name, StringComparison.Ordinal) && a.Name[action.Name.Length..] is "_old" or "_undo" or "_rm" or "_rm_back").ToList();
            if (own.Count > 1) item.Id = action.Name[(action.Name.IndexOf('_') + 1)..];
            With(item, own.SelectMany(a => rows.Value[a.Name]));
            if (item is FirewallRuleItem rule) project.FirewallRules.Add(rule); else project.ScheduledTasks.Add((ScheduledTaskItem)item);
            foreach (var a in own) project.CustomActions.Remove(a);
        }

        PackageItem? Read(CustomActionItem action)
        {
            if (RuleCommand().Match(action.Target) is { Success: true } rule && rule.Groups["verb"].Value.Equals("add", StringComparison.OrdinalIgnoreCase) && Parts(RulePart(), rule.Groups["rest"].Value) is { } r) return ReadRule(project, action.Name, r, Undone);
            return TaskCommand().Match(action.Target) is { Success: true } task && Parts(TaskPart(), task.Groups["rest"].Value) is { } t && t.Remove("create") ? ReadTask(project, action.Name, t, Undone) : null;
        }
        // Whether the package also takes away what has this name.
        bool Undone(string name) => commands.Any(a => a.Timing != CustomActionTiming.Rollback && (RuleCommand().Match(a.Target) is { Success: true } rule
            ? rule.Groups["verb"].Value.Equals("delete", StringComparison.OrdinalIgnoreCase) && !a.Name.EndsWith("_old", StringComparison.Ordinal) && Parts(RulePart(), rule.Groups["rest"].Value)?.GetValueOrDefault("name") == name
            : TaskCommand().Match(a.Target) is { Success: true } task && Parts(TaskPart(), task.Groups["rest"].Value) is { } t && t.ContainsKey("delete") && t.GetValueOrDefault("tn") == name));
    }

    private static FirewallRuleItem? ReadRule(PackageProject project, string id, Dictionary<string, string> parts, Func<string, bool> undone)
    {
        string Take(string name, string otherwise = "") => parts.Remove(name, out var value) ? value : otherwise;
        var (name, direction, action, protocol, profile) = (Take("name"), Take("dir").ToLowerInvariant(), Take("action").ToLowerInvariant(), Take("protocol", "any").ToLowerInvariant(), Take("profile", "any").ToLowerInvariant());
        if (name.Length == 0 || direction is not ("in" or "out") || action is not ("allow" or "block") || protocol is not ("any" or "tcp" or "udp") || Take("enable", "yes") != "yes") return null;
        var program = Take("program");
        var found = program.Length > 0 ? FindProgram(project, program) : null;
        if (program.Length > 0 && found is not { After: "" }) return null;
        var (ports, addresses, profiles) = (Take(direction == "in" ? "localport" : "remoteport"), Take("remoteip"), profile.Split(','));
        if (parts.Count > 0 || FirewallPorts.Normalize(ports == "any" ? "" : ports) is null || profiles.Any(p => p is not ("any" or "domain" or "private" or "public"))) return null;
        bool On(string which) => profiles.Contains("any") || profiles.Contains(which);
        return new()
        {
            Id = id, Name = Escaped().Replace(name, "$1"), FileId = found?.File ?? "", FeatureId = project.Files.FirstOrDefault(f => f.Id == found?.File)?.FeatureId ?? "", Direction = direction == "in" ? FirewallDirection.Inbound : FirewallDirection.Outbound,
            Action = action == "allow" ? FirewallAction.Allow : FirewallAction.Block, Protocol = protocol switch { "tcp" => FirewallProtocol.Tcp, "udp" => FirewallProtocol.Udp, _ => FirewallProtocol.Any },
            Ports = ports == "any" ? "" : ports, RemoteAddresses = addresses == "any" ? "" : addresses, OnDomain = On("domain"), OnPrivate = On("private"), OnPublic = On("public"), RemoveOnUninstall = undone(name)
        };
    }

    private static ScheduledTaskItem? ReadTask(PackageProject project, string id, Dictionary<string, string> parts, Func<string, bool> undone)
    {
        string Take(string name, string otherwise = "") => parts.Remove(name, out var value) ? value : otherwise;
        parts.Remove("f");
        var (name, run, schedule, every, days, start) = (Take("tn"), Take("tr").Replace("\\\"", "\""), Take("sc").ToUpperInvariant(), Take("mo", "1"), Take("d"), Take("st"));
        var (account, password, level, interactive) = (Take("ru"), Take("rp"), Take("rl", "LIMITED").ToUpperInvariant(), parts.Remove("it"));
        TaskTrigger? trigger = schedule switch
        {
            "DAILY" => TaskTrigger.Daily, "WEEKLY" => TaskTrigger.Weekly, "MONTHLY" => TaskTrigger.Monthly, "HOURLY" => TaskTrigger.Hourly, "MINUTE" => TaskTrigger.Minutes, "ONLOGON" => TaskTrigger.AtLogon, "ONSTART" => TaskTrigger.AtStartup, "ONCE" => TaskTrigger.Once, _ => null
        };
        // Without an account or a time, the result depends on who installs and when.
        if (parts.Count > 0 || name.Length == 0 || trigger is null || account.Length == 0 || !int.TryParse(every, out var interval) || level is not ("LIMITED" or "HIGHEST") || trigger is not (TaskTrigger.AtLogon or TaskTrigger.AtStartup) && start.Length == 0) return null;
        var kind = account.ToUpperInvariant() switch
        {
            "SYSTEM" or "NT AUTHORITY\\SYSTEM" => TaskAccount.System, "NT AUTHORITY\\LOCALSERVICE" => TaskAccount.LocalService, "NT AUTHORITY\\NETWORKSERVICE" => TaskAccount.NetworkService,
            "[LOGONUSER]" when interactive && password.Length == 0 => TaskAccount.InteractiveUser, _ => TaskAccount.Custom
        };
        if (interactive && kind != TaskAccount.InteractiveUser) return null;
        var item = new ScheduledTaskItem
        {
            Id = id, Name = name, Trigger = trigger.Value, Interval = interval, Account = kind, UserName = kind == TaskAccount.Custom ? account : "", Password = password, HighestPrivileges = level == "HIGHEST", RemoveOnUninstall = undone(name)
        };
        if (start.Length > 0) item.StartTime = start;
        if (days.Length > 0) item.Days = days;
        if (FindProgram(project, run) is { } program) (item.FileId, item.Arguments, item.FeatureId) = (program.File, program.After, project.Files.First(f => f.Id == program.File).FeatureId);
        else if (Run().Match(run) is { Success: true } other) (item.CustomCommand, item.Arguments) = (other.Groups["program"].Value, other.Groups["rest"].Value);
        else return null;
        return item;
    }
}
