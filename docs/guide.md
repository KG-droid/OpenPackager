# Start here

## Your first package <!-- first -->

The quickest way in is the tour on the start page. It makes a small practice project and walks you through it. To package your own program:

1. On the start page, press **New project**.
2. Choose what to start from, and the folder your program runs from. The app finds the main program and fills in the name, manufacturer and version.
3. Choose MSI, MSIX or both, and press **Create project**.
4. Look through the pages on the left. **Files** and **Shortcuts** are already filled in.
5. Press **Build** at the top. The Build page lists anything that needs fixing first.

You can change everything later. Nothing is installed on your computer until you open a package yourself.

### MSI or MSIX?

- An **MSI** can do almost anything: services, drivers, registry keys, custom actions. Most companies install software with it. It does not have to be signed, although Windows warns about it when it is not.
- An **MSIX** installs and uninstalls more cleanly and can update itself. It has to be signed, and it cannot change things outside its own area as freely.
- If you are not sure, build both from one project and try each.

## Finding your way around <!-- window -->

- The switch at the top left shows the pages for MSI, for MSIX or for both. It only changes what you see, not what you build.
- A number next to a page says how much the package has of it. In a package you opened, pages with nothing in them are dimmed. A plus means the package also does it in a way that page cannot edit. The page then tells you where to look. Other tools have their own ways to add file types, firewall rules, tasks, COM classes and web shortcuts. Where OpenPackager understands them, they are in the lists like your own.
- A red dot marks a page with something to fix.
- The line at the bottom left says whether the package is ready. Press it to see every problem, and press a problem to go to it.
- A star next to the name means there are changes you have not saved. They are also copied as you work, so a crash does not lose them.
- Undo with Ctrl+Z, redo with Ctrl+Y, save with Ctrl+S, and press F5 to go to Build.

### Variables

Boxes with **{x}** at the end can hold text that is filled in later, such as the product name. Press **{x}** or Ctrl+Space, or type `[`. On the Build and Distribute pages, type `$` instead. A list opens with what works in that box. Keep typing to search it, choose with the arrow keys, and press Enter.

- The variable then stands in the text as one piece. Backspace removes all of it. Hold the mouse over it to see what it is.
- You can also type or paste one as it is saved: `[ProductName]`, or `${Name}` and `${Manufacturer}` on the Build page. Text that OpenPackager does not know stays as you typed it.
- Setup fills in `[...]` on the computer where it runs. `[%NAME]` is an environment variable there. To write a square bracket itself, type `[\[]` or `[\]]`.
- `${...}` is filled in while building. There, `${NAME}` can also be an environment variable, for example the number of a build on a server.
- An MSIX has no setup that could fill anything in. Only `[INSTALLDIR]` in a registry value works there.

### When something goes wrong

If an error happens that OpenPackager did not expect, it stays open and tells you. What you did last may be incomplete, so look at it before you save. **Copy details** puts everything about the error on the clipboard. The same details are in `errors.txt` in `%LOCALAPPDATA%\OpenPackager`. That file stays on your computer: OpenPackager never sends it anywhere.

Some errors cannot be survived. OpenPackager then says that it has to close. The start page offers your unsaved work the next time.

## Updating the app <!-- app-update -->

The start page tells you when there is a new version. **See what's new** opens its page on GitHub, where you download the setup. Run it and it replaces the old version. Your projects and the assistant's model stay.

The app asks GitHub once a day. To ask now, or to turn that off, press the version number at the bottom of the start page.

## Changing a package you already have <!-- edit -->

Press **Open** on the start page, or drop an MSI, MSIX or MST onto the window. Change what you need and save. Only what you changed is written.

- Saving removes the package's signature, because it no longer matches. Sign it again on the **Signing** page.
- Opening does not unpack the files. To get them, use **Extract all files** on the last page.
- To rebuild a package from scratch, use **Import an MSI** on the start page. It unpacks the files into a folder you choose and makes a project from the rest. It lists what could not be carried over.

If the MSI comes from another company, a transform is usually better than changing it. See the next topic.

## Making a transform <!-- transform -->

A transform (.mst) is a small file with your changes to somebody else's MSI. The MSI stays as it was, with its signature.

1. On the start page, press **New transform** and choose the MSI.
2. Change what you want. Properties, shortcuts and features are the usual ones.
3. Save. You get an .mst file.
4. Install both together: `msiexec /i package.msi TRANSFORMS=changes.mst`

To change an existing transform, open the .mst. The app asks for the MSI it belongs to.

If you would rather choose in the setup's own windows than look for the right properties, record the transform. If the vendor released a new version of the MSI, review the transform. Both have their own topic.

## Recording a transform <!-- record -->

On the start page, press **Record a transform from a setup's windows** and choose the MSI.

1. Press **Show the windows**. The setup opens as it would on somebody's computer.
2. Choose the options, the folder and the features you want, and fill in the boxes. Press **Install** at the end.
3. Back in the app you see what differs from the defaults. Clear what you do not want, and press **Create the transform**.
4. Check it in the editor and save it.

- Nothing is installed. The windows come from a temporary copy of the MSI that has no installation steps left. Small programs that belong to the windows themselves, such as one that checks a licence key, do run.
- Passwords start out cleared, because anyone who has a transform can read what is in it.
- Values that the setup worked out by itself also start out cleared. They may only be right for your computer.
- An MSI without windows of its own cannot be recorded. Neither can a setup .exe that asks its questions before it starts the MSI.

## Taking a transform to a new version <!-- review -->

A transform belongs to one version of an MSI. When the vendor releases the next one, open your transform and press **Review** on the last page, or press **Take a transform to a new version** on the start page.

Choose the MSI the transform was made for, the transform, and the new MSI. The app holds your changes against the vendor's:

- **Fits**: the vendor left it alone. Your change is taken over, also when the row has another name in the new MSI.
- **Needs a decision**: the vendor changed the same thing, or removed what you changed. You see how it was, yours and the new one. Keep yours, change it, or use the new one.
- **Left out**: it needs something that is no longer there, such as a shortcut to a file that is gone.

**New in this version** lists shortcuts, services, properties and requirements that did not exist when you made the transform.

When everything is decided, press **Save transform**. You get a new .mst for the new MSI. The old one stays as it is. If your transform adds files, their .cab file is copied along. Test the result before you use it.

## Releasing a new version <!-- update -->

1. Open the project and raise the version on the **General** page. An MSI only compares the first three numbers, so 1.2.3.4 and 1.2.3.5 count as the same.
2. Leave the upgrade code and the package identity as they are. They are how Windows knows it is the same product.
3. Choose the MSI you released before under **Previous version**. Every build then warns about files that an upgrade would not replace.
4. Press **Build**.

When an older version is installed, the setup wizard says so on its first page and again before it installs, for example "Contoso Notes 1.4.2 is already installed. Setup will update it to version 2.0.0."

If your files are in a mirrored directory, the build takes the folder as it is now and says what is new, changed or gone. To see what else changed, press **Compare** on the Build page.

## Installing without questions <!-- silent -->

These commands work for every MSI, and are what Intune and similar tools use.

- Install: `msiexec /i package.msi /qn`
- Install and keep a log: `msiexec /i package.msi /qn /l*v install.log`
- Set a property: `msiexec /i package.msi /qn SERVER=example.com`
- Remove: `msiexec /x package.msi /qn`

A setup .exe takes `/quiet`, `/passive`, `/uninstall`, `/log install.log` and properties in the same way. `/extras=all` or `/extras=none` decides about the optional prerequisites.

# Package

## General <!-- general -->

The basics: name, manufacturer, version and how the package installs.

- **Install for** decides whether everyone on the computer gets the program, which needs an administrator, or only the person who installs it.
- **Whoever installs it chooses** makes one MSI that does both. The setup wizard asks, right after its welcome page. For everyone, the program goes to Program Files and Windows asks for an administrator. For one person, it goes to their own folder and nobody is asked. An installed older version decides what is chosen at first, so that an update replaces it.
  - Services, values under HKEY_LOCAL_MACHINE, scheduled tasks and other things that need an administrator are left out when it is only for one person. A system variable becomes one of that person's own.
  - A silent installation cannot ask. Add `ALLUSERS=1` for everyone or `ALLUSERS=2 MSIINSTALLPERUSER=1` for one person. Without either, it follows the suggestion on this page. Use the same one for every update, or people end up with two copies.
- **Setup window** is either a plain progress window or the full wizard. **Design the setup wizard** takes you to its pages.
- **When a file is already installed** normally follows version numbers: a newer file replaces an older one. If your files' versions do not always go up, choose **Always replace**.
- **Upgrade code** and **Package identity** must stay the same for the life of the product. If they change, Windows installs a second copy instead of upgrading.
- **Comments** are shown with the program in the classic Programs and Features window. Without any, the description is used.
- **Product code** is under **More MSI settings**. Leave it empty: every build then gets a new one, which is what lets a new version replace the old one. Only fill it in when another tool needs a fixed code.
- **When a restart is needed** decides what happens when a file is in use and Windows can only finish after a restart. For Intune and similar tools, choose **Never restart**. The exit code 3010 still says that one is needed.
- **Previous version** is optional. It makes every build check that an upgrade from that MSI would work.

**Installed apps** decides what people can do with the program in Windows' settings. You can disable **Uninstall**, **Change** and **Repair**, or leave the program out of the list. This only takes the buttons away: `msiexec /x` and tools such as Intune can still remove the program.

A package that is too large for one MSI, which is about 2 GB, gets .cab files next to it. The build tells you. Keep them together.

## Logo <!-- logo -->

Press **Choose a picture**. A square PNG with a transparent background, 512 pixels or larger, works best. You can also choose your program to use its icon.

The app makes the MSI icon and every MSIX size from it and shows them all. To change one, select it and press **Replace this size**.

## Features <!-- features -->

Features are the parts people can tick in the setup wizard. One is enough for most packages, and then nobody sees them.

1. Press **Add feature** and give it a title.
2. Go to the files, services or shortcuts that belong to it and choose it under **Feature**.
3. Turn on the wizard on the **Setup wizard** page. Its page with features appears when there are at least two.

On the command line, `ADDLOCAL=ALL` installs all of them.

# Contents

## Files <!-- files -->

The folders on the left are places on the computer you install on. The one with the package icon is your program's own folder.

- Drop files and folders from Explorer onto the list, or press **Add files**.
- **Mirror directory**, under **Add folder**, keeps the package the same as a folder on your computer. New files are included at the next build and deleted ones are left out. Use it for your publish folder.
- **Add the files of a folder once** copies the list as it is now. Later changes in the folder are not picked up.
- **Another place** adds folders such as Program Files, AppData or Windows.
- Select a file to choose its feature, its permissions, and whether it stays when the program is removed.
- To let people change files in a folder, select it, press the lock above the folders, then **Change permissions**. A lock marks everything that has its own permissions.

- To take something out of the package, select it and press Delete, or right-click it. That works in every list in the app.
- Drag the line between the folders and the files to make either side wider. The app remembers it.

In a package you opened, you can take out just the files you need. Select them, with Ctrl or Shift for several, then right-click and choose **Extract**. The search box finds a file in any folder.

In an MSI made with Advanced Installer, the program's own folder (its Application Folder, `APPDIR`) is shown where it really goes, such as `Program Files\Contoso\App`. A custom action of the package decides that place, so change it on the Custom actions page, in `SET_APPDIR`. When you import the package into a project, it becomes an ordinary folder. If the place depends on the computer, the folder keeps the name it has in the package. InstallShield and WiX sometimes list one folder twice, one inside the other. The app shows those as one.

## Junctions and symlinks <!-- links -->

A link shows a folder or file in a second place, without a copy. A common use: a program insists on keeping its data in Program Files, and you want it in ProgramData or on another drive. MSI only.

1. Press **Add link** and choose the kind. A **folder junction** works with almost every program, for folders on the same computer. A **symbolic link** to a folder can also lead to a network share. The third kind is for one file.
2. Under **In the folder** and **Name**, say where the link goes, such as `Data` in the install folder.
3. Under **Leads to**, enter the real place, such as `[CommonAppDataFolder]Contoso\Data` or `D:\Data`. Type `[` to choose a variable. A symbolic link can also be relative, such as `..\Data`.

- Setup makes the folder that a link leads to if it is missing. It never makes a file.
- An older link and an empty folder are replaced. A folder with files in the link's place stops the installation with a message, and nothing is deleted. Choose **Install without the link if its place is taken** to go on instead.
- An uninstall removes the link and leaves everything it leads to. Only files that belong to the package itself are removed.
- If the installation fails, the links from before are put back.
- To install files through a link, put them in a folder with the name of the link on the Files page.
- Windows only lets administrators make symbolic links, so a package for one user is better off with a junction.

## Fonts <!-- fonts -->

Adds fonts for every program on the computer. Choose .ttf, .otf, .ttc or .fon files. They go into the Fonts folder of Windows and are registered, so they work without a restart. An uninstall removes them again, unless you choose **Keep it when uninstalling**.

- A font that only your own program uses is better off as an ordinary file next to it.
- In an MSIX, the fonts belong to the first application, and other programs can use them while the package is installed. Fonts in the old .fon format are left out.
- Many fonts may not be passed on. Check the licence.

## Registry <!-- registry -->

Choose a root and a key on the left, then press **Add value**. If you already have the values on your computer, export them with Registry Editor and press **Import**, or drop the .reg file on the page.

- A value can contain variables such as `[INSTALLDIR]`. Type `[` to choose one. Setup replaces it with the real folder.
- HKEY_CURRENT_USER only reaches the person who installs. For everyone, use HKEY_LOCAL_MACHINE.
- **Keep when uninstalling** leaves the value behind on purpose.

## Shortcuts <!-- shortcuts -->

Press **Add shortcut**, choose where it goes under **Place** and what it starts under **Opens**. To open a web page or a file that is not in the package, type it under **Or opens this instead**. Both that and the arguments can contain variables, for example `https://[SERVER]/start`.

To start your program when people sign in, press **Start when people sign in**. It adds a shortcut to the Startup folder. People can turn it off in Task Manager. If the program needs administrator rights, or should start without anyone signed in, use **Scheduled tasks** or **Services** instead.

These are for the MSI. An MSIX gets its Start menu entry from the **Applications** page.

## File types and links <!-- associations -->

Makes your program open certain documents or web links.

- For documents, press **Add file type** and type the extension without the dot. `%1` in the arguments stands for the file.
- For links such as `myapp:something`, press **Add link type** and type the part before the colon.
- **Icon** is the program's own unless you choose another file. A file can have several icons, which are numbered from 0.

In an MSI you opened, file types are in the list whether the package keeps them in the tables of Windows Installer or in the registry, and changes go back to the same place. What the package has beyond the fields, such as **Print** in the right-click menu or an icon inside the package, stays, and is named below them. **Import** turns them into ordinary file types of the project.

Windows lets people choose their own default program, so yours may be offered instead of opening straight away.

# System

## Services <!-- services -->

For programs that run in the background. The program has to be made as a Windows service. An ordinary program does not start as one.

- **Start after installing** and **Stop before removing** are what you want in nearly every case.
- For a service that runs under its own account, put a property such as `[SERVICEPASSWORD]` in the password box and give its value when you install. A password typed here can be read by anyone who has the package.

## Environment variables <!-- environment -->

Press **Add variable**, or **Add install folder to PATH** so that people can start your program from a terminal. Terminals that are already open do not see a change until they are opened again.

## Scheduled tasks <!-- tasks -->

Programs that Windows starts at set times or when somebody signs in. Choose the program, then when it runs. As with services, give a password as a property and not as text.

If you already have the task on a computer, right-click it in Task Scheduler and choose **Export**. Then press **Import** here and choose the .xml file. OpenPackager picks the program from your package when it has one of that name, and tells you what it could not take over.

In an MSI you opened, tasks added by a `schtasks` command are in the list too. Those added by a script stay on the **Custom actions** page.

## Certificates <!-- certificates -->

Adds certificates to the computer, for example so that it trusts your company's own programs. Be careful with Trusted Root: the computer then trusts everything that certificate signs.

## Drivers <!-- drivers -->

Choose the .inf file of the driver. Everything in its folder is packaged with it. Windows refuses drivers that are not signed, so test on a computer other than the one you develop on.

## Firewall rules <!-- firewall -->

Press **Add rule** and choose the program. Name the port if you know it, and only allow the networks you need. A rule for all ports on public networks is rarely right.

In an MSI you opened, the list includes rules made with WiX and rules added by a `netsh` command. They stay as they are until you change one. A changed rule is added the way OpenPackager does it.

## Browser extensions <!-- extensions -->

Lets Google Chrome and Microsoft Edge install an extension by themselves, through the policy that administrators use for this. Paste the address of the extension's page in the Chrome Web Store or Edge Add-ons. The name and the ID come from it, and updates come from the store.

To find that page, press **Find in a store**, type a name and choose the store. It opens in your browser. Copy the address of the extension there and come back: it is added for you. The stores do not let other programs search them, so this cannot happen inside the app.

- **People can turn it off** leaves the choice to them. Otherwise the browser greys out the switch.
- **A file in this package** is for extensions that are in no store. Choose the .crx file. It stays on the computer, and a new version of your package brings the new version of the extension.
- On computers that no organization manages, each browser only takes extensions from its own store this way, and none from a file. Managed means joined to a domain or Entra ID, or enrolled in a tool such as Intune.
- The browser reads its policies when it starts and now and then in between, so the extension appears a little later. Look at `chrome://policy` or `edge://policy` when it does not.
- An MSIX cannot do this.

## COM libraries <!-- com -->

For .dll, .ocx and .tlb files that other programs use through COM, and for programs that work as a COM server. Without this, people would run `regsvr32` or `regasm` by hand.

1. Press **Add** and choose the file. It has to be on the **Files** page already.
2. Press **See what it registers** to check that the app can read it.

- **By the package** is the better way. The build reads what the file registers and puts it into the MSI, so Windows Installer can repair and remove it.
- **By the file itself** runs the file's own registration during setup. Use it when the build says that it could not read the file, for example because it needs other libraries.

In an MSI you opened, libraries that the package registers through its tables are in the list, with their classes. When you import such a package, the classes go to the **Registry** page, because reading them again would mean running the library.
- Choose the 32-bit or 64-bit version of the library that the programs using it need.
- An MSIX does this differently. Add a COM server on the **Manifest** page.

## Users and groups <!-- users -->

Creates accounts on the computer itself, not in your company's directory. Keep a property such as `[USERPASSWORD]` in the password box and pass the value when you install. Think twice before you choose to delete an account when uninstalling: its files stay, but nobody can sign in as it.

## Permissions <!-- permissions -->

Says who can open, change or run a file, folder, registry key or service.

The usual reason is a program that writes to its own folder, which ordinary users may not do. Press **Add permission**, or do it on the Files page. Choose the folder, and let Users change it. Give access to one data folder, not to the whole install folder, because anyone who can change the program can replace it.

Leave **Keep the permissions Windows normally gives** on, unless you want to list everyone yourself.

# Setup behavior

## Setup wizard <!-- setup-ui -->

The windows people see when they open the MSI. Press **Turn on the wizard** to start.

- Choose a page on the left to see it as people will. Change its texts next to the preview.
- **Add a page** makes a page of your own. Add text boxes, check boxes, options or a list to it.
- The answer to each question goes into a property. Use it anywhere as `[PROPERTYNAME]`, for example in a registry value, or in a condition.
- Under **When to show it** you can show a page only if an earlier answer needs it.
- **Look and buttons** has the colour, the pictures and the text on the buttons.

When a package is installed without questions, nobody sees these pages. Give the answers as properties on the command line.

## Languages <!-- languages -->

One MSI can hold several languages, and Windows shows the one the user has. Press **Add a language**. The standard texts are already translated for ten languages. You translate your own: the product name, the questions and the messages.

## Requirements <!-- requirements -->

Checks the computer before anything is installed, and stops with your message if it does not fit.

- **Common requirements** has the usual ones, such as a Windows version or an administrator.
- Press the button next to a condition to build it step by step.
- **Registry searches** look for something in the registry and keep what they find in a property, which a condition can then use.

To install what is missing instead of stopping, use **Prerequisites**.

## Close while installing <!-- closing -->

Windows cannot replace a file that a program is using. It then waits for a restart. List the programs and services that use your files, and they are out of the way until the installation has finished.

- **A program** is asked to close, as if its window were closed. After half a minute it is ended, and unsaved work in it is lost.
- **Keep it from being opened** also stops people from opening it again too early. Whoever tries sees a message that it is being updated, and the program opens by itself afterwards.
- **A service** is stopped, together with the ones that need it. When it is also disabled, nothing can start it in between. Afterwards it starts the way it did before, and runs again if it was running.
- **Also when uninstalling** does the same when the package is removed.

Everything is put back when the installation has finished, and also when it fails, is cancelled or is cut off. If the computer is turned off in the middle, a scheduled task puts it back when Windows starts.

Together with the **User warning**, people are asked first: the message appears when one of the programs is open, and the programs are closed once they agree. When none is open, the installation starts without a message.

- It works for installations with and without windows, and needs administrator rights.
- To keep a program closed, Windows is told to start something else in its place, with the registry key *Image File Execution Options*. Security software may ask about that. Say yes for your own packages, or turn off **Keep it from being opened**.
- Programs that Windows or the installation itself needs, such as Explorer, cannot be closed.

## User warning <!-- warning -->

Tools such as Intune install an MSI in the background, as SYSTEM. If that would cut off a call or close a program, warn the person at the computer first. The message appears before anything changes, and they can go ahead or delay it.

1. Press **Warn people first** and write the message. Select some text to make it bold or italic, or to give it another size or colour. You see it as it will look.
2. Set how many **minutes** there are to answer, and whether people can **delay it until later the same day**, and on how many days in a row. Otherwise there is only the countdown.
3. Under **Programs it affects**, name programs such as `teams.exe`. The message shows the ones that are running. It can stay away when none is, and close them when the installation starts.
4. Under **Look**, choose your company's logo and a colour. **Company look** remembers them for the next warning. The **app logo** beside the name is the logo of the package, unless you choose another one here.
5. Look at the preview, or press **Try it** to see the real message in the corner of your screen.

The message looks the same as the one of Suite Creator, so with the same logo and colour people see one message from your organisation, whichever tool made the package.

**Later** opens a clock to choose a later time on the same day, but never another day. The MSI then ends with exit code 1602 and keeps a copy of itself on the computer. A scheduled task named `OpenPackager\` and the product starts it again at that time, and the message comes back.

The next day they can delay it again, until the number of days runs out. The days count from the first message, whether people delay it, ignore it or turn the computer off while it is open. The first day is kept in the registry of the computer, under `HKEY_LOCAL_MACHINE\SOFTWARE\OpenPackager\Delayed`, where only administrators can change it. Pointing at **Later** shows how many are left, and on the last day **Later** first says that it is the last. After that day, only the countdown is left, and the installation also goes ahead when nobody can answer, whatever you chose for that.

If nobody answers, **When the time is up** decides. The installation starts, or it stops and people are asked again another time, as long as there are days left. Ending the message in Task Manager counts as no answer too, and gains nobody extra days. If people cannot delay it at all and the installation stops when the time is up, nothing ever forces it. A message that was cut off when the computer was turned off comes back at the next try, and if it had been delayed before, a minute after someone signs in.

**When nobody can answer** says what to do when nobody is signed in, the screen is locked or Windows is still being set up. **Stop, and try again later** also ends with 1602, and leaves the next try to the tool that started the MSI.

With Intune:

- The install command stays the same: `msiexec /i "Product.msi" /qn`.
- 1602 counts as a failed installation at first, so the app can show as failed while someone delays it. Intune tries again by itself, and finds the program at a later check once it is installed.
- A try before the chosen time ends at once, without another message.

Good to know:

- The message only appears when the MSI runs as SYSTEM and without its own windows. To test it for real, use Intune or a scheduled task that runs as SYSTEM.
- The colours to choose from are easy to see on both a light and a dark message. You can still type your company's exact colour under **Look**.
- It needs 64-bit Windows. On 32-bit Windows the installation starts without a message.
- Your own text can be in any language. The buttons and the countdown are in English.
- Windows installs one MSI at a time, so others wait while the message is open. Keep the time short.
- A delayed installation never restarts the computer, even if the package asks for it.

## Prerequisites <!-- prerequisites -->

What your program needs first, such as .NET or the Visual C++ runtime. An MSI cannot install another MSI, so the app makes a setup .exe that checks, installs what is missing, and then installs your MSI.

1. Turn on **Also create a setup .exe that contains the MSI**.
2. Under **Add .NET, Visual C++ and others**, choose what you need.
3. For something of your own, press **Add your own**. Say how to tell that it is installed, and where the installer comes from.

The installer can be downloaded, be inside the setup .exe, or lie next to it. Next to it suits very large files, and people who do not need them can leave them out.

**Let people choose whether to install it** gives it a check box that shows its size.

When you import an MSI from Advanced Installer, its prerequisites come along, with the installers that are inside the MSI. The notes at the end of the import say when something about one is still missing.

## Properties <!-- properties -->

Properties are named values that setup uses. A name in capitals can be set on the command line, as in `SERVER=example.com`.

- **Common properties** lists what Windows Installer itself knows, with an explanation of each.
- Turn on **Pass to the part of setup that makes changes** when a custom action needs the value.
- Turn on **Keep the value out of log files** for passwords.

## Custom actions <!-- actions -->

Extra steps for what the other pages cannot do. Look there first: Windows undoes what they do when setup fails, and it cannot do that for a custom action.

- **What it does** can run a program or a PowerShell script, set a property or call a library.
- **When** and **Position** say at which point it runs.
- Steps that change the computer have to run during the part that makes changes. Turn on **Run as Local System** if they need full rights.
- A script reads a property with `Get-MsiProperty NAME` and sets one with `Set-MsiProperty NAME value`. **Read a property** and **Set a property** write that for you.
- **Only if** limits it, for example to the first installation. The button next to it helps you write the condition.

If a script fails, make a log and open it with **Find out why an installation failed** on the start page.

## Tables <!-- tables -->

The database inside the MSI, for those who know it. You rarely need it. In a project, your changes here are made again on every build. In a package you opened, they are saved with it.

**Search all tables** finds a word anywhere in the database. Click a match to go to its row.

# MSIX

## Applications <!-- applications -->

The programs people can start from the MSIX. Each gets an entry in the Start menu. **Add from shortcuts** makes them from the shortcuts of the MSI. **Start when the user signs in** does what it says. With a **Command name**, people can also start the program from a terminal.

An MSIX made with Advanced Installer often starts its programs through a launcher, `AI_STUBS\AiStub.exe`. For such an application the page shows what the launcher is set to do: the real program, its arguments and start folder, and the scripts and fixups that come with it. A setting the app does not know is shown the way the package has it. The launcher keeps most settings as registry values, so **Change in the registry** takes you there. OpenPackager reads only the settings, and never adds this launcher to your packages.

## Fixups <!-- fixups -->

Some programs break a rule of MSIX: they save files next to themselves, expect to start in their own folder, or ask for more of the registry than Windows allows. A fixup changes what the program gets from Windows, and the program itself stays as it is.

**Suggest fixups** looks at what is in the package and adds what the program probably needs. You can also add one yourself and choose what goes wrong:

| What goes wrong | What the fixup does |
| --- | --- |
| It cannot save files in its folder | Gives each user a copy of the files you name, such as `*.log; *.ini`, in AppData |
| It starts in the wrong folder | Starts it in its own folder, or one you choose. Any other fixup does this too |
| It does not find its libraries | Lets it find every DLL in the package, whichever folder it is in |
| It has trouble with the registry | Asks for less on the program's behalf, pretends that deleting worked, or hides a key |
| It misses an environment variable | Sets one, only for this program |

Fixups use Microsoft's Package Support Framework, which comes with OpenPackager. Its launcher starts the program, so the manifest shows `PsfLauncher64.exe` or `PsfLauncher32.exe` instead. The build writes its `config.json`.

When you open an MSIX that already has fixups, you see them here and can change them. If one has something that this page does not know, such as a script, the page says so and saving leaves all of them as they are.

- The program must be an `.exe` for Intel processors. The framework has no version for ARM.
- A program for the command line no longer writes to the window it was started from, because the launcher starts it.
- Test the program after you add a fixup, and remove those that it does not need.

## Capabilities <!-- capabilities -->

What the MSIX declares that it needs. Programs made for the desktop already have full access, so most packages need nothing here.

## Manifest <!-- manifest -->

The file that describes the MSIX to Windows. Most of it comes from the other pages, and the **Builder** shows it as a list of parts with their settings.

- Select a part to see its settings. Values that come from another page have a **Change** button that takes you there.
- **Add** lists what can go into the selected part: entries in the right-click menu, COM servers, web links that open the program, sharing, packages it needs, folders with libraries and more.
- A blue dot marks what you changed here. A red dot marks a mistake, and the message is next to the setting.
- **Remove my changes** goes back to what the other pages make.

Your changes stay when you change the project later, such as its version or its programs. If a part they belong to disappears, the build leaves them out and tells you.

**Add something else as XML** takes an example from Microsoft's website, for anything the builder does not list. **XML** shows the whole file as text, and you can change it there too. Press **Apply changes** afterwards.

# Finish

## Signing <!-- signing -->

A signature tells Windows who made the package. An MSIX does not install without one. An MSI does, with a warning.

- **To try an MSIX yourself**, sign with a test certificate made on this computer, and press **Trust it on this computer**. It takes one approval by an administrator.
- **To give it to others**, use a certificate from a certificate authority or from your company. Choose the file or one from the Windows store. The file's password is never saved.
- Keep the timestamp server filled in. Without it, the signature stops working when the certificate expires.
- For an MSIX, the publisher must be the same as the certificate's subject. **Use its subject as MSIX publisher** does that.

If SignTool is missing, press **Download from nuget.org**. It comes from Microsoft and is free.

## Build <!-- build -->

Choose what to create and where, then press **Build**. Type `$` in the file name or the folder to insert the product name, version or architecture, for example to give every version its own folder.

- **Problems** lists what is wrong. Errors stop the build. Warnings do not, but read them once. Press one to go to it.
- **Test** installs the package in Windows Sandbox or in your own Hyper-V virtual machine, not on this computer. Try this before you give a package to anyone.
- **Compare** shows what changed since another version.
- In a package you opened, this page is called Check and save. It can also check the tables, extract the files and turn the package into a project.

To build without the app, for example on a build server, use the command line: `opkg build project.opkg`

## Distribute <!-- distribute -->

What you need to get the finished package to people. Build it first.

- **Microsoft Intune**: press **Create .intunewin** and upload the file. The page shows the commands and the detection rule to fill in there.
- **Automatic updates**, for an MSIX: say where the files will be, and press **Create .appinstaller**. People open that file, and Windows then looks for new versions by itself.
- **winget**: creates the manifest for `winget install`. The package has to be on the web first.

# Tools

## Packaging assistant <!-- assistant -->

Tell it in your own words what your program needs. It looks at the files, asks what it needs to know, and fills in a project. It is a language model that runs on your computer, so nothing you type leaves it. It only helps with packages. You choose the model once, also when it is a file of your own. From then on the assistant starts without asking. **Change model** lets you choose another.

- It is an extra of the setup of this app. If you left it out, the page offers to download it.
- A short sentence works best, one or two wishes at a time. It says so when it skipped something.
- It can be wrong. Look at the project before you build.

### Asking about an open package

**Assistant** at the top right opens it beside the page, for a project, an MSI, a transform or an MSIX. Ask what is in the package, how to install it silently or what a part of it does, or say what should be different.

- It shows each change and waits for **Apply**. **Undo** takes it back.
- It can change the name, publisher, version and description, and add or remove shortcuts, services, file types, firewall rules, environment variables, registry values and properties. It can remove scheduled tasks and custom actions, disable the buttons in Installed apps and turn on the user warning. What does not exist in an MSIX is left out there.
- It does not add files. Drop them on the Files page.
- In a large package it reads the entries that your words match, so name what you mean.

## Capturing an installer <!-- capture -->

Turns any setup program into a project. The app looks at the computer before and after it runs, and collects the difference.

1. Choose where to run it. **Windows Sandbox** is best for most. Use **My Hyper-V virtual machine** for a setup that restarts Windows. **This computer** really installs it here.
2. Choose the setup program and press **Start capturing**.
3. Install the program, and start it once if it sets things up then. Press **The installation is finished**.
4. Clear what does not belong to it, and press **Create project**. A virtual machine stays on until then, because it has the files. Afterwards it goes back to how it was, and the app tells you.

If the program already comes as an MSI, do not capture it. Import it or make a transform. Drivers and licences tied to one computer do not capture well.

## Comparing packages <!-- compare -->

Choose an older and a newer version, as an MSI, an MSIX or a project. You see what was added, removed and changed. **Save list** keeps it as a file.

## Company look <!-- company -->

The logo and the colour that a **User warning** shows, so that you choose them once.

**For you:** choose them here. A warning takes them when you turn it on, and you can still change them there. Projects you made before stay as they are.

**For everyone in your company:**

1. Choose the logo and the colour, and press **Save the file for everyone**. The logo is inside the file.
2. Put `company.json` into the folder that OpenPackager is installed in, usually `C:\Program Files\OpenPackager`. A tool such as Intune can do that on every computer.
3. Open a project with a warning. The logo and the colour now say that your administrator has set them.

Good to know:

- The file counts for every project that is built there, also with `opkg` on the command line. The projects themselves do not change.
- An MSI that you open and edit keeps the look it has. Turn its warning off and on again to give it the company's.
- To leave the logo or the colour open, take that line out of the file.
- Updates of OpenPackager leave the file alone.

## Finding out why an installation failed <!-- log -->

1. Make a log: `msiexec /i package.msi /l*v install.log`
2. Press **Open a log**, or drop the file onto the window.

The page shows the step that failed, what the error usually means and what to try. **Show it in the log** goes to the line.

## Testing a package <!-- sandbox -->

Press **Test** on the Build page and choose where to install the package. Afterwards you see whether it worked, and the program stays there so that you can try it. **Uninstall** on the desktop there removes an MSI again.

**Windows Sandbox** is a clean Windows in a window. When you close it, everything in it is gone. It needs Windows Pro, Enterprise or Education. The app offers to turn it on, and Windows has to restart once.

**My Hyper-V virtual machine** is for another version of Windows, or for one that is set up like your users' computers.

1. Choose the machine and the checkpoint to start from. Everything done in the machine since that checkpoint is lost. **As it is now** makes a checkpoint first.
2. Windows asks for administrator rights, and then for the user name and password of an administrator in the machine. OpenPackager does not keep the password. If it is not accepted, you can try again.
3. For an MSIX, or when you show the setup windows, sign in to the machine as that user.
4. Try the program. Then press **Put the machine back** at the bottom of the window. **Keep it** leaves the program installed.

**When the account has no password**, Windows normally refuses it from outside the machine. Turn on **I sign in to the machine myself**:

1. Sign in to Windows in the machine's window. If that is refused, turn off **View > Enhanced session** there.
2. Open **Connect OpenPackager** on the desktop there, and allow it.

This makes an administrator in the machine for this one time. It goes away when the machine is put back, or when you press **Keep it**.

**Stop the machine afterwards** saves the machine and stops it. Without it, a machine that was running before keeps running.

If you close OpenPackager, the machine goes back by itself.
