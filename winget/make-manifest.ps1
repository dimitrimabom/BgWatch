<#
.SYNOPSIS
  Génère le manifest winget altplus.BgWatch d'une version déjà publiée sur GitHub, puis le valide.

.EXAMPLE
  .\winget\make-manifest.ps1 -Version 2.0.0

  Lit l'empreinte SHA-256 publiée avec la Release, écrit les 3 fichiers du manifest dans
  winget\manifests\a\altplus\BgWatch\<version>\ (même arborescence que le dépôt microsoft/winget-pkgs)
  et lance « winget validate ». Ne soumet rien : la soumission à winget-pkgs se fait à part, après accord.
#>
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'

$id = 'altplus.BgWatch'
$repo = 'https://github.com/dimitrimabom/BgWatch'
$setupUrl = "$repo/releases/download/v$Version/BgWatch-Setup-$Version.exe"
$schema = '1.28.0'

$setupUrl86 = "$repo/releases/download/v$Version/BgWatch-x86-Setup-$Version.exe"

# Empreintes publiées avec la Release (le manifest les exige en majuscules).
function Get-PublishedSha($url) {
    $t = (Invoke-WebRequest "$url.sha256" -UseBasicParsing).Content
    if ($t -is [byte[]]) { $t = [Text.Encoding]::UTF8.GetString($t) }
    $h = $t.Trim().Split(' ')[0].ToUpperInvariant()
    if ($h -notmatch '^[0-9A-F]{64}$') { throw "Empreinte introuvable ou invalide : $url.sha256" }
    $h
}
$sha = Get-PublishedSha $setupUrl
$sha86 = Get-PublishedSha $setupUrl86

$dir = Join-Path $PSScriptRoot "manifests\a\altplus\BgWatch\$Version"
New-Item -ItemType Directory -Force $dir | Out-Null
$utf8 = New-Object Text.UTF8Encoding $false
function Write-Manifest($name, $text) { [IO.File]::WriteAllText((Join-Path $dir $name), $text.Replace("`r`n", "`n"), $utf8) }

Write-Manifest "$id.yaml" @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: $schema
"@

Write-Manifest "$id.installer.yaml" @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
MinimumOSVersion: 10.0.0.0
InstallerType: inno
Scope: user
InstallModes:
- interactive
- silent
- silentWithProgress
UpgradeBehavior: install
Dependencies:
  PackageDependencies:
  - PackageIdentifier: Microsoft.DotNet.DesktopRuntime.10
ProductCode: '{6F2E4C1A-8B3D-4E7F-9A21-5C0D7B8E9F14}_is1'
AppsAndFeaturesEntries:
- DisplayName: BgWatch
  Publisher: altplus
  ProductCode: '{6F2E4C1A-8B3D-4E7F-9A21-5C0D7B8E9F14}_is1'
Installers:
- Architecture: x64
  InstallerUrl: $setupUrl
  InstallerSha256: $sha
- Architecture: x86
  InstallerUrl: $setupUrl86
  InstallerSha256: $sha86
ManifestType: installer
ManifestVersion: $schema
"@

Write-Manifest "$id.locale.en-US.yaml" @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: altplus
PublisherUrl: https://www.altplus.dev/
PublisherSupportUrl: $repo/issues
Author: altplus
PackageName: BgWatch
PackageUrl: $repo
License: MIT
LicenseUrl: $repo/blob/main/LICENSE
Copyright: Copyright (c) 2026 altplus
ShortDescription: See what is running in your terminals and in Claude Code, with progress, from the Windows taskbar.
Description: |-
  BgWatch is a small Windows taskbar app that shows what is running in your terminals (PowerShell, cmd, bash) and in Claude Code:
  the command, how long it has been running and its progress (percentage, speed, time left) when the command prints it.
  Commands that show no progress get an estimate from previous runs. Known commands get an explicit label
  ("Installing torch", "Cloning repository BgWatch"); git, Docker and Flutter get tool-aware progress; dev servers show their address.
  A searchable history keeps finished tasks, with the last lines of failures, and can run a command again.
  It also estimates your Claude and Antigravity (Gemini) 5-hour and weekly quota from their local logs, never reading the text of conversations.
  Everything stays on your PC; the only network request checks GitHub for updates.
Moniker: bgwatch
Tags:
- terminal
- console
- progress
- monitor
- background-tasks
- taskbar
- claude-code
- ai-quota
- developer-tools
ReleaseNotesUrl: $repo/releases/tag/v$Version
ManifestType: defaultLocale
ManifestVersion: $schema
"@

Write-Host "Manifest écrit : $dir" -ForegroundColor Green
winget validate --manifest $dir
if ($LASTEXITCODE -ne 0) { throw "winget validate a signalé un problème." }
