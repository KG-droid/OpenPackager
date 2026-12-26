using System.Text;
using System.Text.RegularExpressions;

namespace OpenPackager.Core.Services;

public enum InstallOutcome { Unknown, Succeeded, Failed, Cancelled }

/// <summary>One action of the installation.</summary>
/// <param name="Line">Where it starts in the log, counted from 1.</param>
/// <param name="Result">1 succeeded, 2 cancelled, 3 failed, 0 not run, null when the log does not say.</param>
public sealed record LogStep(string Name, int Line, int EndLine, TimeSpan? Duration, int? Result)
{
    public bool Failed => Result == 3;
}

/// <summary>What a code means and what to do about it, in plain words.</summary>
public sealed record LogExplanation(string Code, string Meaning, string Advice);

/// <summary>Reads a Windows Installer log, or the output of an MSIX installation, and finds what went wrong.</summary>
public sealed partial class InstallLog
{
    public string Text { get; private init; } = "";
    public InstallOutcome Outcome { get; private set; }
    public string Product { get; private set; } = "";
    public string Version { get; private set; } = "";
    /// <summary>The code setup ended with, such as 0, 1603 or 3010.</summary>
    public int? ExitCode { get; private set; }
    public IReadOnlyList<LogStep> Steps { get; private set; } = [];
    /// <summary>The action that failed first. Everything after it is Windows undoing the installation.</summary>
    public LogStep? FailedStep { get; private set; }
    /// <summary>The message Windows Installer gave for the failure, in the language of the log.</summary>
    public string Message { get; private set; } = "";
    /// <summary>The line to look at first, counted from 1, or 0.</summary>
    public int KeyLine { get; private set; }
    public IReadOnlyList<LogExplanation> Explanations { get; private set; } = [];
    public bool NeedsRestart { get; private set; }

    /// <summary>The result in one sentence.</summary>
    public string Summary
    {
        get
        {
            var name = (Product + " " + Version).Trim() is { Length: > 0 } product ? product : "The package";
            return Outcome switch
            {
                InstallOutcome.Succeeded => $"{name} finished without errors{(NeedsRestart ? ", but Windows needs to restart" : "")}.",
                InstallOutcome.Cancelled => $"{name} was cancelled.",
                InstallOutcome.Failed when FailedStep is not null => $"{name} failed at step {FailedStep.Name}.",
                InstallOutcome.Failed => $"{name} failed.",
                _ => "The log does not say how the installation ended."
            };
        }
    }

    public static InstallLog Load(string path, int? exitCode = null)
    {
        // Setup may still be writing to it.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[Math.Min(stream.Length, 200_000_000)];
        var read = stream.ReadAtLeast(bytes, bytes.Length, false);
        return Parse(Decode(bytes.AsSpan(0, read)), exitCode);
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.Length > 3 && bytes[1] == 0 && bytes[3] == 0) return Encoding.Unicode.GetString(bytes);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    public static InstallLog Parse(string text, int? exitCode = null)
    {
        var log = new InstallLog { Text = text, ExitCode = exitCode };
        log.Read(text.Split('\n'));
        return log;
    }

    // The sentences are in the language of Windows, so these go by what is the same in all of them.
    // "Action ended 10:21:30: InstallFiles. Return value 1."
    [GeneratedRegex(@"^\D{0,80}(\d{1,2})[:.](\d\d)[:.](\d\d): ([\w.{}\-]+)\.(?:[^\d]*(\d)\.)?\s*$")] private static partial Regex Action();
    [GeneratedRegex(@"MainEngineThread is returning (\d+)")] private static partial Regex Returning();
    [GeneratedRegex(@"^Property\([SCN]\): (ProductName|ProductVersion) = (.*)$")] private static partial Regex Property();
    [GeneratedRegex(@"Note: 1: (\d{4,5}) ")] private static partial Regex Note();
    [GeneratedRegex(@" -- (\D{0,30}\b(\d{4,5})\..*)$")] private static partial Regex ProductMessage();
    [GeneratedRegex(@"^[A-Za-zÀ-ÿ]{3,12} (\d{4,5})\. ?\S")] private static partial Regex PlainMessage();
    [GeneratedRegex(@"CustomAction (\S+) returned actual error code (-?\d+)")] private static partial Regex CustomAction();
    [GeneratedRegex(@"\b0x(8[0-9A-Fa-f]{7})\b")] private static partial Regex HResult();

    private void Read(string[] lines)
    {
        var steps = new List<LogStep>();
        var open = new Dictionary<string, (int Line, TimeSpan Time)>();
        var engineCodes = new List<int>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length is 0 or > 4000) continue;
            if (char.IsLetter(line[0]) && line.Length < 220 && Action().Match(line) is { Success: true } action)
            {
                var time = new TimeSpan(int.Parse(action.Groups[1].Value), int.Parse(action.Groups[2].Value), int.Parse(action.Groups[3].Value));
                var name = action.Groups[4].Value;
                if (!action.Groups[5].Success) { open[name] = (i + 1, time); continue; }
                var start = open.Remove(name, out var begun) ? begun : (Line: i + 1, Time: time);
                var duration = time - start.Time;
                steps.Add(new(name, start.Line, i + 1, duration < TimeSpan.Zero ? duration + TimeSpan.FromDays(1) : duration, int.Parse(action.Groups[5].Value)));
            }
            else if (Returning().Match(line) is { Success: true } returning) engineCodes.Add(int.Parse(returning.Groups[1].Value));
            else if (line.StartsWith("Property(", StringComparison.Ordinal) && Property().Match(line) is { Success: true } property)
            {
                if (property.Groups[1].Value == "ProductName") Product = property.Groups[2].Value.Trim(); else Version = property.Groups[2].Value.Trim();
            }
        }
        steps.AddRange(open.Select(o => new LogStep(o.Key, o.Value.Line, lines.Length, null, null)));
        Steps = [.. steps.OrderBy(s => s.Line)];
        // INSTALL and ExecuteAction contain the others, so they fail because one of those did.
        FailedStep = steps.Where(s => s.Failed).OrderBy(s => s.EndLine).ThenByDescending(s => s.Line).FirstOrDefault();
        ExitCode ??= engineCodes.Count > 0 ? engineCodes[^1] : null;

        var hresults = HResult().Matches(Text).Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().ToList();
        Outcome = ExitCode switch
        {
            0 or 3010 or 1641 => InstallOutcome.Succeeded,
            1602 => InstallOutcome.Cancelled,
            not null => InstallOutcome.Failed,
            _ when FailedStep is not null => InstallOutcome.Failed,
            _ when steps.Any(s => s.Result == 2) => InstallOutcome.Cancelled,
            _ when steps.LastOrDefault(s => s.Name == "INSTALL") is { Result: 1 } => InstallOutcome.Succeeded,
            _ => InstallOutcome.Unknown
        };
        NeedsRestart = ExitCode is 3010 or 1641;
        if (Outcome != InstallOutcome.Failed) { if (NeedsRestart) Explanations = [Codes[ExitCode!.Value]]; return; }
        Explain(lines, hresults);
    }

    private void Explain(string[] lines, List<string> hresults)
    {
        var found = new List<LogExplanation>();
        // Deferred actions run inside InstallFinalize, so the reason stands just above the end of the failed step.
        var end = FailedStep?.EndLine ?? lines.Length;
        var start = FailedStep?.Line ?? 1;
        for (var i = end - 1; i >= start - 1 && i >= 0; i--)
        {
            var line = lines[i].TrimEnd('\r');
            if (CustomAction().Match(line) is { Success: true } custom && custom.Groups[2].Value != "0")
            {
                KeyLine = KeyLine == 0 ? i + 1 : KeyLine;
                var name = custom.Groups[1].Value;
                found.Insert(0, new(name, $"The custom action {name} ended with code {custom.Groups[2].Value}.", ActionAdvice(name, custom.Groups[2].Value)));
                break;
            }
        }
        for (var i = end - 1; i >= start - 1 && i >= 0; i--)
        {
            var line = lines[i].TrimEnd('\r');
            var match = ProductMessage().Match(line);
            var code = match.Success ? match.Groups[2].Value : PlainMessage().Match(line) is { Success: true } plain ? plain.Groups[1].Value : null;
            if (code is null && Note().Match(line) is { Success: true } note && int.Parse(note.Groups[1].Value) is var n && Codes.ContainsKey(n) && !Harmless.Contains(n)) code = note.Groups[1].Value;
            if (code is null || !int.TryParse(code, out var number) || Harmless.Contains(number)) continue;
            if (Message.Length == 0 && !line.Contains("Note: 1:")) Message = match.Success ? match.Groups[1].Value.Trim() : line.Trim();
            if (KeyLine == 0) KeyLine = i + 1;
            if (Codes.TryGetValue(number, out var known) && found.All(f => f.Code != known.Code)) found.Add(known);
            if (Message.Length > 0) break;
        }
        // "Product: Contoso -- This needs Windows 10." comes from the package itself and has no number.
        if (found.Count == 0 && FailedStep is { Name: var step })
        {
            var text = lines.Skip(start - 1).Take(end - start + 8).Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.Contains(" -- "));
            if (text is not null) { Message = text[(text.IndexOf(" -- ", StringComparison.Ordinal) + 4)..].Trim(); KeyLine = Array.FindIndex(lines, l => l.TrimEnd('\r') == text) + 1; }
            if (step is "LaunchConditions") found.Add(new("LaunchConditions", "The computer does not meet one of the package's requirements.", "Compare the message with the Requirements page of the package."));
            else if (step.Contains("Downgrade", StringComparison.OrdinalIgnoreCase) || step.Contains("Newer", StringComparison.OrdinalIgnoreCase)) found.Add(new(step, "A newer version is already installed.", "Uninstall it first, or allow downgrades on the General page."));
        }
        foreach (var hresult in hresults) if (HResults.TryGetValue(hresult, out var known)) found.Add(new("0x" + hresult, known.Meaning, known.Advice));
        if (ExitCode is { } exit && Codes.TryGetValue(exit, out var general) && (found.Count == 0 || exit != 1603)) found.Add(general);
        if (found.Count == 0 && ExitCode is { } other && HResults.TryGetValue(((uint)other).ToString("X8"), out var last)) found.Add(new($"0x{(uint)other:X8}", last.Meaning, last.Advice));
        Explanations = found;
        if (KeyLine == 0) KeyLine = FailedStep?.EndLine ?? 0;
    }

    private static string ActionAdvice(string name, string code) => name switch
    {
        _ when name.StartsWith("fw_", StringComparison.Ordinal) => "It adds a firewall rule. Check the rule's ports and addresses, and that the Windows Defender Firewall service is running.",
        _ when code is "1603" => "This only says that it failed. If it is a script or program of yours, let it write its own log.",
        _ => "This is the exit code of the program or script it runs. Look the code up in that program's documentation, or let the action ignore exit codes if the failure does not matter."
    };

    /// <summary>Codes that appear in the logs of successful installations too.</summary>
    private static readonly HashSet<int> Harmless = [1322, 1402, 1707, 1708, 1724, 1725, 1728, 1729, 1738, 2205, 2228, 2262, 2727, 2898, 2826, 10005];

    private static readonly Dictionary<int, LogExplanation> Codes = new (int Code, string Meaning, string Advice)[]
    {
        (1303, "Setup may not write to a folder.", "Install as administrator. If it still happens, the folder's permissions keep out the Local System account; network drives usually do."),
        (1304, "A file could not be written.", "Check that the folder is writable and that no security software blocks the file."),
        (1305, "A file could not be read.", "The package or its cabinet file may be damaged or incomplete. Copy it again."),
        (1306, "Another program is using a file that has to be replaced.", "Close the program, or stop its service first. The message names the file."),
        (1307, "There is not enough disk space.", "Free some space or install on another drive."),
        (1308, "A source file is missing.", "Keep the MSI together with its cabinet and other files, or build it with embedded cabinets."),
        (1309, "A source file could not be opened.", "Check that the MSI is on a drive that the Local System account can read."),
        (1310, "A file could not be created or replaced.", "Check the folder's permissions, and that the file is not in use or protected by security software."),
        (1311, "A cabinet file is missing.", "Keep the .cab next to the MSI, or build with embedded cabinets."),
        (1316, "The package is not the one that was installed.", "Its product code matches an installed product but the file name or contents differ. Give each version a new product code, or repair with the original MSI."),
        (1317, "A folder could not be created.", "Check the permissions of the folder above it."),
        (1319, "The name of a file or folder is not valid.", "Check the name in the package for characters that Windows does not allow."),
        (1321, "A file could not be changed.", "Its permissions keep out the Local System account, or it is read-only."),
        (1325, "A folder name is not a valid short name.", "Check the Directory table: a name longer than 8.3 characters needs a short name too."),
        (1327, "The package uses a drive that does not exist for setup.", "Drives connected by the user are not visible to an elevated setup. Use a full network path instead."),
        (1335, "A cabinet file is damaged.", "Copy or build the package again."),
        (1401, "A registry key could not be created.", "Check the key's permissions."),
        (1404, "A registry key could not be deleted.", "Check the key's permissions."),
        (1406, "A registry value could not be written.", "Check the key's permissions, and whether security software protects it."),
        (1500, "Another installation is running.", "Wait for it to finish, then try again. Windows runs one installation at a time."),
        (1601, "The Windows Installer service could not be reached.", "Check that the Windows Installer service can start."),
        (1602, "The installation was cancelled.", "Nothing is wrong with the package."),
        (1603, "The installation failed.", "This code is general. The step that failed says more."),
        (1605, "The product is not installed.", "It may have been installed for another user, or with a different product code."),
        (1606, "A folder in the package or in the user's settings could not be reached.", "The message names it. Often a redirected user folder is offline."),
        (1609, "An account in the permissions does not exist on this computer.", "Check the accounts on the Permissions page. Names of built-in groups differ between languages."),
        (1612, "The original MSI is needed but cannot be found.", "Windows looks for it where it was installed from. Put it back there, or install the new version over it."),
        (1618, "Another installation is running.", "Wait for it to finish, then try again. Windows runs one installation at a time."),
        (1619, "The package could not be opened.", "Check that the file exists and that you may read it. An elevated setup cannot see drives that you connected."),
        (1620, "The file is not a valid MSI.", "Copy or build it again."),
        (1624, "A transform could not be applied.", "It was made for another version of the MSI, or its path is wrong."),
        (1625, "A policy of this computer forbids the installation.", "Ask whoever manages the computer. Often the policy only allows signed packages or administrators."),
        (1633, "The package is for another type of processor.", "Build it for this computer's architecture."),
        (1638, "Another version of this product is already installed.", "Both versions have the same product code. Give the new version its own product code so that it can upgrade."),
        (1641, "The installation succeeded, and Windows is restarting to finish it.", "Add /norestart to keep it from restarting."),
        (1706, "The original MSI could not be found.", "Windows needs it to repair or remove the product. Put it back where it was installed from."),
        (1714, "The older version could not be removed.", "The older version's own uninstall failed. Uninstall it separately with logging on to see why."),
        (1720, "A script in the package failed.", "The message names the custom action and the line."),
        (1721, "A program that the package runs could not be started.", "Check the custom action's command, and that the file exists at that moment of the installation."),
        (1722, "A program that the package runs reported an error.", "The message names the custom action and its command. Run that command yourself to see what it says."),
        (1723, "A function in one of the package's DLLs could not be called.", "The DLL may need a runtime that is missing, or be for another processor type."),
        (1730, "Only an administrator can remove this product.", "Uninstall as administrator."),
        (1903, "The installation needs a restart.", "Restart Windows, then try again."),
        (1904, "A file could not be registered.", "Often it needs another file or a runtime that is missing."),
        (1911, "A type library could not be registered.", "Often it needs another file or a runtime that is missing."),
        (1913, "An .ini file could not be updated.", "Check that the file is not read-only or in use."),
        (1918, "An ODBC driver could not be installed.", "Check the driver's files and architecture."),
        (1920, "A service could not be started.", "Setup waits for the service to report that it runs. Start its program by hand to see the reason: often a missing runtime, a missing setting, or an account without the right to sign in as a service. It fails too when the program is not written as a service."),
        (1921, "A service could not be stopped.", "Stop it yourself, then try again."),
        (1922, "A service could not be deleted.", "Close the Services window and other tools that show it, or restart Windows."),
        (1923, "A service could not be installed.", "The service name may be in use, or the account or password is wrong."),
        (1925, "You need to be administrator to install for everyone.", "Start setup as administrator."),
        (1926, "Permissions could not be set.", "Check the accounts on the Permissions page and that the file or folder exists."),
        (1935, "A shared assembly could not be installed.", "Often the component store is damaged. Try 'sfc /scannow' and Windows Update."),
        (2203, "Windows could not create its working files.", "Check the permissions of the Windows\\Installer and Temp folders, and free disk space."),
        (2502, "Windows could not create its working files.", "Check the permissions of the Windows\\Temp folder, or start setup as administrator."),
        (2503, "Windows could not create its working files.", "Check the permissions of the Windows\\Temp folder, or start setup as administrator."),
        (2738, "The VBScript engine is missing or not registered.", "The package uses a VBScript custom action. Newer versions of Windows do not always include VBScript, so change it to PowerShell."),
        (2755, "Windows could not open the package.", "The Local System account cannot read it. Copy it to a local folder that is not encrypted."),
        (2762, "A step that changes the computer is in the wrong place.", "It must be between InstallInitialize and InstallFinalize."),
        (3010, "Windows has to restart to finish.", "The installation itself succeeded. Files that were in use are replaced at the next start."),
    }.ToDictionary(c => c.Code, c => new LogExplanation(c.Code.ToString(), c.Meaning, c.Advice));

    private static readonly Dictionary<string, (string Meaning, string Advice)> HResults = new()
    {
        ["80073CF0"] = ("The MSIX could not be opened.", "It may be damaged, or not signed."),
        ["80073CF3"] = ("The MSIX conflicts with something, or needs a package that is missing.", "The message names it. Often the same version is installed with different contents, a framework is missing, or it is for another processor type."),
        ["80073CF6"] = ("The MSIX could not be registered.", "The message says which part of the manifest Windows refused."),
        ["80073CF9"] = ("The MSIX could not be installed.", "The message says more. Check free disk space, and that the service names are not in use."),
        ["80073CFB"] = ("The same version is installed already, with different contents.", "Raise the version number, or remove the installed package first."),
        ["80073CFD"] = ("The computer does not meet the package's requirements.", "Check the lowest Windows version on the General page."),
        ["80073D02"] = ("The app is running.", "Close it, then install again."),
        ["80073D06"] = ("A newer version is installed already.", "Raise the version number, or remove the installed package first."),
        ["80073D19"] = ("Another user signed out while the package was installing.", "Try again."),
        ["80073D28"] = ("Only an administrator can install this package.", "It contains a service, so start PowerShell as administrator."),
        ["80080204"] = ("The manifest is not valid.", "The message names the element. Correct it on the Manifest page."),
        ["80080206"] = ("The MSIX contents are damaged.", "Build or copy it again."),
        ["800B0100"] = ("The MSIX is not signed.", "Windows only installs signed MSIX packages. Choose a certificate on the Signing page."),
        ["800B0109"] = ("This computer does not trust the certificate that signed the MSIX.", "For a test certificate, choose to trust it on the Signing page. Otherwise sign with one from a public certificate authority."),
        ["800B010A"] = ("The certificate's chain is incomplete.", "Install the issuer's intermediate certificate, or include it when signing."),
        ["800B0101"] = ("The certificate has expired.", "Sign the package again, with a timestamp so that it stays valid."),
        ["8007000B"] = ("The package's publisher does not match its certificate, or it is for another processor type.", "The publisher must be exactly the certificate's subject."),
        ["80070490"] = ("A part of the package was not found.", "The message says more."),
    };
}
