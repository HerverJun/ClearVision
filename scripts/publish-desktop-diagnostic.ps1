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
$desktopProject = Join-Path $repoRoot "ClearVision.Product\src\ClearVision.Product.Desktop\ClearVision.Product.Desktop.csproj"
$hygieneScript = Join-Path $repoRoot "scripts\Test-ReleasePublishHygiene.ps1"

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

Write-Host "[diagnostic-publish] dotnet $($publishArgs -join ' ')"
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "Diagnostic desktop publish failed with exit code $LASTEXITCODE."
}

$desktopExe = Join-Path $OutputDirectory "ClearVision.Product.Desktop.exe"
$studioEntry = Join-Path $OutputDirectory "wwwroot\app\index.html"
if (-not (Test-Path -LiteralPath $desktopExe -PathType Leaf)) {
    throw "Diagnostic desktop executable is missing: $desktopExe"
}
if (-not (Test-Path -LiteralPath $studioEntry -PathType Leaf)) {
    throw "StudioFrontend entry asset is missing from diagnostic publish output: $studioEntry"
}

& $hygieneScript -PublishDirectory $OutputDirectory
if ($LASTEXITCODE -ne 0) {
    throw "Release publish hygiene failed with exit code $LASTEXITCODE."
}

Write-Host "[diagnostic-publish] Verified diagnostic publish output: $OutputDirectory"
