# OpenPackager

A free, open-source Windows app for creating and editing MSI and MSIX packages, and for making MSI transforms.

**[Download it](https://github.com/KG-droid/OpenPackager/releases/latest)** for 64-bit Windows 10 (version 2004) and later, or see the [web page](https://kg-droid.github.io/OpenPackager/) first.

- **One project, two formats.** Build an MSI, an MSIX or both. The filter at the top of the navigation bar shows the pages for one format or for both.
- **Mirror a directory.** Point the Files page at a folder, and the package has all its files and subfolders. The app says what is new, changed or gone when you open the project, and every build takes the folder as it is then.
- **Edit existing packages.** Open an `.msi`, `.msix` or `.mst`, change it and save. Only the rows you change are touched.
- **Import MSIs made with other tools.** Unpack an MSI from WiX, Advanced Installer, InstallShield or anything else into a new project. The app lists what could not be carried over.
- **One picture for every logo.** Choose a logo and the app makes the MSI icon and all MSIX sizes, with a preview of each. Replace any of them with your own.
- **Everything in one place.** Files, registry, shortcuts, file types, services, environment variables, scheduled tasks, folder junctions and symbolic links, certificates, drivers, firewall rules, fonts, browser extensions, COM libraries, users and groups, permissions, requirements, properties, custom actions, a table editor and the MSIX manifest.
- **Design the setup wizard.** Reword, hide and reorder its pages, add questions whose answers become MSI properties, and see the result as you type.
- **See what a package contains.** The navigation bar shows how much an opened package has of everything, dims what it has none of, and marks what it does through custom actions or another tool's tables.
- **Record a transform.** Go through a setup's own windows, and what you choose becomes an MSI transform. Nothing is installed.
- **Keep transforms up to date.** When the vendor releases a new MSI, the app shows which of your changes no longer fit, lets you decide, and makes the transform again.
- **Compare two versions.** See which files, registry values, services and settings were added, removed or changed.
- **Bring what your program needs.** A setup `.exe` checks for .NET, the Visual C++ runtime, WebView2 or anything else, installs what is missing and then installs the MSI. Extras get a check box with their size.
- **Install without getting in the way.** Tell people before a silent installation starts, and let them delay it. Close the programs and stop the services that use your files, keep them closed until the installation has finished, and put everything back afterwards.
- **Any size.** A package that is too large for one MSI gets `.cab` files next to it, without any setting.
- **Build the MSIX manifest from parts.** Add right-click menus, COM servers, web links, sharing and more from a list, with settings in plain words. The XML is there too.
- **Fix programs that break the rules of MSIX.** Redirect files they save, help them find their libraries and more, with Microsoft's Package Support Framework and without writing its `config.json`.
- **Distribute.** Create the `.intunewin` file for Intune with the commands and the detection rule to fill in, a winget manifest, or an `.appinstaller` file that keeps an MSIX up to date from a web address or a share.
- **Learn as you go.** A tour makes a small practice package with you. Every page has its part of the [guide](docs/guide.md) next to it.
- **Problems lead to their fix.** Click one, or press Build, and the cursor is in the box that needs filling in.
- **Hear about new versions.** The start page says when there is a new release on GitHub. It checks once a day, and you can turn that off.
- **Start quickly.** Templates for a desktop app, a Windows service, a command-line tool or a driver, and any project can be saved as a template of your own.
- **Describe it in your own words.** An assistant looks at the files, asks what it needs to know and fills in a project. It is a small language model that runs on your computer, so nothing you type leaves it. It is optional: an extra of the setup, or a download when you first use it.
- **Ask about any package.** The same assistant sits beside the pages. It says what an MSI or MSIX does, and changes it when you agree.
- **Capture an installer.** Compare the computer before and after any setup program and turn the difference into a project: files, registry, shortcuts, services and variables. Runs in Windows Sandbox, in your own Hyper-V machine or on this computer.
- **Setup in several languages.** One MSI holds them all, and Windows shows the one the user has. The standard texts come translated into German, French, Spanish, Italian, Dutch, Portuguese, Polish, Swedish, Japanese and Chinese.
- **Test safely.** Install a package in Windows Sandbox, a clean copy of Windows that is thrown away afterwards, or in your own Hyper-V machine, which goes back to its checkpoint.
- **Find out why setup failed.** The log viewer finds the step that went wrong in a Windows Installer log, explains it and says what to try.
- **Scripts that work with setup.** PowerShell custom actions can read and set MSI properties with `Get-MsiProperty` and `Set-MsiProperty`.
- **Unsaved work is safe.** Changes are copied to `%LOCALAPPDATA%\OpenPackager\Recovery` as you work, and the start page offers to restore them after a crash. An unexpected error does not close the app: it says what happened and keeps the details in `errors.txt`, on your computer only.
- **Progress you can trust.** Building, saving, opening, importing and extracting show how many bytes are done, not how many files.
- **Made for automation too.** The engine is a set of libraries, with a command line on top.

## Build

Open `OpenPackager.slnx` in a Visual Studio version that supports .NET 11, set `OpenPackager.App` as the startup project and press F5. Or:

```
dotnet run --project src/OpenPackager.App
dotnet run --project tests/OpenPackager.Tests
dotnet run --project tests/OpenPackager.App.Tests
```

To test with real packages from other tools, put some MSI files in a folder and set `OPENPACKAGER_SAMPLE_MSIS` to it. They are only read, never installed.

## Setup

OpenPackager makes its own setup: `installer/build.ps1` builds it from `installer/OpenPackager.opkg`. The language model of the packaging assistant is a package of its own. While its files are next to the setup `.exe`, setup offers it as an extra. Without them the app is installed alone, and it can download the model when you first use the assistant. Updates of the app leave an installed model alone, unless they need a new one.

## Projects

| Project | Purpose |
| --- | --- |
| `OpenPackager.Core` | The project model, `.opkg` files, validation and signing |
| `OpenPackager.Msi` | Reads, builds and edits MSI files and transforms through Windows Installer (`msi.dll`) |
| `OpenPackager.Msix` | Reads, builds and edits MSIX files |
| `OpenPackager.Assistant` | Turns a description into a project with a local language model |
| `OpenPackager.Cli` | `opkg`, the command line |
| `OpenPackager.App` | The Avalonia desktop app |

## Automate

```
opkg new Contoso.opkg --name "Contoso Desk" --manufacturer Contoso --from publish --exe Contoso.exe
opkg build Contoso.opkg --version 2.4.0 --out artifacts
opkg compare Contoso-2.3.msi Contoso-2.4.msi
opkg test artifacts/Contoso-2.4.msi
opkg set Contoso.msi MODE=quiet --out Contoso.mst
```

[The command line guide](docs/cli.md) explains every command with examples. From code:

```csharp
var project = ProjectSerializer.Load("Contoso.opkg");
var result = await new MsiBuilder().BuildAsync(project, new PathResolver(Environment.CurrentDirectory), new BuildOptions());
```

## Good to know

- An MSIX must be signed before Windows installs it. For testing, choose "Sign it myself" on the Signing page (or `opkg sign --self-signed`), and let the computer trust the certificate there (or `opkg trust <publisher>`). For anything you give to others, use a certificate file or one from the Windows certificate store. The page can also download Microsoft's SignTool from nuget.org.
- Windows Installer skips a file when a higher version of it is installed, and the upgrade then removes that one with the old product, so the file ends up missing. If your versions do not always go up, choose Always replace on the General page, or for single files on the Files page. Give it a previous MSI and every build warns about files an upgrade would not replace.
- Opening an MSI reads its tables only. Its files are only unpacked when you import it or extract them.
- The setup `.exe` takes `/quiet`, `/passive`, `/uninstall`, `/log <file>` and `NAME=VALUE`, and returns the exit codes of Windows Installer. It runs a download only when it has the signature or the SHA-256 hash that you chose. Its source is in `src/OpenPackager.Msi/Native`.
- Only a DLL can set properties, so an MSI whose scripts use those two commands also contains a small helper, `ScriptHost.dll`. Its source is in `src/OpenPackager.Msi/Native`. The scripts run before setup makes changes, and later scripts can use the values as `[NAME]`.
- Drivers, certificates, scheduled tasks, firewall rules and accounts are installed by custom actions that call `pnputil`, `certutil`, `schtasks`, `netsh` and Windows PowerShell. Of these an MSIX can only contain firewall rules that allow connections for one program; the build says what it leaves out.
- Do not put passwords in a package. Use a property such as `[SERVICEPASSWORD]` and pass its value when installing. Service passwords typed into a project are also part of its recovery copy; the signing password is never saved.
- If the window stays blank in a virtual machine, set `OPENPACKAGER_SOFTWARE_RENDERING=1`.

## Web page

The source of the web page is in `site/`: plain HTML and CSS without a build step. `.github/workflows/pages.yml` publishes it.

## Licence

MIT. Built with [Avalonia](https://avaloniaui.net), [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit), the [.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet) and [LLamaSharp](https://github.com/SciSharp/LLamaSharp), all MIT.
