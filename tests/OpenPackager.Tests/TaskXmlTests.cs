using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using Xunit;

namespace OpenPackager.Tests;

public class TaskXmlTests
{
    private static string Xml(string triggers, string principal = "<UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel>", string settings = "", string actions = "<Exec><Command>C:\\Program Files\\Contoso\\Sync.exe</Command><Arguments>/quiet [a]</Arguments></Exec>", string uri = "<URI>\\Contoso\\Sync</URI>") => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Date>2026-01-05T10:00:00</Date><Author>CONTOSO\kim</Author>{uri}</RegistrationInfo>
          <Triggers>{triggers}</Triggers>
          <Principals><Principal id="Author">{principal}</Principal></Principals>
          <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>true</StopIfGoingOnBatteries><ExecutionTimeLimit>PT72H</ExecutionTimeLimit><Priority>7</Priority>{settings}</Settings>
          <Actions Context="Author">{actions}</Actions>
        </Task>
        """;
    private const string At = "<StartBoundary>2026-01-05T04:30:00</StartBoundary><Enabled>true</Enabled>";
    private const string Daily = $"<CalendarTrigger>{At}<ScheduleByDay><DaysInterval>2</DaysInterval></ScheduleByDay></CalendarTrigger>";

    [Fact]
    public void A_plain_task_is_taken_over_whole()
    {
        var (task, notes) = TaskXml.Parse(Xml(Daily), "file");
        Assert.Empty(notes);
        Assert.Equal(("Contoso\\Sync", @"C:\Program Files\Contoso\Sync.exe", @"/quiet [\[]a[\]]"), (task.Name, task.CustomCommand, task.Arguments));
        Assert.Equal((TaskTrigger.Daily, 2, "04:30", TaskAccount.System, true), (task.Trigger, task.Interval, task.StartTime, task.Account, task.HighestPrivileges));
        Assert.Equal("file", TaskXml.Parse(Xml(Daily, uri: ""), "file").Task.Name);
    }

    [Theory]
    [InlineData($"<CalendarTrigger>{At}<ScheduleByWeek><WeeksInterval>3</WeeksInterval><DaysOfWeek><Friday /><Monday /></DaysOfWeek></ScheduleByWeek></CalendarTrigger>", TaskTrigger.Weekly, 3, "MON,FRI", 0)]
    [InlineData($"<CalendarTrigger>{At}<ScheduleByMonth><DaysOfMonth><Day>15</Day></DaysOfMonth><Months><January /><February /><March /><April /><May /><June /><July /><August /><September /><October /><November /><December /></Months></ScheduleByMonth></CalendarTrigger>", TaskTrigger.Monthly, 1, "15", 0)]
    [InlineData($"<CalendarTrigger>{At}<ScheduleByMonth><DaysOfMonth><Day>Last</Day></DaysOfMonth><Months><January /></Months></ScheduleByMonth></CalendarTrigger>", TaskTrigger.Monthly, 1, "28", 2)]
    [InlineData($"<TimeTrigger><Repetition><Interval>PT15M</Interval></Repetition>{At}</TimeTrigger>", TaskTrigger.Minutes, 15, "MON", 0)]
    [InlineData($"<CalendarTrigger><Repetition><Interval>PT2H</Interval><Duration>P1D</Duration></Repetition>{At}<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>", TaskTrigger.Hourly, 2, "MON", 0)]
    [InlineData($"<CalendarTrigger><Repetition><Interval>PT1H</Interval><Duration>PT8H</Duration></Repetition>{At}<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>", TaskTrigger.Daily, 1, "MON", 1)]
    [InlineData($"<TimeTrigger>{At}</TimeTrigger>", TaskTrigger.Once, 1, "MON", 1)]
    [InlineData("<LogonTrigger><Enabled>true</Enabled></LogonTrigger>", TaskTrigger.AtLogon, 1, "MON", 0)]
    [InlineData("<BootTrigger><Delay>PT1M</Delay></BootTrigger>", TaskTrigger.AtStartup, 1, "MON", 1)]
    [InlineData("<IdleTrigger /><LogonTrigger /><BootTrigger />", TaskTrigger.AtLogon, 1, "MON", 2)]
    [InlineData("<EventTrigger><Subscription>x</Subscription></EventTrigger>", TaskTrigger.Daily, 1, "MON", 2)]
    public void Times_are_taken_over(string trigger, TaskTrigger kind, int interval, string days, int noted)
    {
        var (task, notes) = TaskXml.Parse(Xml(trigger), "file");
        Assert.Equal((kind, interval, days), (task.Trigger, task.Interval, task.Days));
        Assert.True(notes.Count == noted, string.Join('\n', notes));
    }

    [Fact]
    public void What_a_package_cannot_do_is_said()
    {
        var (task, notes) = TaskXml.Parse(Xml(Daily, "<UserId>CONTOSO\\kim</UserId><LogonType>Password</LogonType><RunLevel>LeastPrivilege</RunLevel>", "<WakeToRun>true</WakeToRun><Enabled>false</Enabled>",
            "<Exec><Command>\"a.exe\"</Command><WorkingDirectory>C:\\x</WorkingDirectory></Exec><Exec><Command>b.exe</Command></Exec>"), "file");
        Assert.Equal((TaskAccount.Custom, "CONTOSO\\kim", false, "a.exe"), (task.Account, task.UserName, task.HighestPrivileges, task.CustomCommand));
        Assert.Equal(["It started in the folder C:\\x.", "It also ran b.exe. Add another task for that.", "Enter the password of CONTOSO\\kim. The file does not have it.", "It was turned off. The package creates it turned on.", "It woke the computer."], notes);
        Assert.Equal(TaskAccount.InteractiveUser, TaskXml.Parse(Xml(Daily, "<UserId>S-1-5-21-1</UserId><LogonType>InteractiveToken</LogonType>"), "file").Task.Account);
        Assert.Throws<FormatException>(() => TaskXml.Parse(Xml(Daily, actions: "<ComHandler />"), "file"));
        foreach (var other in (string[])["", "hello", "<Project />"]) Assert.Throws<FormatException>(() => TaskXml.Parse(other, "file"));
    }

    [Fact]
    public void Every_encoding_is_read()
    {
        var file = Path.GetTempFileName();
        try
        {
            foreach (var encoding in (System.Text.Encoding[])[System.Text.Encoding.Unicode, new System.Text.UnicodeEncoding(false, false), new System.Text.UTF8Encoding(false), System.Text.Encoding.UTF8])
            {
                File.WriteAllText(file, Xml(Daily, uri: "<URI>\\Prüfung</URI>"), encoding);
                Assert.Equal("Prüfung", TaskXml.Load(file).Task.Name);
            }
        }
        finally { File.Delete(file); }
    }

    /// <summary>Windows keeps its own tasks in the format that it exports.</summary>
    [Fact]
    public void The_tasks_of_windows_itself_are_read()
    {
        var folder = Path.Combine(Environment.SystemDirectory, "Tasks");
        string[] files;
        try { files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : []; } catch (UnauthorizedAccessException) { files = []; }
        Assert.SkipWhen(files.Length == 0, "Needs Windows and administrator rights.");
        var read = new List<ImportedTask>();
        foreach (var file in files)
            try { read.Add(TaskXml.Load(file)); }
            catch (FormatException ex) when (ex.Message.StartsWith("This task does not start")) { }
        Assert.NotEmpty(read);
        Assert.All(read, r => Assert.True(r.Task.Name.Length > 0 && r.Task.CustomCommand.Length > 0 && TimeOnly.TryParseExact(r.Task.StartTime, "HH:mm", out _)));
        foreach (var r in read.Take(30)) TestContext.Current.TestOutputHelper?.WriteLine($"{r.Task.Name}: {r.Task.Trigger} {r.Task.Interval} {r.Task.StartTime} {r.Task.Account}; {string.Join(" ", r.Notes)}");
    }
}
