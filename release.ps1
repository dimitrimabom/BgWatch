<#
.SYNOPSIS
  Fabrique une version de BgWatch et, avec -Publish, la publie sur GitHub.

.EXAMPLE
  .\release.ps1 -Version 1.0.1            # compile seulement (dist\)
  .\release.ps1 -Version 1.0.1 -Publish   # compile, commit, tag, push, Release GitHub

  Étapes : numéro de version dans BgWatch.csproj → exe autonome → installateur Inno Setup
  → empreinte SHA-256 → (Publish) commit + tag vX.Y.Z + push + Release avec l'installateur et son empreinte.
  BgWatch n'installe une mise à jour que si l'empreinte publiée correspond au fichier.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Notes = "",
    [switch]$Publish
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Step($m) { Write-Host "`n==> $m" -ForegroundColor Cyan }

# Outils
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 introuvable (winget install JRSoftware.InnoSetup)." }
if ($Publish) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "GitHub CLI (gh) introuvable (winget install GitHub.cli)." }
    gh auth status | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "gh n'est pas connecté : lancez 'gh auth login'." }
    if (git status --porcelain) { throw "Des modifications ne sont pas commitées : commitez-les d'abord." }
    if (git tag --list "v$Version") { throw "Le tag v$Version existe déjà." }
}

Step "Version $Version"
$csproj = Join-Path $PSScriptRoot 'BgWatch.csproj'
$xml = [IO.File]::ReadAllText($csproj)
$xml = [regex]::Replace($xml, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
[IO.File]::WriteAllText($csproj, $xml, (New-Object Text.UTF8Encoding $false))

Step "Tests automatiques"
dotnet test tests\BgWatch.Tests -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Des tests échouent : rien n'est publié." }

Step "Exe autonome (.NET embarqué)"
dotnet publish BgWatch.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -o publish-autonome -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "La compilation a échoué." }

Step "Installateur"
& $iscc /Q installer\BgWatch.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup a échoué." }
$setup = Join-Path $PSScriptRoot "dist\BgWatch-Setup-$Version.exe"
if (-not (Test-Path $setup)) { throw "Installateur introuvable : $setup" }

Step "Empreinte SHA-256"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$shaFile = "$setup.sha256"
[IO.File]::WriteAllText($shaFile, "$hash  $(Split-Path $setup -Leaf)`n", (New-Object Text.UTF8Encoding $false))
Write-Host "$hash"

if (-not $Publish) {
    Write-Host "`nPrêt (non publié) : $setup" -ForegroundColor Green
    return
}

Step "Commit, tag et push"
git add BgWatch.csproj
if (git status --porcelain) { git commit -m "Version $Version" }
git tag -a "v$Version" -m "BgWatch $Version"
git push
git push origin "v$Version"

Step "Release GitHub"
$ghArgs = @("release", "create", "v$Version", $setup, $shaFile, "--title", "BgWatch $Version")
if ($Notes) { $ghArgs += @("--notes", $Notes) } else { $ghArgs += "--generate-notes" }
gh @ghArgs
if ($LASTEXITCODE -ne 0) { throw "La création de la Release a échoué." }
Write-Host "`nPublié : BgWatch $Version" -ForegroundColor Green
