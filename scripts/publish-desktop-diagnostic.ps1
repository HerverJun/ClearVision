[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$OutputDirectory,

    [string]$Version = "1.0.0-ci.local",

    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$desktopProject = Join-Path $repoRoot "ClearVision.Product/src/ClearVision.Product.Desktop/ClearVision.Product.Desktop.csproj"
$hygieneScript = Join-Path $repoRoot "scripts/Test-ReleasePublishHygiene.ps1"

if (Test-Path -LiteralPath $OutputDirectory) {
    Remove-Item -LiteralPath $OutputDirectory -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

$publishArgs = @(
    "publish", $desktopProject,
    "--configuration", "Release",
    "--runtime", "win-x64",
    "--self-contained", "false",
    "-p:PublishSingleFile=false",
    "-p:IncludeNativeLibrariesForSelfExtract=false",
    "-p:EnableCompressionInSingleFile=false",
    "-p:EnableHuaraySdk=false",
    "-p:DebugType=none",
    "-p:DebugSymbols=false",
    "-p:Version=$Version",
    "--output", $OutputDirectory
)
if ($NoRestore) {
    $publishArgs += "--no-restore"
}
if (-not $IsWindows) {
    $publishArgs += "-p:EnableWindowsTargeting=true"
}

Write-Host "[diagnostic-publish] dotnet $($publishArgs -join ' ')"
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "Diagnostic desktop publish failed with exit code $LASTEXITCODE."
}

$desktopExe = Join-Path $OutputDirectory "ClearVision.Product.Desktop.exe"
$studioEntry = Join-Path $OutputDirectory "wwwroot/app/index.html"
if (-not (Test-Path -LiteralPath $desktopExe -PathType Leaf)) {
    throw "Diagnostic desktop executable is missing: $desktopExe"
}
if (-not (Test-Path -LiteralPath $studioEntry -PathType Leaf)) {
    throw "StudioFrontend entry asset is missing from diagnostic publish output: $studioEntry"
}

$studioAppRoot = Join-Path $OutputDirectory "wwwroot/app"
$legacyV2Dir = Join-Path $OutputDirectory "wwwroot/v2"
if (Test-Path -LiteralPath $legacyV2Dir) {
    throw "Unexpected legacy FrontendV2 directory found in diagnostic publish output: $legacyV2Dir"
}

$indexHtml = Get-Content -LiteralPath $studioEntry -Raw -Encoding UTF8
$assetMatches = [regex]::Matches($indexHtml, '(?:src|href)="(?:(?:/app/)?|\./)?(assets/[^"?#]+)"')
if ($assetMatches.Count -eq 0) {
    throw "StudioFrontend index.html does not reference any built assets under assets/: $studioEntry"
}

$checkedAssets = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($match in $assetMatches) {
    $relativeAsset = $match.Groups[1].Value
    if (-not $checkedAssets.Add($relativeAsset)) {
        continue
    }

    $assetPath = Join-Path $studioAppRoot $relativeAsset
    if (-not (Test-Path -LiteralPath $assetPath -PathType Leaf)) {
        throw "StudioFrontend asset referenced by index.html is missing: $relativeAsset ($assetPath)"
    }

    if ((Get-Item -LiteralPath $assetPath).Length -le 0) {
        throw "StudioFrontend asset referenced by index.html is empty: $relativeAsset ($assetPath)"
    }
}
Write-Host "[diagnostic-publish] Verified $($checkedAssets.Count) StudioFrontend referenced asset(s) under wwwroot/app."

& $hygieneScript -PublishDirectory $OutputDirectory
if ($LASTEXITCODE -ne 0) {
    throw "Release publish hygiene failed with exit code $LASTEXITCODE."
}

Write-Host "[diagnostic-publish] Verified diagnostic publish output: $OutputDirectory"
