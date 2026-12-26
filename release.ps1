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

# git écrit sa progression sur stderr : Windows PowerShell 5.1 la prend pour une erreur et, avec 'Stop',
# arrête le script au milieu (2.7.2 : commit envoyé, étiquette non). On juge sur le code de sortie.
function Invoke-Git {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & git @args 2>&1 | ForEach-Object { Write-Host "$_" } }
    finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') a échoué (code $LASTEXITCODE)." }
}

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
$cargo = Join-Path $PSScriptRoot 'Cargo.toml'
$toml = [IO.File]::ReadAllText($cargo)
# Seule la première ligne « version = » (celle de [package]) change.
$toml = ([regex]'(?m)^version\s*=\s*"[^"]*"').Replace($toml, "version = `"$Version`"", 1)
[IO.File]::WriteAllText($cargo, $toml, (New-Object Text.UTF8Encoding $false))

Step "Tests automatiques"
cargo test --lib --quiet
if ($LASTEXITCODE -ne 0) { throw "Des tests échouent : rien n'est publié." }

if ($Publish) {
    Step "Commit, étiquette v$Version et envoi (GitHub fait le reste)"
    git add Cargo.toml Cargo.lock
    if (git status --porcelain) { git commit -m "Version $Version" }
    # Notes passées par un fichier : en argument, PowerShell 5.1 les coupe aux guillemets.
    $notesFile = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllText($notesFile, $(if ($Notes) { $Notes } else { "BgWatch $Version" }), (New-Object Text.UTF8Encoding $false))
        git tag -a "v$Version" --cleanup=verbatim -F $notesFile
        if ($LASTEXITCODE -ne 0) { throw "La création de l'étiquette a échoué : rien n'est envoyé." }
    } finally { Remove-Item $notesFile }
    Invoke-Git push
    Invoke-Git push origin "v$Version"
    Write-Host "`nEnvoyé : GitHub compile et publie BgWatch $Version." -ForegroundColor Green
    Write-Host "Suivi : https://github.com/dimitrimabom/BgWatch/actions" -ForegroundColor Green
    return
}

foreach ($arch in @(@{ Target = 'x86_64-pc-windows-msvc'; Dir = 'publish-x64'; Arch = 'x64'; Setup = 'BgWatch-Setup' },
                     @{ Target = 'i686-pc-windows-msvc'; Dir = 'publish-x86'; Arch = 'x86'; Setup = 'BgWatch-x86-Setup' })) {
    Step "Exe $($arch.Arch) (Rust : un seul fichier, rien d'autre à installer)"
    rustup target add $arch.Target
    cargo build --release --target $arch.Target
    if ($LASTEXITCODE -ne 0) { throw "La compilation $($arch.Arch) a échoué." }
    New-Item -ItemType Directory -Force -Path $arch.Dir | Out-Null
    Copy-Item "target\$($arch.Target)\release\BgWatch.exe" "$($arch.Dir)\BgWatch.exe" -Force

    Step "Installateur $($arch.Arch)"
    & $iscc /Q "/DArch=$($arch.Arch)" installer\BgWatch.iss
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup a échoué ($($arch.Arch))." }
    $setup = Join-Path $PSScriptRoot "dist\$($arch.Setup)-$Version.exe"
    if (-not (Test-Path $setup)) { throw "Installateur introuvable : $setup" }

    Step "Empreinte SHA-256 $($arch.Arch)"
    $hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$setup.sha256", "$hash  $(Split-Path $setup -Leaf)`n", (New-Object Text.UTF8Encoding $false))
    Write-Host "$hash  $(Split-Path $setup -Leaf)"
}

Write-Host "`nPrêt (non publié) : dist\BgWatch-Setup-$Version.exe (64 bits) et dist\BgWatch-x86-Setup-$Version.exe (32 bits)" -ForegroundColor Green
