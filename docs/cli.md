# The opkg command line

`opkg` does what the app does, for scripts and build servers. It needs Windows. Some commands need more, and say so below.

- [How it works](#how-it-works)
- Projects: [new](#new), [build](#build), [validate](#validate), [assist](#assist), [capture](#capture)
- Packages: [info](#info), [ask](#ask), [extract](#extract), [convert](#convert), [check](#check), [compare](#compare)
- Testing: [test](#test), [log](#log)
- Distribution: [intune](#intune), [winget](#winget), [appinstaller](#appinstaller)
- MSI tables and transforms: [tables](#tables), [query](#query), [set](#set), [transform](#transform)
- Signing: [sign](#sign), [cert](#cert), [trust](#trust), [tools](#tools)
- [On a build server](#on-a-build-server)

## How it works

```
opkg <command> <files> [--option value]
```

Options can stand anywhere after the command. An option that `opkg` does not know is an error. Put a value with spaces in quotes.

| Exit code | Meaning |
| --- | --- |
| 0 | It worked |
| 1 | It failed, was cancelled, or found errors |
| 2 | The command was written wrongly |

Errors go to the error output, everything else to the normal output. `opkg help` shows a short overview.

## Projects

### new

Creates a project. It does not replace an existing one.

```
opkg new Contoso.opkg --name "Contoso Desk" --manufacturer Contoso --from publish --exe Contoso.exe
```

| Option | Meaning |
| --- | --- |
| `--name` | The product's name. Without it, the name of the project file |
| `--manufacturer` | Who makes it. Without it, your Windows user name |
| `--from` | The folder with the program. It is mirrored: all its files and subfolders are packaged, as they are at each build |
| `--exe` | The main program, relative to that folder. It gets a Start menu entry |
| `--template` | `desktop` (the default), `service`, `tool`, `driver`, or the name of a template you saved in the app |
| `--inf` | For the driver template: the `.inf` file, relative to the folder |

```
opkg new Agent.opkg --template service --from publish --exe Agent.exe
opkg new Printer.opkg --template driver --from driver --inf printer.inf
```

### build

Builds the MSI, the MSIX or both, and the setup `.exe` when the project has one.

```
opkg build Contoso.opkg --version 2.4.0 --out artifacts
```

| Option | Meaning |
| --- | --- |
| `--msi`, `--msix` | Build only this format. Without them, what the project says |
| `--out` | Where the packages go. Without it, the project's output folder |
| `--version` | Use this version instead of the project's |
| `--var NAME=VALUE` | Sets a variable that paths in the project use as `${NAME}`. Can be given several times |
| `--no-sign` | Leave the packages unsigned |

For each mirrored directory it lists what is new, changed or gone since the last build on this computer. This is only for your information: a build always takes the directory as it is now.

An MSI cannot be larger than 2 GB. When the files take more than that, the build puts them into `.cab` files next to the MSI and says so. Keep them together. A setup `.exe` contains the MSI and its `.cab` files, up to 4 GB. No single file in an MSI can be 2 GB or larger.

The setup `.exe` takes `/quiet`, `/passive`, `/uninstall`, `/log <file>` and `NAME=VALUE` for MSI properties. `/extras=all` and `/extras=none` choose the optional prerequisites, otherwise it installs those that are chosen at first.

When the project signs with a `.pfx` file, its password comes from the environment variable `OPENPACKAGER_PFX_PASSWORD`.

### validate

Lists problems in a project without building it. The exit code is 1 when there are errors. Warnings alone give 0.

```
opkg validate Contoso.opkg
```

It takes `--var` too, and it also lists what changed in mirrored directories since the last build.

### assist

Creates a project from a description in your own words. A language model on your computer turns the words into a plan. Nothing is sent anywhere.

```
opkg assist publish Contoso.opkg --download
```

It says what it found, asks for what is missing, and takes in what you type. An empty line creates the project.

For one step without a conversation:

```
opkg assist publish Contoso.opkg --say "Contoso Desk by Contoso. MSI only, with a desktop shortcut. It opens .cdoc files."
```

| Option | Meaning |
| --- | --- |
| `--say` | The whole description. No questions are asked |
| `--model` | The name of a known model, or your own `.gguf` file |
| `--download` | Download the model if it is not there yet. It takes a few gigabytes, once |

It only talks about the package. For anything else it says so and changes nothing.

| Model | Download | Memory | License |
|---|---|---|---|
| `granite` (Granite 4.2 3B, IBM), the default | 2.2 GB | 6 GB | Apache 2.0 |
| `qwen` (Qwen3.5 4B, Alibaba) | 3.0 GB | 8 GB | Apache 2.0 |

The assistant only talks about the package. It declines anything else.

Look through the project before you build it. A small model can misunderstand you.

### capture

Runs any setup program and turns what it changed into a project. The safest way is Windows Sandbox:

```
opkg capture run setup.exe captured --sandbox
```

Install the program in the sandbox, then press Enter. With `--args`, the setup runs on its own and nothing has to be pressed:

```
opkg capture run setup.exe captured --sandbox --args "/quiet"
```

In your own Hyper-V machine:

```
opkg capture run setup.exe captured --vm "Clean Windows 11" --checkpoint Fresh
```

| Option | Meaning |
| --- | --- |
| `--sandbox` | Use Windows Sandbox. It has to be turned on in Windows |
| `--vm` | Use this Hyper-V machine. Windows asks for administrator rights, and for an administrator of the machine |
| `--checkpoint` | Start the machine from this checkpoint |
| `--sign-in-myself` | Sign in at the machine's screen instead, for an account without a password |
| `--turn-off` | Stop the machine afterwards, also when it was running before |
| `--args` | Arguments that make the setup install without questions |
| `--whole-folder` | Give the setup the other files in its folder too |
| `--skip` | On this computer: do not look into this folder. Can be given several times. Saves time when you have a folder with very many files |

**Without `--sandbox` or `--vm`, the setup really installs on this computer.** Run it as administrator, and close other programs first. For a setup that you want to start yourself, or that restarts Windows, use two steps:

```
opkg capture start
opkg capture finish captured
```

## Packages

These work with MSI and MSIX files and do not change them.

### info

Shows the name, version, identifiers and how much is in the package. When a program in an MSIX starts through Advanced Installer's launcher, it also shows what the launcher is set to do.

```
opkg info Contoso.msi
```

### ask

Asks the language model on this computer about a package or project, or tells it what should be different.

```
opkg ask Contoso.msi --say "Which services does it have?"
opkg ask Contoso.msi --say "Add a desktop shortcut for Contoso.exe" --apply --out Changed.msi
opkg ask Contoso.msi
```

Without `--say` you type one line after the other, and it asks before each change. With `--say` nothing changes unless you add `--apply`. `--out` writes to another file.

| Option | Meaning |
| --- | --- |
| `--say "text"` | One question or wish |
| `--apply` | Make the change |
| `--out <file>` | Save there instead of over the original |
| `--model <name or .gguf>` | The model to use |
| `--download` | Get the model when it is not on this computer |

A small model can misunderstand you. Look at what it printed before you use the package.

### extract

Unpacks the files into the folders they would be installed to.

```
opkg extract Contoso.msi files
```

### convert

Turns an MSI from any tool into a project with its files next to it. It prints what could not be carried over.

```
opkg convert Contoso.msi ContosoProject
```

### check

Looks for structural problems in an MSI, such as rows that point at nothing. The exit code is 1 when there are errors.

```
opkg check Contoso.msi
```

### compare

Lists what changed between two MSIs, two MSIX files or two projects.

```
opkg compare Contoso-2.3.msi Contoso-2.4.msi
```

The exit code is 0 whether or not something changed.

## Testing

### test

Installs a package in Windows Sandbox, or in your own Hyper-V machine, and explains the result. The exit code is 1 when the installation failed.

```
opkg test Contoso.msi --args "MODE=quiet"
opkg test Contoso.msi --vm "Clean Windows 11" --checkpoint Fresh
```

| Option | Meaning |
| --- | --- |
| `--show` | Show the setup instead of installing silently |
| `--args` | Properties for the MSI |
| `--no-network` | Give the sandbox no network |
| `--vm` | Use this Hyper-V machine. Windows asks for administrator rights, and for an administrator of the machine |
| `--checkpoint` | Start the machine from this checkpoint. Without it, the machine is used as it is |
| `--sign-in-myself` | Sign in at the machine's screen instead, for an account without a password |
| `--turn-off` | Stop the machine afterwards, also when it was running before |
| `--keep` | Leave the package installed in the machine. Otherwise the machine goes back to how it was |
| `--transform` | Install with this `.mst` |
| `--prepare` | Only write the files for the test into this folder, with a `.wsb` file to open later |

### log

Finds the step that went wrong in a Windows Installer log and explains it. The exit code is 1 when the installation failed.

```
msiexec /i Contoso.msi /l*v install.log
opkg log install.log
```

## Distribution

### intune

Creates the `.intunewin` file and prints the install command, the uninstall command and the detection rule to fill in.

```
opkg intune Contoso.msi --args "MODE=quiet"
```

It takes an MSI or a setup `.exe` made by OpenPackager. `--out` says where the file goes.

### winget

Creates a winget manifest.

```
opkg winget Contoso.msi --id Contoso.Desk --url https://example.com/Contoso.msi --license MIT --description "Opens Contoso documents"
```

`--url` is where people will download the package. `--out` is the folder for the manifest, normally `winget`.

### appinstaller

Creates the file that lets Windows keep an MSIX up to date.

```
opkg appinstaller Contoso.msix --location https://example.com/contoso
```

Put the MSIX and the `.appinstaller` file at that address. `--location` can also be a share such as `\\server\apps`.

## MSI tables and transforms

### tables

Lists the tables with their number of rows, or shows one table. The columns are separated by tabs.

```
opkg tables Contoso.msi
opkg tables Contoso.msi Property
```

### query

Runs a query in the SQL of Windows Installer. Names stand in backquotes, so use single quotes around the query in PowerShell.

```
opkg query Contoso.msi 'SELECT `File`, `Version` FROM `File`'
```

### set

Changes properties. An empty value removes the property.

```
opkg set Contoso.msi MODE=quiet HELPURL=
```

**This changes the MSI itself.** With `--out` it writes another file instead. When that is an `.mst`, you get a transform and the MSI stays as it is:

```
opkg set Contoso.msi MODE=quiet --out Contoso.mst
```

### transform

Creates a transform from two MSIs, or applies one:

```
opkg transform create Contoso.msi Changed.msi Contoso.mst
opkg transform apply Contoso.msi Contoso.mst Customized.msi
```

## Signing

Signing uses Microsoft's SignTool. If it is not on the computer, get it with [`opkg tools install`](#tools).

### sign

Signs an MSI, an MSIX or an `.exe`.

```
opkg sign Contoso.msix --thumbprint 0123456789ABCDEF0123456789ABCDEF01234567
```

| Option | Meaning |
| --- | --- |
| `--pfx` | Sign with this file. Its password comes from `OPENPACKAGER_PFX_PASSWORD` |
| `--thumbprint` | Sign with this certificate from the Windows certificate store |
| `--self-signed` | Sign with a test certificate made on this computer. Only for testing |
| `--timestamp` | The timestamp server. Without it, `http://timestamp.digicert.com` |

### cert

Creates a test certificate: a `.pfx` file to sign with, and a `.cer` file that other computers can trust.

```
opkg cert "CN=Contoso" test.pfx --password "choose one"
```

### trust

Lets this computer install MSIX packages that were signed with `--self-signed`. Windows asks for administrator rights.

```
opkg trust "CN=Contoso"
opkg trust "CN=Contoso" --remove
```

### tools

Downloads SignTool from Microsoft's package on nuget.org.

```
opkg tools install
```

## On a build server

This GitHub Actions job builds and signs a package. The certificate and its password are secrets of the repository.

```yaml
jobs:
  package:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v6
      - run: dotnet publish src/Contoso -c Release -o publish
      - run: |
          [IO.File]::WriteAllBytes("$env:RUNNER_TEMP\sign.pfx", [Convert]::FromBase64String($env:PFX))
          opkg validate Contoso.opkg
          if ($LASTEXITCODE) { exit $LASTEXITCODE }
          opkg build Contoso.opkg --version "1.0.$env:GITHUB_RUN_NUMBER" --out artifacts --var "CERT=$env:RUNNER_TEMP\sign.pfx"
        env:
          PFX: ${{ secrets.PFX }}
          OPENPACKAGER_PFX_PASSWORD: ${{ secrets.PFX_PASSWORD }}
      - uses: actions/upload-artifact@v6
        with:
          path: artifacts
```

For this, `opkg.exe` has to be on the path, and the project's certificate file has to be `${CERT}`.
