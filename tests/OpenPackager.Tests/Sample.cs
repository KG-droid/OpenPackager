using System.Runtime.InteropServices;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Tests;

/// <summary>A temporary folder with a project that uses every kind of item.</summary>
public sealed class Sample : IDisposable
{
    /// <summary>A self-signed certificate without its private key (CN=Contoso Test).</summary>
    private const string PublicCertificate = "MIIDDzCCAfegAwIBAgIUNlHhEqFkRJLeNTgy4nMtH1n7maUwDQYJKoZIhvcNAQELBQAwFzEVMBMGA1UEAwwMQ29udG9zbyBUZXN0MB4XDTI2MTIyNjEwMzMzMloXDTQ2MTIyMTEwMzMzMlowFzEVMBMGA1UEAwwMQ29udG9zbyBUZXN0MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAv/eoK4fEDeCAs1Kp769jM8hraSQQZzGdts3VcJ51HE3Oib7sFa5gQhfg+72RVFtg8QgiCF6iffhdJjx7uCSQq+oRuqvMDepncQR56Y7RsE4Jk1jYptNFMfZuH1n28uJwrKDlW9+8J1rd29ieeiNQSL693jh6QHPjVhYMue1FfbrHeRXdsZSnc4+PNZZJKKhqPc/y9X6wtOzzQaAT8FZWphVeSXHr0Z+DCFrxv5agaYUOTBrQZ+yB+TCTLIz+RBxmjWRQQNOH7MJD0jHpayXK0QRnIJKN9EEpijiItDQVb+qdFGyU4Uc9Ii5br7jtksQvLV7pm1r3ke9qY9Y+Bs77uwIDAQABo1MwUTAdBgNVHQ4EFgQUoD3bHSfh1R4s1dixOKFtqfKzLGMwHwYDVR0jBBgwFoAUoD3bHSfh1R4s1dixOKFtqfKzLGMwDwYDVR0TAQH/BAUwAwEB/zANBgkqhkiG9w0BAQsFAAOCAQEAT/wdCX4u9o8DiqBs29yUdpelVllKmOM4eh7d8SGu14qJBCvg1EUVmeQnLM3Ims1wfZo1A+NH7d1efBU31eZhbmbcrjxULzQCNK/ZDJcVTDhBdpo3deHGkvtIoqYHi2I7zfJfA1NOm+5aXxxU5zKLint4hIaEVExWj8UXWotm7HO0EdRzGTDH0cv1a7SKl/sgeuQ7KrNw2cnHYLdiX1ZhwcMtcAafDmls41Up8cyi/74LYv57gwsGDLPlfkFQ9RuYSCR6khEl1B7dI4i7D2t2lxEu1KbHqVm68o9RQ+WqBT/WJc2zrJhrriEBRYCkWf0tshMA9p4Gg7aKtzh8w4rEKw==";

    /// <summary>Wine runs most of the MSI engine but not all of it.</summary>
    public static bool IsWine => NativeLibrary.TryLoad("ntdll.dll", out var ntdll) && NativeLibrary.TryGetExport(ntdll, "wine_get_version", out _);

    public string Folder { get; } = Directory.CreateTempSubdirectory("opkg-test-").FullName;
    public PackageProject Project { get; }
    public PathResolver Paths { get; }

    public Sample(bool everything = false)
    {
        Paths = new PathResolver(Folder);
        Project = PackageProject.CreateNew("Contoso Notes", "Contoso Ltd");
        Project.Product.Version = "1.2.3";
        Project.Msi.Compression = CabCompression.MsZip;
        Write("bin/Notes.exe", "not really a program");
        Write("bin/readme with a long name.txt", "Hello from the package");
        Project.Files.Add(new() { Id = "NotesExe", SourcePath = "bin/Notes.exe", DirectoryId = "INSTALLDIR", Name = "Notes.exe" });
        Project.Files.Add(new() { Id = "Readme", SourcePath = "bin/readme with a long name.txt", DirectoryId = Project.GetOrAddDirectory("INSTALLDIR\\docs").Id, Name = "readme with a long name.txt" });
        Project.Applications.Add(new() { Id = "App", DisplayName = "Contoso Notes", FileId = "NotesExe", ExecutionAlias = "notes.exe" });
        if (everything) AddEverything();
    }

    public string Write(string relative, string content)
    {
        var path = Path.Combine(Folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private void AddEverything()
    {
        var p = Project;
        for (var i = 0; i < 30; i++) Write($"data/set{i % 3}/file{i}.dat", new string((char)('a' + i % 26), 5000 + i));
        Write("data/skip.pdb", "debug");
        p.FolderSources.Add(new() { Id = "Data", SourceFolder = "data", DirectoryId = p.GetOrAddDirectory("INSTALLDIR\\data").Id });
        p.Features.Add(new() { Id = "Extras", Title = "Extras", InstallByDefault = false });
        p.Files[1].FeatureId = "Extras";
        p.Registry.Add(new() { Id = "r1", Key = "Software\\Contoso\\Notes", Name = "Path", Value = "[INSTALLDIR]" });
        p.Registry.Add(new() { Id = "r2", Key = "Software\\Contoso\\Notes", Name = "Count", Type = RegistryValueType.DWord, Value = "0xFFFFFFFF" });
        p.Registry.Add(new() { Id = "r3", Key = "Software\\Contoso\\Notes", Name = "List", Type = RegistryValueType.MultiString, Value = "one\ntwo\nthree" });
        p.Registry.Add(new() { Id = "r4", Key = "Software\\Contoso\\Notes", Name = "Blob", Type = RegistryValueType.Binary, Value = "01 02 AB" });
        p.Registry.Add(new() { Id = "r5", Key = "Software\\Contoso\\Notes", Name = "Hash", Value = "#tag" });
        p.Registry.Add(new() { Id = "r6", Key = "Software\\Contoso\\Notes", Name = "Expand", Type = RegistryValueType.ExpandString, Value = "%TEMP%\\x" });
        p.Shortcuts.Add(new() { Id = "s1", Name = "Contoso Notes", DirectoryId = p.GetOrAddDirectory("ProgramMenuFolder\\Contoso").Id, TargetFileId = "NotesExe", Description = "Take notes" });
        p.Services.Add(new() { Id = "svc", Name = "ContosoNotes", DisplayName = "Contoso Notes Service", FileId = "NotesExe", Arguments = "--service", Start = ServiceStart.AutomaticDelayed, StartOnInstall = false, Dependencies = "Tcpip;Dnscache", RestartOnFailure = true });
        p.Environment.Add(new() { Id = "e1", Name = "PATH", Value = "[INSTALLDIR]", Action = EnvironmentAction.Append });
        p.Environment.Add(new() { Id = "e2", Name = "CONTOSO_HOME", Value = "[INSTALLDIR]" });
        p.ScheduledTasks.Add(new() { Id = "t1", Name = "Contoso\\Cleanup", FileId = "NotesExe", Arguments = "--clean \"x y\"" });
        p.FirewallRules.Add(new() { Id = "f1", Name = "Contoso Notes", FileId = "NotesExe", Ports = "8080, 9000-9010" });
        var cer = Path.Combine(Folder, "test.cer");
        File.WriteAllBytes(cer, Convert.FromBase64String(PublicCertificate));
        p.Certificates.Add(new() { Id = "c1", SourcePath = cer, Store = CertificateStore.TrustedPeople });
        Write("driver/contoso.inf", "[Version]"); Write("driver/contoso.cat", "cat"); Write("driver/x64/contoso.sys", "sys");
        p.Drivers.Add(new() { Id = "d1", InfPath = "driver/contoso.inf" });
        p.Groups.Add(new() { Id = "g1", Name = "Contoso Operators", Description = "Operators" });
        p.Users.Add(new() { Id = "u1", Name = "contososvc", Password = "[USERPASSWORD]", Groups = "Contoso Operators;Users" });
        p.Properties.Add(new() { Id = "USERPASSWORD", Name = "USERPASSWORD", Value = "", Secure = true, Hidden = true });
        p.Properties.Add(new() { Id = "MODE", Name = "MODE", Value = "standard", Secure = true });
        p.LaunchConditions.Add(new() { Id = "l1", Condition = "VersionNT64 OR Installed", Message = "64-bit Windows is needed." });
        p.Searches.Add(new() { Id = "find1", Property = "NETRELEASE", Key = "SOFTWARE\\Microsoft\\NET Framework Setup\\NDP\\v4\\Full", Name = "Release" });
        p.CustomActions.Add(new() { Id = "a1", Name = "SayHello", Kind = CustomActionKind.RunCommand, Target = "cmd.exe /c exit 0" });
        p.CustomActions.Add(new() { Id = "a2", Name = "SetMode", Kind = CustomActionKind.SetProperty, Source = "MODE", Target = "custom", Timing = CustomActionTiming.Immediate, Anchor = "CostFinalize", Condition = "" });
        p.FileAssociations.Add(new() { Id = "fa", Extension = ".cnote", Description = "Contoso note", FileId = "NotesExe" });
        p.Protocols.Add(new() { Id = "pr", Scheme = "contoso", Description = "Contoso link", FileId = "NotesExe" });
        p.Capabilities.Add(new() { Id = "internet", Name = "internetClient" });
        p.Directories.Add(new() { Id = "Logs", ParentId = "INSTALLDIR", Name = "Logs", CreateIfEmpty = true });
    }

    public void Dispose() { try { Directory.Delete(Folder, true); } catch (IOException) { } }
}
