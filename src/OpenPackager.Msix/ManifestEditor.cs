using System.Xml.Linq;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msix;

/// <summary>
/// Maps between AppxManifest.xml and the project model. Updating compares the model before and after editing and only
/// touches the elements that changed, so extensions this library does not know about are preserved.
/// </summary>
public static class ManifestEditor
{
    private const string Base = "http://schemas.microsoft.com/appx/manifest/";
    private static readonly XNamespace F = Base + "foundation/windows10", Uap = Base + "uap/windows10", Uap3 = Base + "uap/windows10/3", Uap4 = Base + "uap/windows10/4", Uap11 = Base + "uap/windows10/11",
        Desktop = Base + "desktop/windows10", Desktop2 = Base + "desktop/windows10/2", Desktop6 = Base + "desktop/windows10/6", Rescap = Base + "foundation/windows10/restrictedcapabilities";
    private static readonly (string Prefix, XNamespace Namespace)[] Prefixes = [("uap", Uap), ("uap3", Uap3), ("uap4", Uap4), ("uap11", Uap11), ("desktop", Desktop), ("desktop2", Desktop2), ("desktop6", Desktop6), ("rescap", Rescap)];
    private const string FullTrust = "Windows.FullTrustApplication";
    public const string Square150 = @"Assets\Square150x150Logo.png", Square44 = @"Assets\Square44x44Logo.png", Store = @"Assets\StoreLogo.png";

    /// <summary>Capabilities the build adds on its own when the content needs them.</summary>
    public static readonly IReadOnlyList<string> AutomaticCapabilities = ["runFullTrust", "packagedServices", "localSystemServices"];

    public static XDocument Create(PackageProject project, Func<string, string?> pathOfFile)
    {
        var root = new XElement(F + "Package", Prefixes.Select(p => new XAttribute(XNamespace.Xmlns + p.Prefix, p.Namespace.NamespaceName)), new XAttribute("IgnorableNamespaces", string.Join(' ', Prefixes.Select(p => p.Prefix))),
            new XElement(F + "Identity"), new XElement(F + "Properties"),
            new XElement(F + "Dependencies", new XElement(F + "TargetDeviceFamily", new XAttribute("Name", "Windows.Desktop"))),
            new XElement(F + "Resources", new XElement(F + "Resource", new XAttribute("Language", project.Msix.Language))),
            new XElement(F + "Applications"), new XElement(F + "Capabilities"));
        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        Update(document, null, project, pathOfFile);
        return document;
    }

    // ---- Writing -------------------------------------------------------------------------------------------------------

    public static void Update(XDocument document, PackageProject? before, PackageProject after, Func<string, string?> pathOfFile)
    {
        var root = document.Root!;
        foreach (var (prefix, ns) in Prefixes)
            if (root.GetPrefixOfNamespace(ns) is null && root.GetNamespaceOfPrefix(prefix) is null) root.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName);
        var ignorable = ((string?)root.Attribute("IgnorableNamespaces") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        root.SetAttributeValue("IgnorableNamespaces", string.Join(' ', ignorable.Union(Prefixes.Where(p => root.GetNamespaceOfPrefix(p.Prefix) == p.Namespace).Select(p => p.Prefix))));
        XNamespace f = root.Name.Namespace;

        bool Changed<T>(Func<PackageProject, T> value) => before is null || !Equals(value(before), value(after));

        var identity = root.Element(f + "Identity")!;
        if (Changed(p => p.Msix.IdentityName)) identity.SetAttributeValue("Name", after.Msix.IdentityName);
        if (Changed(p => p.Msix.Publisher)) identity.SetAttributeValue("Publisher", after.Msix.Publisher);
        if (Changed(p => p.Product.Version)) identity.SetAttributeValue("Version", Names.MsixVersion(after.Product.Version));
        if (Changed(p => p.Product.Architecture)) identity.SetAttributeValue("ProcessorArchitecture", after.Product.Architecture.ToString().ToLowerInvariant());

        var properties = root.Element(f + "Properties")!;
        if (Changed(DisplayName)) SetElement(properties, f + "DisplayName", DisplayName(after));
        if (Changed(PublisherName)) SetElement(properties, f + "PublisherDisplayName", PublisherName(after));
        if (before is null) SetElement(properties, f + "Logo", Store);
        if (Changed(p => p.Product.Description) && after.Product.Description.Length > 0)
        {
            // The schema fixes the order: DisplayName, PublisherDisplayName, Description, Logo.
            if (properties.Element(f + "Description") is { } existing) existing.Value = after.Product.Description;
            else properties.Element(f + "PublisherDisplayName")!.AddAfterSelf(new XElement(f + "Description", after.Product.Description));
        }
        if (root.Element(f + "Dependencies")?.Elements(f + "TargetDeviceFamily").FirstOrDefault() is { } family)
        {
            if (Changed(p => p.Msix.MinVersion)) family.SetAttributeValue("MinVersion", after.Msix.MinVersion);
            if (Changed(p => p.Msix.MaxVersionTested)) family.SetAttributeValue("MaxVersionTested", after.Msix.MaxVersionTested);
        }

        UpdateApplications(root, f, before, after, pathOfFile);
        UpdateCapabilities(root, f, before, after);
        UpdateFirewallRules(root, f, before, after, pathOfFile);
        UpdateFonts(root, f, before, after);

        static void SetElement(XElement parent, XName name, string value) { if (parent.Element(name) is { } e) e.Value = value; else parent.Add(new XElement(name, value)); }
    }

    private static string DisplayName(PackageProject p) => p.Msix.DisplayName.Length > 0 ? p.Msix.DisplayName : p.Product.Name;
    private static string PublisherName(PackageProject p) => p.Msix.PublisherDisplayName.Length > 0 ? p.Msix.PublisherDisplayName : p.Product.Manufacturer;

    private static void UpdateApplications(XElement root, XNamespace f, PackageProject? before, PackageProject after, Func<string, string?> pathOfFile)
    {
        var applications = root.Element(f + "Applications");
        if (applications is null && after.Applications.Count == 0) return;
        if (applications is null) root.Add(applications = new XElement(f + "Applications"));
        var old = before?.Applications.ToDictionary(a => a.Id) ?? [];
        string PathOf(MsixApplication app) => app.FileId.Length > 0 && pathOfFile(app.FileId) is { } path ? path : app.ExecutablePath;

        foreach (var removed in old.Keys.Except(after.Applications.Select(a => a.Id))) Find(removed)?.Remove();
        foreach (var app in after.Applications)
        {
            var previous = old.GetValueOrDefault(app.Id);
            bool Changed<T>(Func<MsixApplication, T> value) => previous is null || !Equals(value(previous), value(app));
            var element = Find(app.Id);
            if (element is null)
            {
                element = new XElement(f + "Application", new XAttribute("Id", app.Id), new XAttribute("Executable", ""), new XAttribute("EntryPoint", FullTrust),
                    new XElement(Uap + "VisualElements", new XAttribute("DisplayName", ""), new XAttribute("Description", ""), new XAttribute("BackgroundColor", ""), new XAttribute("Square150x150Logo", Square150), new XAttribute("Square44x44Logo", Square44),
                        new XElement(Uap + "DefaultTile", new XAttribute("Wide310x150Logo", @"Assets\Wide310x150Logo.png"), new XAttribute("Square310x310Logo", @"Assets\Square310x310Logo.png"), new XAttribute("Square71x71Logo", @"Assets\Square71x71Logo.png"))));
                applications.Add(element);
            }
            var executable = PathOf(app);
            if (Changed(a => a.FileId)) element.SetAttributeValue("Executable", executable);
            if (Changed(a => a.Arguments)) element.SetAttributeValue(Uap11 + "Parameters", app.Arguments.Length > 0 ? app.Arguments : null);
            if (element.Element(Uap + "VisualElements") is { } visual)
            {
                if (Changed(a => a.DisplayName)) visual.SetAttributeValue("DisplayName", app.DisplayName);
                if (Changed(a => a.Description) || Changed(a => a.DisplayName)) visual.SetAttributeValue("Description", app.Description.Length > 0 ? app.Description : app.DisplayName);
                if (Changed(a => a.BackgroundColor)) visual.SetAttributeValue("BackgroundColor", app.BackgroundColor.Length > 0 ? app.BackgroundColor : "transparent");
                if (Changed(a => a.ShowInStart) && !(previous is null && app.ShowInStart)) visual.SetAttributeValue("AppListEntry", app.ShowInStart ? "default" : "none");
            }
            if (Changed(a => a.ExecutionAlias) || Changed(a => a.FileId))
            {
                RemoveExtensions(element, "windows.appExecutionAlias");
                if (app.ExecutionAlias.Length > 0)
                    AddExtension(element, Uap3 + "Extension", "windows.appExecutionAlias", executable, new XElement(Uap3 + "AppExecutionAlias", new XElement(Desktop + "ExecutionAlias", new XAttribute("Alias", app.ExecutionAlias))));
            }
            if (Changed(a => a.RunAtLogon) || Changed(a => a.FileId))
            {
                RemoveExtensions(element, "windows.startupTask");
                if (app.RunAtLogon)
                    AddExtension(element, Desktop + "Extension", "windows.startupTask", executable, new XElement(Desktop + "StartupTask", new XAttribute("TaskId", app.Id + "Startup"), new XAttribute("Enabled", "true"), new XAttribute("DisplayName", app.DisplayName)));
            }
        }

        XElement? Owner(string fileId)
        {
            var app = after.Applications.FirstOrDefault(a => a.FileId == fileId) ?? after.Applications.FirstOrDefault();
            return app is null ? null : Find(app.Id);
        }
        XElement? Find(string id) => applications.Elements(f + "Application").FirstOrDefault(a => (string?)a.Attribute("Id") == id);

        // File types, links and services: remove what was deleted or changed, then add what is new or changed.
        foreach (var item in Removed(before?.FileAssociations, after.FileAssociations)) RemoveFileType(applications, item);
        foreach (var item in Added(before?.FileAssociations, after.FileAssociations))
        {
            if (Owner(item.FileId) is not { } owner) continue;
            var ns = item.Arguments is "" or "\"%1\"" ? Uap : Uap3;
            var name = AssociationName(item);
            var association = owner.Descendants().FirstOrDefault(e => e.Name.LocalName == "FileTypeAssociation" && (string?)e.Attribute("Name") == name);
            if (association is null)
            {
                association = new XElement(ns + "FileTypeAssociation", new XAttribute("Name", name), ns == Uap3 ? new XAttribute("Parameters", item.Arguments) : null,
                    item.Description.Length > 0 ? new XElement(Uap + "DisplayName", item.Description) : null, new XElement(Uap + "SupportedFileTypes"));
                AddExtension(owner, ns + "Extension", "windows.fileTypeAssociation", null, association);
            }
            association.Elements().First(e => e.Name.LocalName == "SupportedFileTypes").Add(new XElement(Uap + "FileType", item.ContentType.Length > 0 ? new XAttribute("ContentType", item.ContentType) : null, "." + item.Extension.Trim('.').ToLowerInvariant()));
        }

        foreach (var item in Removed(before?.Protocols, after.Protocols)) RemoveNamed(applications, "Protocol", item.Scheme);
        foreach (var item in Added(before?.Protocols, after.Protocols))
        {
            var ns = item.Arguments is "" or "\"%1\"" ? Uap : Uap3;
            if (Owner(item.FileId) is { } owner)
                AddExtension(owner, ns + "Extension", "windows.protocol", null, new XElement(ns + "Protocol", new XAttribute("Name", item.Scheme), ns == Uap3 ? new XAttribute("Parameters", item.Arguments) : null, item.Description.Length > 0 ? new XElement(Uap + "DisplayName", item.Description) : null));
        }

        foreach (var item in Removed(before?.Services, after.Services)) RemoveNamed(applications, "Service", item.Name);
        foreach (var item in Added(before?.Services, after.Services))
        {
            if (Owner(item.FileId) is not { } owner || pathOfFile(item.FileId) is not { } path) continue;
            var dependencies = ProjectResolver.Split(item.Dependencies);
            AddExtension(owner, Desktop6 + "Extension", "windows.service", path, new XElement(Desktop6 + "Service", new XAttribute("Name", item.Name),
                new XAttribute("StartupType", item.Start switch { ServiceStart.Manual => "manual", ServiceStart.Disabled => "disabled", _ => "auto" }),
                new XAttribute("StartAccount", item.Account switch { ServiceAccount.LocalService => "localService", ServiceAccount.NetworkService => "networkService", _ => "localSystem" }),
                item.Arguments.Length > 0 ? new XAttribute("Arguments", item.Arguments) : null,
                dependencies.Length > 0 ? new XElement(Desktop6 + "Dependencies", dependencies.Select(d => new XElement(Desktop6 + "DependentService", new XAttribute("Name", d)))) : null));
        }
        foreach (var extensions in applications.Descendants(f + "Extensions").Where(e => !e.HasElements).ToList()) extensions.Remove();
    }

    private static string AssociationName(FileAssociationItem item)
    {
        var name = new string([.. (item.ProgId.Length > 0 ? item.ProgId : item.Extension.Trim('.')).ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')]).Trim('.');
        return name.Length > 0 ? name : "files";
    }

    private static IEnumerable<T> Removed<T>(IEnumerable<T>? before, IEnumerable<T> after) where T : PackageItem => before is null ? [] : before.Where(b => !after.Any(a => Same(a, b)));
    private static IEnumerable<T> Added<T>(IEnumerable<T>? before, IEnumerable<T> after) where T : PackageItem => after.Where(a => before is null || !before.Any(b => Same(a, b)));
    private static bool Same<T>(T a, T b) where T : PackageItem => a.Id == b.Id && System.Text.Json.JsonSerializer.Serialize(a) == System.Text.Json.JsonSerializer.Serialize(b);

    private static void AddExtension(XElement application, XName name, string category, string? executable, XElement content)
    {
        var f = application.Name.Namespace;
        var extensions = application.Element(f + "Extensions");
        if (extensions is null) application.Add(extensions = new XElement(f + "Extensions"));
        extensions.Add(new XElement(name, new XAttribute("Category", category), executable is null ? null : new XAttribute("Executable", executable), executable is null ? null : new XAttribute("EntryPoint", FullTrust), content));
    }

    private static void RemoveExtensions(XElement application, string category)
    {
        foreach (var e in application.Descendants().Where(e => e.Name.LocalName == "Extension" && (string?)e.Attribute("Category") == category).ToList()) e.Remove();
    }

    private static void RemoveNamed(XElement scope, string element, string name)
    {
        foreach (var e in scope.Descendants().Where(e => e.Name.LocalName == element && (string?)e.Attribute("Name") == name && e.Parent!.Name.LocalName == "Extension").Select(e => e.Parent!).ToList()) e.Remove();
    }

    private static void RemoveFileType(XElement scope, FileAssociationItem item)
    {
        foreach (var type in scope.Descendants().Where(e => e.Name.LocalName == "FileType" && e.Value.Trim() == "." + item.Extension.Trim('.').ToLowerInvariant()).ToList())
        {
            var association = type.Ancestors().First(a => a.Name.LocalName == "FileTypeAssociation");
            type.Remove();
            if (!association.Descendants().Any(e => e.Name.LocalName == "FileType")) association.Parent!.Remove();
        }
    }

    private static void UpdateCapabilities(XElement root, XNamespace f, PackageProject? before, PackageProject after)
    {
        List<(string Kind, string Name)> All(PackageProject p)
        {
            var list = p.Capabilities.Select(c => (c.Kind, c.Name)).ToList();
            if (p.Applications.Count > 0) list.Add(("rescap", "runFullTrust"));
            if (p.Services.Count > 0) list.Add(("rescap", "packagedServices"));
            if (p.Services.Any(s => s.Account is ServiceAccount.LocalSystem or ServiceAccount.Custom)) list.Add(("rescap", "localSystemServices"));
            return [.. list.Distinct()];
        }
        var wanted = All(after);
        if (before is not null && All(before).ToHashSet().SetEquals(wanted)) return;
        var element = root.Element(f + "Capabilities");
        if (element is null) root.Add(element = new XElement(f + "Capabilities"));
        // The schema wants general capabilities first, then prefixed ones, then devices.
        element.RemoveNodes();
        element.Add(wanted.OrderBy(c => c.Kind switch { "" => 0, "uap" => 1, "device" => 3, _ => 2 }).Select(c => new XElement((c.Kind switch { "" => f, "device" => f, _ => root.GetNamespaceOfPrefix(c.Kind) ?? Rescap }) + (c.Kind == "device" ? "DeviceCapability" : "Capability"), new XAttribute("Name", c.Name))));
        if (!element.HasElements) element.Remove();
    }

    /// <summary>Lets other programs use the fonts in the package. That belongs to an application, so the first one gets it.</summary>
    private static void UpdateFonts(XElement root, XNamespace f, PackageProject? before, PackageProject after)
    {
        static List<string> Of(PackageProject? project) => project is null ? [] : [.. Fonts.Of(project).Where(x => !x.Name.EndsWith(".fon", StringComparison.OrdinalIgnoreCase)).Select(x => $"{project.GetMsixPath(x.DirectoryId)}\\{x.Name}")];
        var (old, now) = (Of(before), Of(after));
        foreach (var font in root.Descendants().Where(e => e.Name.LocalName == "Font" && e.Parent?.Name.LocalName == "SharedFonts" && old.Except(now, StringComparer.OrdinalIgnoreCase).Contains((string?)e.Attribute("File") ?? "", StringComparer.OrdinalIgnoreCase)).ToList())
        {
            var list = font.Parent!;
            font.Remove();
            if (!list.HasElements) list.Parent!.Remove();
        }
        var added = now.Except(old, StringComparer.OrdinalIgnoreCase).Select(p => new XElement(Uap4 + "Font", new XAttribute("File", p))).ToList();
        if (added.Count == 0) return;
        if (root.Descendants().FirstOrDefault(e => e.Name.LocalName == "SharedFonts") is { } shared) shared.Add(added);
        else if (root.Element(f + "Applications")?.Elements(f + "Application").FirstOrDefault() is { } application) AddExtension(application, Uap4 + "Extension", "windows.sharedFonts", null, new XElement(Uap4 + "SharedFonts", added));
    }

    private static void UpdateFirewallRules(XElement root, XNamespace f, PackageProject? before, PackageProject after, Func<string, string?> pathOfFile)
    {
        IEnumerable<XElement> Lists() => root.Element(f + "Extensions")?.Descendants().Where(e => e.Name.LocalName == "FirewallRules") ?? [];
        foreach (var item in Removed(before?.FirewallRules, after.FirewallRules))
        {
            // The file can be gone by now, so go by the rule alone when its path is unknown.
            var path = pathOfFile(item.FileId);
            foreach (var wanted in Rules(item).Select(Key))
                Lists().Where(l => path is null || string.Equals((string?)l.Attribute("Executable"), path, StringComparison.OrdinalIgnoreCase)).SelectMany(l => l.Elements()).FirstOrDefault(e => Key(e) == wanted)?.Remove();
        }
        foreach (var item in Added(before?.FirewallRules, after.FirewallRules))
        {
            if (item.MsixProblem is not null || pathOfFile(item.FileId) is not { } path) continue;
            var list = Lists().FirstOrDefault(l => string.Equals((string?)l.Attribute("Executable"), path, StringComparison.OrdinalIgnoreCase));
            if (list is null)
            {
                var extensions = root.Element(f + "Extensions");
                if (extensions is null) root.Add(extensions = new XElement(f + "Extensions"));
                extensions.Add(new XElement(Desktop2 + "Extension", new XAttribute("Category", "windows.firewallRules"), list = new XElement(Desktop2 + "FirewallRules", new XAttribute("Executable", path))));
            }
            list.Add(Rules(item));
        }
        foreach (var empty in Lists().Where(l => !l.HasElements).ToList()) empty.Parent!.Remove();
        if (root.Element(f + "Extensions") is { HasElements: false } none) none.Remove();

        static string Key(XElement e) => string.Join('|', e.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.LocalName, StringComparer.Ordinal).Select(a => a.Name.LocalName + "=" + a.Value));
    }

    /// <summary>A manifest rule has one protocol, one range of ports and one kind of network, or all.</summary>
    private static IEnumerable<XElement> Rules(FirewallRuleItem item)
    {
        var side = item.Direction == FirewallDirection.Outbound ? "RemotePort" : "LocalPort";
        string[] profiles = item is { OnDomain: true, OnPrivate: true, OnPublic: true } ? ["all"] : [.. new[] { (item.OnDomain, "domain"), (item.OnPrivate, "private"), (item.OnPublic, "public") }.Where(p => p.Item1).Select(p => p.Item2)];
        var ranges = FirewallPorts.Parse(item.Ports) is { Count: > 0 } ports ? ports.Cast<(int From, int To)?>() : [null];
        return from protocol in item.Protocol switch { FirewallProtocol.Tcp => (string[])["TCP"], FirewallProtocol.Udp => ["UDP"], _ => ["TCP", "UDP"] }
               from range in ranges
               from profile in profiles
               select new XElement(Desktop2 + "Rule", new XAttribute("Direction", item.Direction == FirewallDirection.Outbound ? "out" : "in"), new XAttribute("IPProtocol", protocol),
                   range is null ? null : new XAttribute(side + "Min", range.Value.From), range is null ? null : new XAttribute(side + "Max", range.Value.To), new XAttribute("Profile", profile));
    }

    // ---- Reading -------------------------------------------------------------------------------------------------------

    public static void Read(XDocument document, PackageProject project, Func<string, string?> fileOfPath)
    {
        var root = document.Root ?? throw new BuildException("The manifest is empty.");
        XNamespace f = root.Name.Namespace;
        var identity = root.Element(f + "Identity") ?? throw new BuildException("The manifest has no Identity element.");
        string Property(string name) => root.Element(f + "Properties")?.Element(f + name)?.Value ?? "";
        project.Msix.IdentityName = (string?)identity.Attribute("Name") ?? "";
        project.Msix.Publisher = (string?)identity.Attribute("Publisher") ?? "";
        project.Product.Version = (string?)identity.Attribute("Version") ?? "";
        project.Product.Architecture = ((string?)identity.Attribute("ProcessorArchitecture"))?.ToLowerInvariant() switch { "x86" => PackageArchitecture.X86, "arm64" => PackageArchitecture.Arm64, _ => PackageArchitecture.X64 };
        project.Product.Name = project.Msix.DisplayName = Property("DisplayName");
        project.Product.Manufacturer = project.Msix.PublisherDisplayName = Property("PublisherDisplayName");
        project.Product.Description = Property("Description");
        if (root.Element(f + "Dependencies")?.Elements(f + "TargetDeviceFamily").FirstOrDefault() is { } family)
        {
            project.Msix.MinVersion = (string?)family.Attribute("MinVersion") ?? "";
            project.Msix.MaxVersionTested = (string?)family.Attribute("MaxVersionTested") ?? "";
        }

        foreach (var element in root.Element(f + "Applications")?.Elements(f + "Application") ?? [])
        {
            var executable = (string?)element.Attribute("Executable") ?? "";
            var visual = element.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            var fileId = fileOfPath(executable) ?? "";
            project.Applications.Add(new()
            {
                Id = (string?)element.Attribute("Id") ?? "", IsImported = true, ExecutablePath = executable, FileId = fileId, Arguments = (string?)element.Attribute(Uap11 + "Parameters") ?? "",
                DisplayName = (string?)visual?.Attribute("DisplayName") ?? "", Description = (string?)visual?.Attribute("Description") ?? "", BackgroundColor = (string?)visual?.Attribute("BackgroundColor") ?? "",
                ShowInStart = (string?)visual?.Attribute("AppListEntry") != "none",
                ExecutionAlias = (string?)element.Descendants().FirstOrDefault(e => e.Name.LocalName == "ExecutionAlias")?.Attribute("Alias") ?? "",
                RunAtLogon = element.Descendants().Any(e => e.Name.LocalName == "StartupTask" && (string?)e.Attribute("Enabled") != "false")
            });
            foreach (var association in element.Descendants().Where(e => e.Name.LocalName == "FileTypeAssociation"))
                foreach (var type in association.Descendants().Where(e => e.Name.LocalName == "FileType"))
                    project.FileAssociations.Add(new() { Id = $"fta_{project.FileAssociations.Count}", IsImported = true, ProgId = (string?)association.Attribute("Name") ?? "", Extension = type.Value.Trim().TrimStart('.'), ContentType = (string?)type.Attribute("ContentType") ?? "", FileId = fileId,
                        Description = association.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value ?? "", Arguments = (string?)association.Attribute("Parameters") ?? "\"%1\"" });
            foreach (var protocol in element.Descendants().Where(e => e.Name.LocalName == "Protocol"))
                project.Protocols.Add(new() { Id = $"protocol_{project.Protocols.Count}", IsImported = true, Scheme = (string?)protocol.Attribute("Name") ?? "", FileId = fileId, Description = protocol.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value ?? "", Arguments = (string?)protocol.Attribute("Parameters") ?? "\"%1\"" });
            foreach (var service in element.Descendants().Where(e => e.Name.LocalName == "Service" && e.Parent?.Name.LocalName == "Extension"))
                project.Services.Add(new()
                {
                    Id = $"service_{project.Services.Count}", IsImported = true, Name = (string?)service.Attribute("Name") ?? "", DisplayName = (string?)service.Attribute("Name") ?? "", FileId = fileOfPath((string?)service.Parent!.Attribute("Executable") ?? "") ?? "", Arguments = (string?)service.Attribute("Arguments") ?? "",
                    Start = (string?)service.Attribute("StartupType") switch { "manual" => ServiceStart.Manual, "disabled" => ServiceStart.Disabled, "delayedStart" => ServiceStart.AutomaticDelayed, _ => ServiceStart.Automatic },
                    Account = (string?)service.Attribute("StartAccount") switch { "localService" => ServiceAccount.LocalService, "networkService" => ServiceAccount.NetworkService, _ => ServiceAccount.LocalSystem },
                    Dependencies = string.Join(';', service.Descendants().Where(e => e.Name.LocalName == "DependentService").Select(e => (string?)e.Attribute("Name")))
                });
        }
        foreach (var rule in root.Element(f + "Extensions")?.Descendants().Where(e => e.Name.LocalName == "Rule" && e.Parent!.Name.LocalName == "FirewallRules") ?? [])
        {
            var outbound = (string?)rule.Attribute("Direction") == "out";
            var side = outbound ? "RemotePort" : "LocalPort";
            var (from, to, profile) = ((string?)rule.Attribute(side + "Min"), (string?)rule.Attribute(side + "Max"), (string?)rule.Attribute("Profile") ?? "all");
            var (path, protocol) = ((string?)rule.Parent!.Attribute("Executable") ?? "", (string?)rule.Attribute("IPProtocol") ?? "");
            project.FirewallRules.Add(new()
            {
                Id = $"firewall_{project.FirewallRules.Count}", IsImported = true, Name = $"{Path.GetFileNameWithoutExtension(path.Replace('\\', '/'))} {protocol} {from}".Trim(), FileId = fileOfPath(path) ?? "", Direction = outbound ? FirewallDirection.Outbound : FirewallDirection.Inbound,
                Protocol = protocol.ToUpperInvariant() switch { "TCP" => FirewallProtocol.Tcp, "UDP" => FirewallProtocol.Udp, _ => FirewallProtocol.Any }, Ports = from is null ? "" : to is null || to == from ? from : $"{from}-{to}",
                OnDomain = profile is "all" or "domain", OnPrivate = profile is "all" or "private", OnPublic = profile is "all" or "public"
            });
        }
        foreach (var capability in root.Element(f + "Capabilities")?.Elements() ?? [])
        {
            var name = (string?)capability.Attribute("Name") ?? "";
            var kind = capability.Name.LocalName == "DeviceCapability" ? "device" : capability.Name.Namespace == f ? "" : root.GetPrefixOfNamespace(capability.Name.Namespace) ?? "rescap";
            if (!(kind == "rescap" && AutomaticCapabilities.Contains(name))) project.Capabilities.Add(new() { Id = kind + ":" + name, IsImported = true, Name = name, Kind = kind });
        }
    }
}
