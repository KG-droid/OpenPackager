using System.Xml.Linq;

namespace OpenPackager.Msix;

public enum ManifestFieldKind { Text, Choice, YesNo, Guid, File, Version, Colour }

/// <summary>An attribute, or the text of an element when <paramref name="Name"/> is empty.</summary>
/// <param name="Name">With its prefix, such as uap10:TrustLevel.</param>
/// <param name="Page">The page that owns the value, when one does.</param>
public sealed record ManifestField(string Name, string Label, string Hint = "", ManifestFieldKind Kind = ManifestFieldKind.Text, string[]? Choices = null, bool Required = false, string Page = "");

/// <summary>What there is to know about an element of the manifest.</summary>
/// <param name="Name">The local name. Extensions are named after their category.</param>
/// <param name="Children">What can be added inside: names of <see cref="ManifestSchema.Additions"/>.</param>
public sealed record ManifestElement(string Name, string Title, string Description = "", ManifestField[]? Fields = null, string[]? Children = null, string Page = "");

/// <summary>An element that can be added, as XML with sensible values.</summary>
/// <param name="Once">Whether there can only be one of it.</param>
/// <param name="Page">Set when a page of its own does this better. The XML is empty then.</param>
public sealed record ManifestAddition(string Id, string Title, string Description, string Xml, bool Once = false, string Page = "");

/// <summary>
/// The parts of the package manifest that people need, in their words. What is not here still works, and is shown by its own name.
/// https://learn.microsoft.com/uwp/schemas/appxpackage/uapmanifestschema/schema-root
/// </summary>
public static class ManifestSchema
{
    private const string Base = "http://schemas.microsoft.com/appx/manifest/";
    public static readonly XNamespace Foundation = Base + "foundation/windows10";

    /// <summary>The usual prefixes with their namespaces.</summary>
    public static IReadOnlyDictionary<string, string> Prefixes { get; } = MakePrefixes();
    private static Dictionary<string, string> MakePrefixes()
    {
        var list = new Dictionary<string, string>
        {
            ["uap"] = Base + "uap/windows10", ["desktop"] = Base + "desktop/windows10", ["com"] = Base + "com/windows10", ["rescap"] = Base + "foundation/windows10/restrictedcapabilities",
            ["win32dependencies"] = Base + "externaldependencies", ["virtualization"] = Base + "virtualization/windows10", ["mp"] = "http://schemas.microsoft.com/appx/2014/phone/manifest", ["build"] = "http://schemas.microsoft.com/developer/appx/2015/build"
        };
        foreach (var i in (int[])[2, 3, 4, 5, 6, 7, 8, 10, 11, 12, 13, 15, 16, 17, 18]) list[$"uap{i}"] = $"{Base}uap/windows10/{i}";
        foreach (var i in Enumerable.Range(2, 9)) list[$"desktop{i}"] = $"{Base}desktop/windows10/{i}";
        foreach (var i in Enumerable.Range(2, 3)) list[$"com{i}"] = $"{Base}com/windows10/{i}";
        foreach (var i in Enumerable.Range(2, 5)) list[$"rescap{i}"] = $"{Foundation}/restrictedcapabilities/{i}";
        return list;
    }

    /// <summary>"uap10:TrustLevel" as a name.</summary>
    public static XName AttributeName(string name) => name.Split(':') is [var prefix, var local] ? XName.Get(local, Prefixes[prefix]) : XName.Get(name);
    /// <summary>A name as people write it, with its prefix.</summary>
    public static string Show(XName name) => name.Namespace == XNamespace.None || name.Namespace == Foundation ? name.LocalName : (Prefixes.FirstOrDefault(p => p.Value == name.NamespaceName).Key is { } prefix ? prefix + ":" : "") + name.LocalName;

    // ---- Elements ------------------------------------------------------------------------------------------------------

    private static ManifestField F(string name, string label, string hint = "", bool required = false, string page = "") => new(name, label, hint, Required: required, Page: page);
    private static ManifestField Pick(string name, string label, string hint, params string[] choices) => new(name, label, hint, ManifestFieldKind.Choice, choices);
    private static ManifestField YesNo(string name, string label, string hint = "") => new(name, label, hint, ManifestFieldKind.YesNo);
    private static ManifestField Id(string name, string label, string hint = "", bool required = true) => new(name, label, hint, ManifestFieldKind.Guid, Required: required);
    private static ManifestField File(string name, string label, string hint = "", bool required = false, string page = "") => new(name, label, hint, ManifestFieldKind.File, Required: required, Page: page);
    private static ManifestField Version(string name, string label, string hint = "", bool required = true, string page = "") => new(name, label, hint, ManifestFieldKind.Version, Required: required, Page: page);

    public static IReadOnlyList<ManifestElement> Elements { get; } =
    [
        new("Package", "Package", "Everything Windows knows about the package before it is installed.", [], ["Resources", "Capabilities", "PublisherFolders", "SearchPath", "RuntimeClasses"]),
        new("Identity", "Identity", "What makes this package different from every other one. An update keeps the name and the publisher and has a higher version.",
            [F("Name", "Name", "", true, "general"), F("Publisher", "Publisher", "The same as the subject of the certificate.", true, "general"), Version("Version", "Version", page: "general"), F("ProcessorArchitecture", "Processor", "", true, "general"), F("ResourceId", "Resource ID", "Only for packages with nothing but resources.")]),
        new("Properties", "Properties", "What people see about the package.", [], ["PackageIntegrity", "RegistryWriteVirtualization", "FileSystemWriteVirtualization", "SupportedUsers", "PropertiesDescription"]),
        new("Properties/DisplayName", "Name people see", "", [F("", "Name", "", true, "general")]),
        new("PublisherDisplayName", "Publisher people see", "", [F("", "Publisher", "", true, "general")]),
        new("Description", "Description", "", [F("", "Description", "", page: "general")]),
        new("Properties/Logo", "Logo in the installer", "", [File("", "Picture", "50 x 50 pixels.", true)]),
        new("PackageIntegrity", "Protection of the program's files", "Whether Windows stops others from changing the files of the package."),
        new("Content", "Protection", "", [Pick("Enforcement", "Files are protected", "On stops the program when its files were changed.", "default", "on", "off")]),
        new("RegistryWriteVirtualization", "Registry writes", "Usually Windows keeps what the program writes to HKEY_CURRENT_USER for this program alone. Needs the restricted capability unvirtualizedResources.", [Pick("", "Keep them for this program alone", "Disabled lets other programs see them, and leaves them after an uninstall.", "enabled", "disabled")]),
        new("FileSystemWriteVirtualization", "File writes", "Usually Windows keeps what the program writes to AppData for this program alone. Needs the restricted capability unvirtualizedResources.", [Pick("", "Keep them for this program alone", "Disabled lets other programs see them, and leaves them after an uninstall.", "enabled", "disabled")]),
        new("SupportedUsers", "Who can use it", "", [Pick("", "Users", "Multiple lets several people at one computer run it at the same time.", "single", "multiple")]),
        new("Dependencies", "Dependencies", "What has to be there for the package to install.", [], ["PackageDependency", "ExternalDependency", "TargetDeviceFamily"]),
        new("TargetDeviceFamily", "Windows version", "The Windows versions that can install the package.", [Pick("Name", "Kind of device", "", "Windows.Desktop", "Windows.Universal", "Windows.Server", "Windows.IoT"), Version("MinVersion", "Oldest version", "10.0.19041.0 is Windows 10 2004, 10.0.22000.0 is Windows 11."), Version("MaxVersionTested", "Newest version you tested")]),
        new("PackageDependency", "Needs another package", "Windows installs the package only when this one is there too, such as the Visual C++ runtime.", [F("Name", "Name", "Such as Microsoft.VCLibs.140.00.UWPDesktop.", true), F("Publisher", "Publisher", "The same as in that package.", true), Version("MinVersion", "Oldest version")]),
        new("ExternalDependency", "Needs a program that is not a package", "Such as a runtime with a normal installer.", [F("Name", "Name", "", true), F("Publisher", "Publisher", "", true), Version("MinVersion", "Oldest version"), YesNo("Optional", "Install without it")]),
        new("Resources", "Languages and sizes", "What the package has texts and pictures for.", [], ["Language", "Scale"]),
        new("Resource", "Language or size", "", [F("Language", "Language", "Such as en-us or de-de."), Pick("uap:Scale", "Picture size in percent", "", "100", "125", "150", "200", "400")]),
        new("Capabilities", "Capabilities", "What the program is allowed to do.", [], ["Capability"], "capabilities"),
        new("Capability", "Capability", "", [F("Name", "Name", "", true, "capabilities")], [], "capabilities"),
        new("DeviceCapability", "Device", "", [F("Name", "Name", "", true, "capabilities")], [], "capabilities"),
        new("Applications", "Applications", "The programs in the package. Each one gets an entry in the Start menu.", [], ["Application"]),
        new("Application", "Application", "One program that people can start.",
            [F("Id", "ID", "", true, "applications"), File("Executable", "Program", "", true, "applications"), F("EntryPoint", "Entry point", "Windows.FullTrustApplication for normal desktop programs."), F("uap11:Parameters", "Command line", "", page: "applications"), F("uap11:CurrentDirectoryPath", "Start in", "Such as $(package.effectivePath)\\Data. Needs Windows 11."),
                YesNo("desktop4:SupportsMultipleInstances", "Can run several times", "The program can be open more than once."), Pick("desktop4:Subsystem", "Kind of program", "Console programs started from a command line keep using its window.", "windows", "console"),
                Pick("uap10:TrustLevel", "Trust level", "mediumIL is a normal desktop program, appContainer runs in a sandbox. Used instead of an entry point.", "mediumIL", "appContainer"), Pick("uap10:RuntimeBehavior", "How it runs", "Used instead of an entry point.", "packagedClassicApp", "win32App", "windowsApp")],
            ["Startup", "Alias", "FileType", "Protocol", "Service", "ContextMenu", "ComServer", "ComSurrogate", "Toast", "WebLink", "ShareTarget"]),
        new("VisualElements", "Start menu and tiles", "How the program looks in the Start menu and on the taskbar.",
            [F("DisplayName", "Name", "", true, "applications"), F("Description", "Description", "", true, "applications"), new("BackgroundColor", "Background", "", ManifestFieldKind.Colour, Required: true, Page: "applications"), Pick("AppListEntry", "In the list of apps", "", "default", "none"),
                File("Square150x150Logo", "Medium tile", "150 x 150 pixels.", true), File("Square44x44Logo", "Small logo", "44 x 44 pixels, for the taskbar and lists.", true)], ["DefaultTile", "SplashScreen", "LockScreen"]),
        new("DefaultTile", "Tile", "For the Start menu of Windows 10.", [F("ShortName", "Short name", "Up to 40 characters."), File("Wide310x150Logo", "Wide tile", "310 x 150 pixels."), File("Square310x310Logo", "Large tile", "310 x 310 pixels."), File("Square71x71Logo", "Small tile", "71 x 71 pixels.")], ["ShowName"]),
        new("ShowNameOnTiles", "Name on tiles", "", [], ["ShowOn"]),
        new("ShowOn", "Show the name on", "", [Pick("Tile", "Tile", "", "square150x150Logo", "wide310x150Logo", "square310x310Logo")]),
        new("SplashScreen", "Splash screen", "Only shown by sandboxed apps.", [File("Image", "Picture", "620 x 300 pixels.", true), new("BackgroundColor", "Background", "", ManifestFieldKind.Colour)]),
        new("LockScreen", "Lock screen", "", [Pick("Notification", "Shows", "", "badge", "badgeAndTileText"), File("BadgeLogo", "Badge", "24 x 24 pixels, white on transparent.", true)]),
        new("Extensions", "Extensions", "Where the program becomes part of Windows."),

        new("windows.startupTask", "Starts at sign-in", "", Page: "applications"),
        new("StartupTask", "Start at sign-in", "People can turn it off in the Task Manager.", [F("TaskId", "ID", "", true), YesNo("Enabled", "On from the start"), F("DisplayName", "Name in the Task Manager", "", true)]),
        new("windows.appExecutionAlias", "Name on the command line", "", Page: "applications"),
        new("ExecutionAlias", "Command", "Typing this in a command window or in Run starts the program.", [F("Alias", "Command", "Has to end in .exe.", true)]),
        new("windows.fileTypeAssociation", "Opens files", "", Page: "associations"),
        new("FileTypeAssociation", "File types", "", [F("Name", "Name", "Lowercase.", true, "associations"), F("Parameters", "Command line", "\"%1\" is the file.", page: "associations"), Pick("MultiSelectModel", "With several files selected", "", "Player", "Single", "Document")]),
        new("FileType", "File type", "", [F("", "Extension", "Such as .note.", true, "associations"), F("ContentType", "Content type", "Such as text/plain.", page: "associations")]),
        new("windows.protocol", "Opens links", "", Page: "associations"),
        new("Protocol", "Link", "", [F("Name", "Start of the link", "contoso is for links such as contoso:open.", true, "associations"), F("Parameters", "Command line", "\"%1\" is the link.", page: "associations")]),
        new("windows.service", "Service", "", Page: "services"),
        new("Service", "Service", "", [F("Name", "Name", "", true, "services"), Pick("StartupType", "Starts", "", "auto", "manual", "disabled", "delayedStart"), Pick("StartAccount", "Runs as", "", "localSystem", "localService", "networkService"), F("Arguments", "Command line", page: "services")]),
        new("windows.sharedFonts", "Fonts", "Other programs can use the fonts in the package.", Page: "fonts"),
        new("Font", "Font", "", [File("File", "File", "", true, "fonts")]),
        new("windows.firewallRules", "Firewall rules", "", Page: "firewall"),
        new("Rule", "Rule", "", Page: "firewall"),

        new("windows.fileExplorerContextMenus", "Entries in the right-click menu", "Adds commands to the menu of files and folders. A COM server in the package answers them."),
        new("FileExplorerContextMenus", "Right-click menu", "", [], ["ItemType", "FolderType"]),
        new("ItemType", "For these files", "", [F("Type", "Files", "* for every file, Directory for folders, or one type such as .note.", true)], ["Verb"]),
        new("Verb", "Menu entry", "", [F("Id", "ID", "", true), Id("Clsid", "Class ID", "Of a class that a COM server in this package has.")]),
        new("windows.comServer", "COM server", "Lets Windows and other programs create objects of this program."),
        new("ComServer", "COM classes", "", [], ["ExeServer", "Surrogate"]),
        new("ExeServer", "Program with COM classes", "", [File("Executable", "Program", "", true), F("Arguments", "Command line", "Such as -Embedding."), F("DisplayName", "Name")], ["ExeClass"]),
        new("SurrogateServer", "Library with COM classes", "Windows loads the library in a process of its own.", [F("DisplayName", "Name")], ["DllClass"]),
        new("Class", "COM class", "", [Id("Id", "Class ID"), F("DisplayName", "Name"), File("Path", "Library", "The DLL, for a class in a library."), Pick("ThreadingModel", "Threads", "For a class in a library.", "STA", "MTA", "Both", "Neutral", "MainSTA")]),
        new("windows.toastNotificationActivation", "Answers notifications", "Starts the program when someone clicks one of its notifications."),
        new("ToastNotificationActivation", "Notifications", "", [Id("ToastActivatorCLSID", "Class ID", "Of a class that a COM server in this package has.")]),
        new("windows.appUriHandler", "Opens web links", "Links to your website open the program instead of the browser. The website has to agree with a file on it."),
        new("AppUriHandler", "Websites", "", [], ["Host"]),
        new("Host", "Website", "", [F("Name", "Address", "Without https, such as www.contoso.com.", true)]),
        new("windows.shareTarget", "Receives shared things", "The program appears in the list when people press Share."),
        new("ShareTarget", "Share", "", [F("Description", "Description")], ["DataFormat"]),
        new("SupportedFileTypes", "Files", "", [], ["AnyFile"]),
        new("SupportsAnyFileType", "Every file type"),
        new("DataFormat", "Kind of content", "", [F("", "Kind", "Such as StorageItems, Text, WebLink or Bitmap.", true)]),
        new("windows.loaderSearchPathOverride", "Finds its libraries", "Folders of the package where Windows looks for DLLs."),
        new("LoaderSearchPathOverride", "Folders", "", [], ["SearchFolder"]),
        new("LoaderSearchPathEntry", "Folder", "", [F("FolderPath", "Folder", "Inside the package, such as bin\\x64.", true)]),
        new("windows.publisherCacheFolders", "Shared folders", "Folders that all packages of the same publisher can use. They stay until the last one is removed."),
        new("PublisherCacheFolders", "Folders", "", [], ["CacheFolder"]),
        new("Folder", "Folder", "", [F("Name", "Name", "", true)]),
        new("windows.activatableClass.inProcessServer", "Windows Runtime classes", "Classes in a library of the package that the program can use by name."),
        new("InProcessServer", "Library", "", [], ["RuntimeClass"]),
        new("InProcessServer/Path", "Library file", "", [File("", "DLL", "", true)]),
        new("ActivatableClass", "Class", "", [F("ActivatableClassId", "Name", "Such as Contoso.Reader.", true), Pick("ThreadingModel", "Threads", "", "both", "STA", "MTA")]),
    ];

    /// <summary>What there is to add. {name}, {app}, {file} and {guid} are filled in.</summary>
    public static IReadOnlyList<ManifestAddition> Additions { get; } =
    [
        new("Resources", "Languages and sizes", "", """<Resources><Resource Language="en-us" /></Resources>""", true),
        new("Capabilities", "Capability", "What the program is allowed to do", "", Page: "capabilities"),
        new("PackageIntegrity", "Protection of the program's files", "Stops others from changing them", """<uap10:PackageIntegrity><uap10:Content Enforcement="on" /></uap10:PackageIntegrity>""", true),
        new("RegistryWriteVirtualization", "Registry writes that others can see", "Also adds the restricted capability for it", "<desktop6:RegistryWriteVirtualization>disabled</desktop6:RegistryWriteVirtualization>", true),
        new("FileSystemWriteVirtualization", "File writes that others can see", "Also adds the restricted capability for it", "<desktop6:FileSystemWriteVirtualization>disabled</desktop6:FileSystemWriteVirtualization>", true),
        new("SupportedUsers", "Several people at a time", "For computers that several people use at once", "<uap:SupportedUsers>multiple</uap:SupportedUsers>", true),
        new("PropertiesDescription", "Description", "", "", Page: "general"),
        new("PackageDependency", "Another package", "Such as the Visual C++ runtime", """<PackageDependency Name="Microsoft.VCLibs.140.00.UWPDesktop" Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US" MinVersion="14.0.24217.0" />"""),
        new("ExternalDependency", "A program that is not a package", "Needs Windows 10 2004 or later", """<win32dependencies:ExternalDependency Name="Contoso Runtime" Publisher="CN=Contoso" MinVersion="1.0.0.0" Optional="true" />"""),
        new("TargetDeviceFamily", "Another kind of Windows", "", """<TargetDeviceFamily Name="Windows.Server" MinVersion="10.0.17763.0" MaxVersionTested="10.0.26100.0" />"""),
        new("Language", "Language", "", """<Resource Language="de-de" />"""),
        new("Scale", "Picture size", "", """<Resource uap:Scale="200" />"""),
        new("Capability", "Capability", "", "", Page: "capabilities"),
        new("Application", "Application", "", "", Page: "applications"),
        new("DefaultTile", "Tile", "", """<uap:DefaultTile ShortName="{name}" />""", true),
        new("SplashScreen", "Splash screen", "", """<uap:SplashScreen Image="Assets\Square150x150Logo.png" />""", true),
        new("LockScreen", "Lock screen", "", """<uap:LockScreen Notification="badge" BadgeLogo="Assets\Square44x44Logo.png" />""", true),
        new("ShowName", "Name on tiles", "", """<uap:ShowNameOnTiles><uap:ShowOn Tile="square150x150Logo" /></uap:ShowNameOnTiles>""", true),
        new("ShowOn", "Another tile", "", """<uap:ShowOn Tile="wide310x150Logo" />"""),

        new("Startup", "Start at sign-in", "", "", Page: "applications"),
        new("Alias", "Name on the command line", "", "", Page: "applications"),
        new("FileType", "File type", "", "", Page: "associations"),
        new("Protocol", "Link", "", "", Page: "associations"),
        new("Service", "Service", "", "", Page: "services"),
        new("ContextMenu", "Right-click menu", "Commands for files and folders", """<desktop4:Extension Category="windows.fileExplorerContextMenus"><desktop4:FileExplorerContextMenus><desktop4:ItemType Type="*"><desktop4:Verb Id="Open" Clsid="{guid}" /></desktop4:ItemType></desktop4:FileExplorerContextMenus></desktop4:Extension>"""),
        new("ComServer", "COM server in a program", "", """<com:Extension Category="windows.comServer"><com:ComServer><com:ExeServer Executable="{file}" DisplayName="{name}"><com:Class Id="{guid}" DisplayName="{name}" /></com:ExeServer></com:ComServer></com:Extension>"""),
        new("ComSurrogate", "COM server in a library", "Also for the right-click menu", """<com:Extension Category="windows.comServer"><com:ComServer><com:SurrogateServer DisplayName="{name}"><com:Class Id="{guid}" Path="{dll}" ThreadingModel="STA" /></com:SurrogateServer></com:ComServer></com:Extension>"""),
        new("Toast", "Answer notifications", "Needs a COM server in the package", """<desktop:Extension Category="windows.toastNotificationActivation"><desktop:ToastNotificationActivation ToastActivatorCLSID="{guid}" /></desktop:Extension>""", true),
        new("WebLink", "Open web links", "Links to your website open the program", """<uap3:Extension Category="windows.appUriHandler"><uap3:AppUriHandler><uap3:Host Name="www.contoso.com" /></uap3:AppUriHandler></uap3:Extension>""", true),
        new("ShareTarget", "Receive shared things", "The program appears when people press Share", """<uap:Extension Category="windows.shareTarget"><uap:ShareTarget><uap:SupportedFileTypes><uap:SupportsAnyFileType /></uap:SupportedFileTypes><uap:DataFormat>StorageItems</uap:DataFormat></uap:ShareTarget></uap:Extension>""", true),
        new("SearchPath", "Folders with libraries", "Where Windows looks for DLLs", """<uap6:Extension Category="windows.loaderSearchPathOverride"><uap6:LoaderSearchPathOverride><uap6:LoaderSearchPathEntry FolderPath="bin" /></uap6:LoaderSearchPathOverride></uap6:Extension>""", true),
        new("PublisherFolders", "Shared folders", "For all packages of the same publisher", """<Extension Category="windows.publisherCacheFolders"><PublisherCacheFolders><Folder Name="Shared" /></PublisherCacheFolders></Extension>""", true),
        new("RuntimeClasses", "Windows Runtime classes", "In a library of the package", """<Extension Category="windows.activatableClass.inProcessServer"><InProcessServer><Path>{dll}</Path><ActivatableClass ActivatableClassId="Contoso.Class" ThreadingModel="both" /></InProcessServer></Extension>"""),

        new("ItemType", "Another file type", "", """<desktop4:ItemType Type=".txt"><desktop4:Verb Id="Open" Clsid="{guid}" /></desktop4:ItemType>"""),
        new("FolderType", "Folders", "", """<desktop5:ItemType Type="Directory"><desktop5:Verb Id="OpenFolder" Clsid="{guid}" /></desktop5:ItemType>""", true),
        new("Verb", "Menu entry", "", """<{prefix}:Verb Id="Command" Clsid="{guid}" />"""),
        new("ExeServer", "Program", "", """<com:ExeServer Executable="{file}" DisplayName="{name}"><com:Class Id="{guid}" /></com:ExeServer>"""),
        new("Surrogate", "Library", "", """<com:SurrogateServer DisplayName="{name}"><com:Class Id="{guid}" Path="{dll}" ThreadingModel="STA" /></com:SurrogateServer>"""),
        new("ExeClass", "COM class", "", """<com:Class Id="{guid}" />"""),
        new("DllClass", "COM class", "", """<com:Class Id="{guid}" Path="{dll}" ThreadingModel="STA" />"""),
        new("Host", "Website", "", """<uap3:Host Name="contoso.com" />"""),
        new("AnyFile", "Every file type", "", "<uap:SupportsAnyFileType />", true),
        new("DataFormat", "Kind of content", "", "<uap:DataFormat>Text</uap:DataFormat>"),
        new("SearchFolder", "Folder", "", """<uap6:LoaderSearchPathEntry FolderPath="lib" />"""),
        new("CacheFolder", "Folder", "", """<Folder Name="More" />"""),
        new("RuntimeClass", "Class", "", """<ActivatableClass ActivatableClassId="Contoso.OtherClass" ThreadingModel="both" />"""),
    ];

    public static ManifestElement? Find(XElement element)
    {
        var name = element.Name.LocalName == "Extension" ? (string?)element.Attribute("Category") ?? "" : element.Name.LocalName;
        return Elements.FirstOrDefault(e => e.Name == $"{element.Parent?.Name.LocalName}/{name}") ?? Elements.FirstOrDefault(e => e.Name == name);
    }

    public static IReadOnlyList<ManifestAddition> AdditionsFor(XElement element)
    {
        var names = Find(element)?.Children ?? [];
        return [.. names.Select(n => Additions.First(a => a.Id == n)).Where(a => !a.Once || !Exists(a))];

        bool Exists(ManifestAddition addition)
        {
            var wanted = Make(addition, element);
            return Target(element, wanted) is { } target && target.Elements().Any(e => e.Name.LocalName == wanted.Name.LocalName && (string?)e.Attribute("Category") == (string?)wanted.Attribute("Category") && (wanted.Name.LocalName != "ItemType" || e.Name == wanted.Name));
        }
    }

    /// <summary>The new element with its values filled in from the manifest around it.</summary>
    public static XElement Make(ManifestAddition addition, XElement parent)
    {
        var application = parent.AncestorsAndSelf().FirstOrDefault(e => e.Name.LocalName == "Application");
        var file = (string?)application?.Attribute("Executable") ?? "App.exe";
        var name = (string?)application?.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements")?.Attribute("DisplayName") ?? "App";
        var element = ManifestEdits.Parse(addition.Xml.Replace("{prefix}", Prefixes.FirstOrDefault(p => p.Value == parent.Name.NamespaceName).Key ?? "desktop4"));
        foreach (var attribute in element.DescendantsAndSelf().Attributes()) attribute.Value = Fill(attribute.Value);
        foreach (var text in element.DescendantNodes().OfType<XText>()) text.Value = Fill(text.Value);
        return element;
        string Fill(string value) => value.Replace("{file}", file).Replace("{dll}", "Library.dll").Replace("{name}", name).Replace("{guid}", Guid.NewGuid().ToString());
    }

    /// <summary>Extensions of an application go into its list of them, which may have to be made first.</summary>
    private static XElement? Target(XElement parent, XElement child) => child.Name.LocalName == "Extension" && parent.Name.LocalName is "Application" or "Package" ? parent.Element(Foundation + "Extensions") : parent;

    public static XElement Add(XElement parent, XElement child)
    {
        if (Target(parent, child) is not { } target) Insert(parent, target = new XElement(Foundation + "Extensions"));
        Insert(target, child);
        if (NeedsCapability(child) && child.Document?.Root is { } root && !HasCapability(root))
        {
            if (root.Element(Foundation + "Capabilities") is not { } capabilities) Insert(root, capabilities = new XElement(Foundation + "Capabilities"));
            Insert(capabilities, new XElement(XNamespace.Get(Prefixes["rescap"]) + "Capability", new XAttribute("Name", Unvirtualized)));
        }
        return child;
    }

    private const string Unvirtualized = "unvirtualizedResources";
    private static bool NeedsCapability(XElement element) => element.Name.LocalName is "RegistryWriteVirtualization" or "FileSystemWriteVirtualization";
    private static bool HasCapability(XElement root) => root.Elements(Foundation + "Capabilities").Elements().Any(e => (string?)e.Attribute("Name") == Unvirtualized);

    // ---- Mistakes ------------------------------------------------------------------------------------------------------

    public sealed record Problem(XElement Element, string Field, string Text);

    /// <summary>Mistakes that would keep the package from installing or a part of it from working.</summary>
    public static IReadOnlyList<Problem> Check(XDocument manifest, IReadOnlyCollection<string> files)
    {
        var problems = new List<Problem>();
        var known = files.Select(f => f.Replace('/', '\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var classes = manifest.Descendants().Where(e => e.Name.LocalName == "Class").Select(e => (string?)e.Attribute("Id") ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var element in manifest.Descendants())
        {
            if (Find(element) is not { } about) continue;
            if (NeedsCapability(element) && !HasCapability(manifest.Root!)) problems.Add(new(element, "", $"{about.Title}: The capability {Unvirtualized} is missing."));
            foreach (var field in about.Fields ?? [])
            {
                var value = field.Name.Length == 0 ? element.Value.Trim() : (string?)element.Attribute(AttributeName(field.Name)) ?? "";
                if (Check(field, value, element) is { } text) problems.Add(new(element, field.Name, $"{about.Title}: {text}"));
            }
        }
        return problems;

        string? Check(ManifestField field, string value, XElement element)
        {
            if (value.Length == 0) return field.Required ? $"{field.Label} is missing." : null;
            switch (field.Kind)
            {
                case ManifestFieldKind.Guid when !Guid.TryParse(value, out _): return $"'{value}' is not a class ID.";
                case ManifestFieldKind.Guid when field.Name is "Clsid" or "ToastActivatorCLSID" && !classes.Contains(value): return "No COM server in the package has this class ID.";
                case ManifestFieldKind.Version when !(value.Split('.') is { Length: 4 } parts && parts.All(p => ushort.TryParse(p, out _))): return $"'{value}' is not a version such as 1.0.0.0.";
                case ManifestFieldKind.Choice when !field.Choices!.Contains(value, StringComparer.OrdinalIgnoreCase): return $"{field.Label} can be {string.Join(", ", field.Choices!)}.";
                // Pictures can have their size in the name, and the build adds its own.
                case ManifestFieldKind.File when !value.Contains("$(") && !value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(value).ToLowerInvariant() is ".exe" or ".dll" && !known.Contains(value.Replace('/', '\\')): return $"'{value}' is not in the package.";
            }
            if (element.Name.LocalName == "ExecutionAlias" && !value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return $"'{value}' has to end in .exe.";
            return null;
        }
    }

    // ---- Where things go -----------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, string[]> Orders = new()
    {
        ["Package"] = ["Identity", "PhoneIdentity", "Properties", "Dependencies", "Resources", "Applications", "Capabilities", "Extensions"],
        ["Application"] = ["VisualElements", "Extensions"], ["VisualElements"] = ["DefaultTile", "LockScreen", "SplashScreen", "InitialRotationPreference"],
        ["Dependencies"] = ["TargetDeviceFamily", "PackageDependency", "ExternalDependency"], ["ShareTarget"] = ["SupportedFileTypes", "DataFormat"], ["InProcessServer"] = ["Path", "ActivatableClass"], ["SupportedFileTypes"] = ["SupportsAnyFileType", "FileType"]
    };

    /// <summary>Puts an element where the schema wants it.</summary>
    internal static void Insert(XElement parent, XElement child)
    {
        var order = Orders.GetValueOrDefault(parent.Name.LocalName) ?? [];
        int Place(XElement e) => Array.IndexOf(order, e.Name.LocalName) is var i and >= 0 ? i : order.Length;
        if (parent.Elements().FirstOrDefault(e => Place(e) > Place(child)) is { } next) next.AddBeforeSelf(child);
        else parent.Add(child);
    }

    /// <summary>Declares every namespace once, at the top. Older versions of Windows only skip what they do not know when it is listed there.</summary>
    public static void DeclareNamespaces(XDocument manifest)
    {
        var root = manifest.Root!;
        var ignorable = ((string?)root.Attribute("IgnorableNamespaces") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var declaration in root.Descendants().Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.LocalName != "xmlns" && root.GetNamespaceOfPrefix(a.Name.LocalName) is null).ToList())
            root.SetAttributeValue(declaration.Name, declaration.Value);
        foreach (var ns in root.DescendantsAndSelf().SelectMany(e => e.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.Namespace).Append(e.Name.Namespace)).Distinct().Where(n => n != XNamespace.None && n != root.Name.Namespace && n != XNamespace.Xml).ToList())
        {
            var prefix = root.GetPrefixOfNamespace(ns);
            if (prefix is null)
            {
                prefix = Prefixes.FirstOrDefault(p => p.Value == ns.NamespaceName).Key is { } usual && root.GetNamespaceOfPrefix(usual) is null ? usual : Enumerable.Range(1, 99).Select(i => "ns" + i).First(p => root.GetNamespaceOfPrefix(p) is null);
                root.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName);
            }
            if (!ignorable.Contains(prefix)) ignorable.Add(prefix);
        }
        foreach (var declaration in root.Descendants().Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.LocalName != "xmlns" && root.GetNamespaceOfPrefix(a.Name.LocalName)?.NamespaceName == a.Value).ToList()) declaration.Remove();
        root.SetAttributeValue("IgnorableNamespaces", string.Join(' ', ignorable));
    }
}
