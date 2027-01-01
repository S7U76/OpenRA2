#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidatePattern('^\d{1,5}\.\d{1,5}(\.\d{1,5})?(\.\d{1,5})?$')]
    [string] $Version = '1.0.23',
    [string] $OutputDir = 'dist',
    [string] $NsisPath = '',
    [switch] $KeepStaging
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$outputRoot = if ([IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $repoRoot $OutputDir }
New-Item -ItemType Directory -Force -Path $outputRoot | Out-Null

function Resolve-Makensis([string] $Explicit) {
    if ($Explicit) {
        if (!(Test-Path -LiteralPath $Explicit -PathType Leaf)) {
            throw "NSIS compiler not found at -NsisPath: $Explicit"
        }
        return (Resolve-Path -LiteralPath $Explicit).Path
    }

    $cmd = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    foreach ($candidate in @(
        "$env:ProgramFiles\NSIS\makensis.exe",
        "${env:ProgramFiles(x86)}\NSIS\makensis.exe"
    )) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return $candidate
        }
    }

    throw 'makensis.exe was not found. Install NSIS or pass -NsisPath <path-to-makensis.exe>.'
}

function Run([string] $File, [string[]] $Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed with exit code $LASTEXITCODE." }
}

function Copy-Tree([string] $From, [string] $To, [string[]] $Options = @()) {
    & robocopy $From $To /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP @Options
    if ($LASTEXITCODE -ge 8) { throw "Copy failed: $From" }
}

function Get-RelativeFiles([string] $Root) {
    [string[]] $paths = @(Get-ChildItem -File -Recurse -Force -LiteralPath $Root | ForEach-Object {
        [IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\', '/')
    })
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $paths
}

$nsis = Resolve-Makensis $NsisPath

$versionParts = @($Version.Split('.') | ForEach-Object { [int]$_ })
if ($versionParts | Where-Object { $_ -gt 65535 }) { throw 'Version components must be at most 65535.' }
$fileVersion = (($versionParts + @(0, 0, 0, 0))[0..3] -join '.')
$installerFile = Join-Path $outputRoot "OpenRA2-Setup-$Version.exe"
$iconPath = Join-Path $repoRoot 'OpenRA.RA2Launcher/Assets/openra2-icon.ico'
if (!(Test-Path -LiteralPath $iconPath -PathType Leaf)) {
    throw "Missing launcher icon: $iconPath"
}

$stage = Join-Path $repoRoot ('staging/' + [guid]::NewGuid().ToString('N'))
$runtime = Join-Path $stage 'runtime'
$utilityPub = Join-Path $stage 'utility-pub'
$assetGenPub = Join-Path $stage 'assetgen-pub'
$launcherPub = Join-Path $stage 'launcher-pub'
$succeeded = $false

try {
    New-Item -ItemType Directory -Force -Path $runtime, (Join-Path $runtime 'mods') | Out-Null

    Write-Host "Building OpenRA2 $Version (Windows x64, .NET 10 self-contained, Zero-EA)..."
    $commonOpts = @(
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:TargetPlatform=win-x64',
        '-p:PublishSingleFile=false',
        '-p:PublishTrimmed=false',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        "-p:Version=$Version",
        '--nologo'
    )

    Push-Location $repoRoot
    try {
        Write-Host '  [1/4] Publishing OpenRA2.exe (engine + RA2 mod assemblies)...'
        Run dotnet (@(
            'publish', 'engine/OpenRA.WindowsLauncher/OpenRA.WindowsLauncher.csproj',
            '-o', $runtime,
            '-p:BundleRA2Runtime=true',
            '-p:LauncherName=OpenRA2',
            '-p:ModID=ra2',
            '-p:DisplayName=OpenRA2',
            "-p:LauncherIcon=$iconPath",
            '-p:FaqUrl=https://github.com/S7U76/OpenRA2#readme'
        ) + $commonOpts)

        Write-Host '  [2/4] Publishing OpenRA.Utility.exe...'
        Run dotnet (@(
            'publish', 'engine/OpenRA.Utility/OpenRA.Utility.csproj',
            '-o', $utilityPub,
            '-p:BundleRA2Runtime=true'
        ) + $commonOpts)

        Write-Host '  [3/4] Publishing OpenRA.AssetGenerator.exe...'
        Run dotnet (@(
            'publish', 'OpenRA.AssetGenerator/OpenRA.AssetGenerator.csproj',
            '-o', $assetGenPub
        ) + $commonOpts)

        Write-Host '  [4/4] Publishing RA2Launcher.exe...'
        Run dotnet (@(
            'publish', 'OpenRA.RA2Launcher/OpenRA.RA2Launcher.csproj',
            '-o', $launcherPub
        ) + $commonOpts)
    } finally {
        Pop-Location
    }

    # Merge OpenRA.Utility into runtime without overwriting shared OpenRA runtime binaries.
    foreach ($rel in Get-RelativeFiles $utilityPub) {
        $dst = Join-Path $runtime $rel
        if ($rel -match '^OpenRA\.Utility\.' -or !(Test-Path -LiteralPath $dst)) {
            New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
            Copy-Item -LiteralPath (Join-Path $utilityPub $rel) -Destination $dst -Force
        }
    }

    # Merge OpenRA.AssetGenerator into runtime.
    foreach ($rel in Get-RelativeFiles $assetGenPub) {
        $dst = Join-Path $runtime $rel
        if ($rel -match '^OpenRA\.AssetGenerator\.' -or !(Test-Path -LiteralPath $dst)) {
            New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
            Copy-Item -LiteralPath (Join-Path $assetGenPub $rel) -Destination $dst -Force
        }
    }

    # Merge RA2Launcher + Assets + Avalonia runtime files into runtime.
    foreach ($rel in Get-RelativeFiles $launcherPub) {
        $dst = Join-Path $runtime $rel
        if ($rel -match '^RA2Launcher\.|^Assets/' -or !(Test-Path -LiteralPath $dst)) {
            New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
            Copy-Item -LiteralPath (Join-Path $launcherPub $rel) -Destination $dst -Force
        }
    }

    # Copy engine data & shared mods.
    foreach ($name in @('common', 'modcontent')) {
        Copy-Tree (Join-Path $repoRoot "engine/mods/$name") (Join-Path $runtime "mods/$name") @('/XF', '*.bak', '*.pdb', '*.cs', '*.csproj')
    }
    $localCommon = Join-Path $repoRoot 'mods/common'
    if (Test-Path -LiteralPath $localCommon -PathType Container) {
        Copy-Tree $localCommon (Join-Path $runtime 'mods/common') @('/XF', '*.bak', '*.pdb', '*.cs', '*.csproj')
    }
    Copy-Tree (Join-Path $repoRoot 'engine/glsl') (Join-Path $runtime 'glsl')
    foreach ($name in @('VERSION', 'AUTHORS', 'COPYING', 'global mix database.dat')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot "engine/$name") -Destination $runtime -Force
    }
    $geoIpZip = Join-Path $repoRoot 'engine/IP2LOCATION-LITE-DB1.IPV6.BIN.ZIP'
    if (Test-Path -LiteralPath $geoIpZip -PathType Leaf) {
        Copy-Item -LiteralPath $geoIpZip -Destination $runtime -Force
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $runtime 'MOD-LICENSE') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'BRANDING.md') -Destination (Join-Path $runtime 'BRANDING.md') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'CONTENT_IMPORT.txt') -Destination (Join-Path $runtime 'CONTENT_IMPORT.txt') -Force

    # Copy clean Zero-EA mods/ra2 and mods/yr.
    foreach ($modId in @('ra2', 'yr')) {
        Copy-Tree (Join-Path $repoRoot "mods/$modId") (Join-Path $runtime "mods/$modId") @('/XD', 'bin', 'obj', '.git', '/XF', '*.pdb', 'OpenRA.Mods.RA2.dll', '*.bak*', '*.yrm', '*.mpr')
        $modYaml = Join-Path $runtime "mods/$modId/mod.yaml"
        $yamlText = [IO.File]::ReadAllText($modYaml)
        $yamlText = $yamlText.Replace('Version: {DEV_VERSION}', "Version: $Version")
        [IO.File]::WriteAllText($modYaml, $yamlText, [Text.UTF8Encoding]::new($false))
    }

    # Lock DeveloperMode off and hidden in packaged release builds (dev source stays unlocked).
    foreach ($relRule in @('mods/ra2/rules/player.yaml', 'mods/ra2/rules/campaign-rules.yaml')) {
        $rulePath = Join-Path $runtime $relRule
        $ruleText = [IO.File]::ReadAllText($rulePath)
        $lockedText = [regex]::Replace(
            $ruleText,
            '(?m)(^\tDeveloperMode:\r?\n)(?:\t\tCheckbox(?:Enabled|Locked|Visible):[^\r\n]*\r?\n)+',
            "`$1`t`tCheckboxEnabled: false`n`t`tCheckboxLocked: true`n`t`tCheckboxVisible: false`n"
        )
        if ($lockedText -notmatch '(?m)^\tDeveloperMode:\r?\n\t\tCheckboxEnabled: false\r?\n\t\tCheckboxLocked: true\r?\n\t\tCheckboxVisible: false\r?$') {
            throw "Failed to lock DeveloperMode in staged release file: $relRule"
        }
        [IO.File]::WriteAllText($rulePath, $lockedText, [Text.UTF8Encoding]::new($false))
    }

    # Strip any debug symbols or stale launcher settings.
    Get-ChildItem -LiteralPath $runtime -Filter '*.pdb' -File -Recurse | Remove-Item -Force
    foreach ($forbidden in @('Assets/ra2-bg.jpg', 'Assets/yr-bg.jpg', 'launcher-settings.json')) {
        $fp = Join-Path $runtime $forbidden
        if (Test-Path -LiteralPath $fp) {
            throw "Forbidden asset leaked into staged runtime: $forbidden"
        }
    }

    foreach ($required in @(
        'OpenRA2.exe', 'RA2Launcher.exe', 'OpenRA.Utility.exe', 'OpenRA.AssetGenerator.exe',
        'OpenRA.Game.dll', 'OpenRA.Mods.Common.dll', 'OpenRA.Mods.Cnc.dll', 'OpenRA.Mods.RA2.dll',
        'OpenRA.Platforms.Default.dll', 'SDL2.dll', 'soft_oal.dll', 'freetype6.dll', 'lua51.dll',
        'Assets/openra2-icon.ico', 'Assets/Fonts/Jura-Medium.ttf', 'CONTENT_IMPORT.txt'
    )) {
        if (!(Test-Path -LiteralPath (Join-Path $runtime $required) -PathType Leaf)) {
            throw "Missing required staged runtime file: $required"
        }
    }

    Write-Host 'Running Zero-EA verifier against staged runtime...'
    Run python @((Join-Path $repoRoot 'packaging/verify-zero-ea.py'), '--root', $runtime, '--manifest', (Join-Path $repoRoot 'packaging/asset-manifest.json'))

    Write-Host 'Generating dynamic UninstallFiles.nsh and compiling NSIS installer...'
    $finalFiles = @(Get-RelativeFiles $runtime)
    $directories = @(Get-ChildItem -Directory -Recurse -LiteralPath $runtime | Sort-Object { $_.FullName.Length } -Descending)
    $uninstallLines = @($finalFiles | ForEach-Object { 'Delete "$INSTDIR\{0}"' -f $_.Replace('/', '\') })
    $uninstallLines += @($directories | ForEach-Object { 'RMDir "$INSTDIR\{0}"' -f [IO.Path]::GetRelativePath($runtime, $_.FullName) })
    $uninstallScript = Join-Path $stage 'UninstallFiles.nsh'
    Set-Content -Encoding utf8BOM -LiteralPath $uninstallScript -Value $uninstallLines

    Run $nsis @(
        '/V2',
        "/DVERSION=$Version",
        "/DFILEVERSION=$fileVersion",
        ('/DRUNTIME=' + $runtime.Replace('/', '\')),
        ('/DICON=' + $iconPath.Replace('/', '\')),
        "/DUNINSTALL_FILES=$uninstallScript",
        "/DOUTPUT=$installerFile",
        (Join-Path $PSScriptRoot 'Setup.nsi')
    )

    $sizeMb = [Math]::Round((Get-Item -LiteralPath $installerFile).Length / 1MB, 2)
    $runtimeSizeMb = [Math]::Round((($finalFiles | ForEach-Object { (Get-Item -LiteralPath (Join-Path $runtime $_)).Length } | Measure-Object -Sum).Sum) / 1MB, 2)
    Write-Host "SUCCESS: Built $installerFile ($sizeMb MB) from $($finalFiles.Count) staged runtime files ($runtimeSizeMb MB uncompressed)."
    $succeeded = $true
} finally {
    if ($succeeded -and !$KeepStaging -and (Test-Path -LiteralPath $stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
        $stagingParent = Join-Path $repoRoot 'staging'
        if ((Test-Path -LiteralPath $stagingParent) -and @(Get-ChildItem -LiteralPath $stagingParent -Force).Count -eq 0) {
            Remove-Item -LiteralPath $stagingParent -Force
        }
    } elseif (!$succeeded -and (Test-Path -LiteralPath $stage)) {
        Write-Warning "Staged output retained for inspection at: $stage"
    }
}
