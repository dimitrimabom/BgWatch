<#
.SYNOPSIS
  Fabrique une version de BgWatch en local, ou (avec -Publish) la fait publier par GitHub.

.EXAMPLE
  .\release.ps1 -Version 1.5.0                              # tests + exe + installateur dans dist\ (rien n'est envoyé)
  .\release.ps1 -Version 1.5.0 -Publish -Notes "Nouveautés"  # tests, commit, étiquette v1.5.0, envoi sur GitHub

  Avec -Publish, rien n'est compilé ni envoyé depuis ce PC à part le code : l'envoi de l'étiquette
  déclenche .github/workflows/release.yml, qui compile, teste et crée la Release sur les serveurs de GitHub.
  Les notes (-Notes) deviennent le message de l'étiquette, repris comme notes de la Release.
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
if (-not $iscc -and -not $Publish) { throw "Inno Setup 6 introuvable (winget install JRSoftware.InnoSetup)." }
if ($Publish) {
    if (git status --porcelain) { throw "Des modifications ne sont pas commitées : commitez-les d'abord." }
    if (git tag --list "v$Version") { throw "Le tag v$Version existe déjà." }
    if (git ls-remote --tags origin "v$Version") { throw "Le tag v$Version existe déjà sur GitHub." }
}

Step "Version $Version"
$csproj = Join-Path $PSScriptRoot 'BgWatch.csproj'
$xml = [IO.File]::ReadAllText($csproj)
$xml = [regex]::Replace($xml, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
[IO.File]::WriteAllText($csproj, $xml, (New-Object Text.UTF8Encoding $false))

Step "Tests automatiques"
dotnet test tests\BgWatch.Tests -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Des tests échouent : rien n'est publié." }

if ($Publish) {
    Step "Commit, étiquette v$Version et envoi (GitHub fait le reste)"
    git add BgWatch.csproj
    if (git status --porcelain) { git commit -m "Version $Version" }
    git tag -a "v$Version" -m $(if ($Notes) { $Notes } else { "BgWatch $Version" })
    git push
    git push origin "v$Version"
    if ($LASTEXITCODE -ne 0) { throw "L'envoi de l'étiquette a échoué." }
    Write-Host "`nEnvoyé : GitHub compile et publie BgWatch $Version." -ForegroundColor Green
    Write-Host "Suivi : https://github.com/dimitrimabom/BgWatch/actions" -ForegroundColor Green
    return
}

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

Write-Host "`nPrêt (non publié) : $setup" -ForegroundColor Green
