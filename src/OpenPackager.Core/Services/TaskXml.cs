using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <param name="Notes">What the file has that a package cannot set, in words for the user.</param>
public sealed record ImportedTask(ScheduledTaskItem Task, IReadOnlyList<string> Notes);

/// <summary>Reads the .xml files that Task Scheduler exports.</summary>
public static class TaskXml
{
    /// <summary>Reads a file. The program is put in <see cref="ScheduledTaskItem.CustomCommand"/>, as it was on the computer it came from.</summary>
    /// <exception cref="FormatException">It is not a task, or one that does not start a program.</exception>
    public static ImportedTask Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        // Tools that save the export themselves often write another encoding than the first line says, so the file decides.
        var encoding = bytes is [0xFF, 0xFE, ..] ? Encoding.Unicode : bytes is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode : bytes is [_, 0, ..] ? Encoding.Unicode : Encoding.UTF8;
        return Parse(encoding.GetString(bytes), Path.GetFileNameWithoutExtension(path));
    }

    /// <param name="name">Used when the file does not say what the task is called.</param>
    public static ImportedTask Parse(string xml, string name)
    {
        XElement root;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.Trim('\uFEFF', ' ', '\r', '\n', '\t', '\0')), new() { DtdProcessing = DtdProcessing.Prohibit });
            root = XDocument.Load(reader).Root!;
        }
        catch (XmlException ex) { throw new FormatException("This is not a task that Task Scheduler exported. " + ex.Message, ex); }
        if (root.Name.LocalName != "Task") throw new FormatException("This is not a task that Task Scheduler exported.");

        var notes = new List<string>();
        var task = new ScheduledTaskItem { Name = Value(root, "RegistrationInfo", "URI").Trim('\\') is { Length: > 0 } uri ? uri : name };
        ReadAction(root, task, notes);
        ReadTriggers(root, task, notes);
        ReadAccount(root, task, notes);
        ReadSettings(root, notes);
        return new(task, notes);
    }

    private static XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
    private static string Value(XElement? parent, params string[] names) => names.Aggregate(parent, Child)?.Value.Trim() ?? "";
    private static bool Is(XElement? parent, string name, bool usual) => Value(parent, name).ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => usual };
    private static int Number(XElement? parent, string name) => int.TryParse(Value(parent, name), CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 1;
    /// <summary>Setup would take text between square brackets for a property.</summary>
    private static string Literal(string text) => string.Concat(text.Select(c => c is '[' or ']' ? $"[\\{c}]" : c.ToString()));

    private static TimeSpan? Duration(string text)
    {
        if (text.Length == 0) return null;
        try { return XmlConvert.ToTimeSpan(text); } catch (Exception ex) when (ex is FormatException or OverflowException) { return null; }
    }
    private static string Words(TimeSpan time)
    {
        var (n, unit) = time.TotalMinutes % 1440 == 0 ? (time.TotalDays, "day") : time.TotalMinutes % 60 == 0 ? (time.TotalHours, "hour") : time.TotalSeconds % 60 == 0 ? (time.TotalMinutes, "minute") : (time.TotalSeconds, "second");
        return n == 1 ? unit : string.Create(CultureInfo.InvariantCulture, $"{n:0.##} {unit}s");
    }

    private static string Length(TimeSpan time) => Words(time) is var words && char.IsDigit(words[0]) ? words : "1 " + words;

    // ---- What it runs ----

    private static void ReadAction(XElement root, ScheduledTaskItem task, List<string> notes)
    {
        var actions = Child(root, "Actions")?.Elements().ToList() ?? [];
        var run = actions.FirstOrDefault(a => a.Name.LocalName == "Exec" && Value(a, "Command").Length > 0) ?? throw new FormatException("This task does not start a program, so a package cannot create it.");
        (task.CustomCommand, task.Arguments) = (Literal(Value(run, "Command").Trim('"')), Literal(Value(run, "Arguments")));
        if (Value(run, "WorkingDirectory") is { Length: > 0 } folder) notes.Add($"It started in the folder {folder}.");
        foreach (var other in actions.Where(a => a != run))
            notes.Add(other.Name.LocalName == "Exec" ? $"It also ran {Value(other, "Command")} {Value(other, "Arguments")}".TrimEnd() + ". Add another task for that." : "It also did something other than start a program.");
    }

    // ---- When ----

    private static void ReadTriggers(XElement root, ScheduledTaskItem task, List<string> notes)
    {
        var triggers = Child(root, "Triggers")?.Elements().ToList() ?? [];
        var found = false;
        foreach (var trigger in triggers)
        {
            if (!Is(trigger, "Enabled", true)) { notes.Add($"It also had a time that was turned off: {Describe(trigger)}."); continue; }
            if (found) { notes.Add($"It also ran {Describe(trigger)}. Add another task for that."); continue; }
            var details = new List<string>();
            if (Apply(trigger, task, details)) { found = true; notes.AddRange(details); }
            else notes.Add($"It ran {Describe(trigger)}.");
        }
        if (!found) notes.Add("Choose when it runs. It is set to every day at 09:00 for now.");
    }

    private static readonly string[] days = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    private static string Describe(XElement trigger) => trigger.Name.LocalName switch
    {
        "LogonTrigger" => "when somebody signs in", "BootTrigger" => "when the computer starts", "IdleTrigger" => "when the computer is idle", "EventTrigger" => "when something is written to the event log",
        "RegistrationTrigger" => "as soon as the task is created", "SessionStateChangeTrigger" => "when somebody locks, unlocks or connects to the computer", "TimeTrigger" => "at a set time" + At(trigger),
        "CalendarTrigger" when Child(trigger, "ScheduleByDay") is not null => "every so many days" + At(trigger), "CalendarTrigger" when Child(trigger, "ScheduleByWeek") is not null => "on days of the week" + At(trigger),
        "CalendarTrigger" when Child(trigger, "ScheduleByMonth") is not null => "on days of the month" + At(trigger), "CalendarTrigger" => "on a weekday of the month, such as the first Monday" + At(trigger), _ => "at a moment that OpenPackager does not know"
    };
    private static string At(XElement trigger) => Start(trigger) is { } start ? start.ToString(" (HH:mm)", CultureInfo.InvariantCulture) : "";

    /// <summary>The start in local time. A time with a zone is converted, as Windows does.</summary>
    private static DateTime? Start(XElement trigger) => DateTime.TryParse(Value(trigger, "StartBoundary"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ? start : null;

    private static bool Apply(XElement trigger, ScheduledTaskItem task, List<string> notes)
    {
        var start = Start(trigger);
        var (repeat, during) = (Duration(Value(trigger, "Repetition", "Interval")), Duration(Value(trigger, "Repetition", "Duration")));
        if (repeat <= TimeSpan.Zero) repeat = null;
        // Ends when the next day begins, or never.
        var allDay = during is null || during >= TimeSpan.FromDays(1);
        switch (trigger.Name.LocalName)
        {
            case "LogonTrigger":
                task.Trigger = TaskTrigger.AtLogon;
                if (Value(trigger, "UserId").Length > 0) notes.Add("It only ran when one person signs in. Now it runs for everybody.");
                break;
            case "BootTrigger": task.Trigger = TaskTrigger.AtStartup; break;
            case "TimeTrigger":
                if (repeat is { } time && allDay && Every(time, task)) repeat = null;
                else { task.Trigger = TaskTrigger.Once; notes.Add(start is { } day ? string.Create(CultureInfo.InvariantCulture, $"It ran once, on {day:d MMMM yyyy}. Now it runs on the day of the installation.") : "It ran once. Now it runs on the day of the installation."); }
                break;
            case "CalendarTrigger" when Child(trigger, "ScheduleByDay") is { } daily:
                (task.Trigger, task.Interval) = (TaskTrigger.Daily, Number(daily, "DaysInterval"));
                if (task.Interval == 1 && repeat is { } often && allDay && Every(often, task)) repeat = null;
                break;
            case "CalendarTrigger" when Child(trigger, "ScheduleByWeek") is { } weekly:
                (task.Trigger, task.Interval) = (TaskTrigger.Weekly, Number(weekly, "WeeksInterval"));
                var chosen = Child(weekly, "DaysOfWeek")?.Elements().Select(e => e.Name.LocalName).ToHashSet() ?? [];
                if (chosen.Count == 0) chosen.Add((start?.DayOfWeek ?? DayOfWeek.Monday).ToString());
                task.Days = string.Join(',', days.Where(chosen.Contains).Select(d => d[..3].ToUpperInvariant()));
                break;
            case "CalendarTrigger" when Child(trigger, "ScheduleByMonth") is { } monthly:
                (task.Trigger, task.Interval) = (TaskTrigger.Monthly, 1);
                var dates = Child(monthly, "DaysOfMonth")?.Elements().Select(e => e.Value.Trim()).ToList() ?? [];
                var date = dates.FirstOrDefault(d => int.TryParse(d, out _));
                task.Days = date ?? (dates.Count > 0 ? "28" : (start?.Day ?? 1).ToString(CultureInfo.InvariantCulture));
                if (date is null && dates.Count > 0) notes.Add("It ran on the last day of the month. Now it runs on day 28.");
                else if (dates.Count > 1) notes.Add($"It ran on several days of the month: {string.Join(", ", dates.Select(d => d == "Last" ? "the last" : d))}. Now it runs on day {date} only.");
                if (Child(monthly, "Months")?.Elements().Select(e => e.Name.LocalName).ToList() is { Count: > 0 and < 12 } months) notes.Add($"It only ran in {string.Join(", ", months)}. Now it runs every month.");
                break;
            default: return false;
        }
        if (start is { } at) task.StartTime = at.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (repeat is { } again) notes.Add($"It ran again every {Words(again)}" + (during is { } total ? $" for {Length(total)}." : "."));
        if (Duration(Value(trigger, "Delay")) is { } delay && delay > TimeSpan.Zero) notes.Add($"It waited {Length(delay)} before it started.");
        if (Duration(Value(trigger, "RandomDelay")) is { } random && random > TimeSpan.Zero) notes.Add($"It started up to {Length(random)} later, at random.");
        if (Value(trigger, "EndBoundary") is { Length: >= 10 } end) notes.Add($"It stopped running after {end[..10]}.");
        return true;
    }

    private static bool Every(TimeSpan time, ScheduledTaskItem task)
    {
        if (time.TotalMinutes % 1 != 0) return false;
        var minutes = (int)time.TotalMinutes;
        (TaskTrigger, int)? found = minutes % 1440 == 0 ? (TaskTrigger.Daily, minutes / 1440) : minutes % 60 == 0 && minutes < 1440 ? (TaskTrigger.Hourly, minutes / 60) : minutes < 1440 ? (TaskTrigger.Minutes, minutes) : null;
        if (found is not { } f) return false;
        (task.Trigger, task.Interval) = f;
        return true;
    }

    // ---- As whom, and the rest ----

    private static void ReadAccount(XElement root, ScheduledTaskItem task, List<string> notes)
    {
        var who = Child(Child(root, "Principals"), "Principal");
        var (user, group) = (Value(who, "UserId"), Value(who, "GroupId"));
        task.HighestPrivileges = Value(who, "RunLevel") == "HighestAvailable";
        var known = user.ToUpperInvariant().Split('\\')[^1] switch
        {
            "S-1-5-18" or "SYSTEM" or "LOCALSYSTEM" => TaskAccount.System, "S-1-5-19" or "LOCAL SERVICE" or "LOCALSERVICE" => TaskAccount.LocalService,
            "S-1-5-20" or "NETWORK SERVICE" or "NETWORKSERVICE" => (TaskAccount?)TaskAccount.NetworkService, _ => null
        };
        if (known is { } account) { task.Account = account; return; }
        if (group.Length > 0 || Value(who, "LogonType") is not ("Password" or "S4U"))
        {
            task.Account = TaskAccount.InteractiveUser;
            notes.Add(group.Length > 0 ? "It ran as whoever is signed in. Now it runs as the person who installs." : "It ran as one person. Now it runs as the person who installs.");
            return;
        }
        (task.Account, task.UserName) = (TaskAccount.Custom, user.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) ? "" : Literal(user));
        notes.Add(task.UserName.Length == 0 ? "Enter the account it runs as, and its password. The file does not have them." : $"Enter the password of {user}. The file does not have it.");
    }

    /// <summary>A package leaves these as Windows sets them for a new task, so only what differs from that is worth telling.</summary>
    private static void ReadSettings(XElement root, List<string> notes)
    {
        var settings = Child(root, "Settings");
        void Note(bool different, string text) { if (different) notes.Add(text); }
        Note(!Is(settings, "Enabled", true), "It was turned off. The package creates it turned on.");
        Note(!Is(settings, "DisallowStartIfOnBatteries", true), "It also started on battery power.");
        Note(Is(settings, "DisallowStartIfOnBatteries", true) && !Is(settings, "StopIfGoingOnBatteries", true), "It kept running when the computer switched to battery power.");
        Note(Is(settings, "StartWhenAvailable", false), "It ran as soon as possible after a missed start.");
        Note(Is(settings, "WakeToRun", false), "It woke the computer.");
        Note(Is(settings, "RunOnlyIfNetworkAvailable", false), "It only ran with a network connection.");
        Note(Is(settings, "RunOnlyIfIdle", false), "It only ran when the computer was idle.");
        Note(Is(settings, "Hidden", false), "It was hidden in Task Scheduler.");
        if (Duration(Value(settings, "RestartOnFailure", "Interval")) is { } restart) notes.Add($"It tried again every {Words(restart)} after a failure.");
        if (Duration(Value(settings, "ExecutionTimeLimit")) is { } limit && limit != TimeSpan.FromDays(3)) notes.Add(limit == TimeSpan.Zero ? "It could run for as long as it needed. Windows now stops it after 3 days." : $"Windows stopped it after {Length(limit)}. Now that is 3 days.");
        Note(Value(settings, "MultipleInstancesPolicy") is not ("" or "IgnoreNew"), "It could start again while it was still running.");
    }
}
