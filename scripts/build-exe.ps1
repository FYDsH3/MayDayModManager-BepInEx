param(
    [switch] $Preview,
    [string] $LoaderResources,
    [string] $OutputPath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/MaydayModManager.csproj'
$output = if ($OutputPath) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath) }
    else { Join-Path $root 'dist' }
$requireLoader = !$Preview -or $LoaderResources
if (!$LoaderResources) { $LoaderResources = Join-Path $root 'embedded' }
$LoaderResources = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($LoaderResources)
$bundle = Join-Path $LoaderResources 'loader_bundle.zip'
$manifest = Join-Path $LoaderResources 'loader_manifest.json'
$hasBundle = Test-Path -LiteralPath $bundle -PathType Leaf
$hasManifest = Test-Path -LiteralPath $manifest -PathType Leaf
if (($requireLoader -or $hasBundle -or $hasManifest) -and !($hasBundle -and $hasManifest)) {
    throw 'This build requires both loader_bundle.zip and loader_manifest.json in the loader resource directory.'
}
if ($hasBundle) {
    $expectedHash = (Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json).archiveSha256
    if ((Get-FileHash -LiteralPath $bundle).Hash -ne $expectedHash) {
        throw 'The loader bundle SHA256 does not match its manifest.'
    }
}

$arguments = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '-o', $output,
    '-p:PublishSingleFile=true', '-p:DebugType=embedded', "-p:LoaderResources=$LoaderResources")
if ($Preview) {
    $arguments += @('--self-contained', 'false', '-p:EnableSingleFileAnalyzer=false')
} else {
    $arguments += @('--self-contained', 'true', '-p:IncludeNativeLibrariesForSelfExtract=true')
}

& dotnet @arguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$binary = Join-Path $output 'MaydayModManager.exe'
if (!(Test-Path -LiteralPath $binary)) { throw 'MaydayModManager.exe was not published.' }
Get-FileHash -LiteralPath $binary
