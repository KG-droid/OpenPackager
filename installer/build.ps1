#requires -Version 7
<#
.SYNOPSIS
Builds OpenPackager's own setup, with OpenPackager.
.DESCRIPTION
Everything ends up in artifacts/setup:
- OpenPackager-<version>-x64.exe and .msi: the app.
- OpenPackager-Assistant-<version>-x64.msi with its .cab files: the language model. While they are next to the setup .exe, it offers the model as an extra.
.PARAMETER Model
The model file, when it is on this computer already. Otherwise it is downloaded.
#>
param([string]$Model = '', [string]$Version = '')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot
$out = "$root/artifacts"
if (-not $Version) { $Version = ([xml](Get-Content "$root/Directory.Build.props")).Project.PropertyGroup.Version }

function Get-Checked([string]$url, [string]$path, [string]$hash) {
    if (-not (Test-Path $path)) { Write-Host "Downloading $url"; Invoke-WebRequest $url -OutFile "$path.part"; Move-Item "$path.part" $path }
    if ((Get-FileHash $path).Hash -ne $hash) { throw "$path is not the expected file." }
}

# The app and the command line, each in one file.
foreach ($folder in 'app', 'model', 'setup') { if (Test-Path "$out/$folder") { Remove-Item "$out/$folder" -Recurse } }
New-Item "$out/download", "$out/model", "$out/setup" -ItemType Directory -Force | Out-Null
foreach ($project in 'App', 'Cli') {
    dotnet publish "$root/src/OpenPackager.$project" -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none "-p:Version=$Version" -o "$out/app"
}
Copy-Item "$root/LICENSE", "$root/THIRD-PARTY-NOTICES.txt" "$out/app"
Copy-Item "$root/docs" "$out/app/docs" -Recurse

# What runs the model comes with the app, because the two have to match. The addresses and hashes are the ones in the source.
$store = Get-Content "$root/src/OpenPackager.Assistant/ModelStore.cs" -Raw
if ($store -notmatch 'RuntimeVersion = "([^"]+)", RuntimeSha256 = "([^"]+)"') { throw 'ModelStore.cs has no runtime version.' }
$runtime, $hash = $Matches[1], $Matches[2]
Get-Checked "https://api.nuget.org/v3-flatcontainer/llamasharp.backend.cpu/$runtime/llamasharp.backend.cpu.$runtime.nupkg" "$out/download/runtime-$runtime.zip" $hash
Expand-Archive "$out/download/runtime-$runtime.zip" "$out/download/runtime" -Force
New-Item "$out/app/Assistant" -ItemType Directory -Force | Out-Null
Copy-Item "$out/download/runtime/LLamaSharpRuntimes/win-x64/native" "$out/app/Assistant/Runtime $runtime" -Recurse

# The model, in parts that fit into an MSI and into a GitHub release.
$models = Get-Content "$root/src/OpenPackager.Assistant/LanguageModels.cs" -Raw
if ($models -notmatch 'new\("granite".*?Site \+ "([^"]+)", [\d_]+, "([0-9a-f]{64})"') { throw 'LanguageModels.cs has no Granite.' }
$url, $hash = "https://huggingface.co/$($Matches[1])", $Matches[2]
if (-not $Model) { $Model = "$out/download/granite.gguf" }
Get-Checked $url $Model $hash
dotnet run "$PSScriptRoot/SplitModel.cs" -- $Model "$out/model/granite-$($hash.Substring(0, 8))"
Copy-Item "$PSScriptRoot/model/*" "$out/model"

& "$out/app/opkg.exe" build "$PSScriptRoot/Assistant.opkg" --msi
& "$out/app/opkg.exe" build "$PSScriptRoot/OpenPackager.opkg" --msi --version $Version
Get-ChildItem "$out/setup" | ForEach-Object { '{0,8:N0} MB  {1}' -f ($_.Length / 1MB), $_.Name }
