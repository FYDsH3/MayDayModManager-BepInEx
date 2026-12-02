param(
    [Parameter(Mandatory)][string] $LoaderRoot,
    [Parameter(Mandatory)][string] $GameRoot,
    [Parameter(Mandatory)][string] $OutputPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$loader = (Resolve-Path -LiteralPath $LoaderRoot).ProviderPath
$game = (Resolve-Path -LiteralPath $GameRoot).ProviderPath
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$core = Join-Path $loader 'BepInEx/core'
$mono = Join-Path $game 'MaydayAirways_Data/Managed/mscorlib.dll'
$seed = 'BepInEx/config/BepInEx.cfg'
$paths = @('winhttp.dll', '.doorstop_version', 'doorstop_config.ini')
foreach ($file in @($paths + 'BepInEx/core/BepInEx.dll' + 'BepInEx/core/BepInEx.Preloader.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $loader $file) -PathType Leaf)) {
        throw "Missing required loader file: $file"
    }
}

foreach ($folder in 'BepInEx/core', 'BepInEx/corlibs') {
    $source = Join-Path $loader $folder
    if (Test-Path -LiteralPath $source -PathType Container) {
        $paths += Get-ChildItem -LiteralPath $source -File -Recurse | ForEach-Object {
            $_.FullName.Substring($loader.TrimEnd('\', '/').Length + 1).Replace('\', '/')
        }
    }
}
if (Test-Path -LiteralPath (Join-Path $loader $seed) -PathType Leaf) { $paths += $seed }

$manifest = [ordered]@{
    version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $core 'BepInEx.dll')).Version.ToString()
    archiveSha256 = ''
    gameMonoSha256 = (Get-FileHash -LiteralPath $mono).Hash
    files = @($paths | Sort-Object | ForEach-Object {
        @{ path = $_; sha256 = (Get-FileHash -LiteralPath (Join-Path $loader $_)).Hash; seed = $_ -eq $seed }
    })
}

[void][IO.Directory]::CreateDirectory($output)
$temporary = Join-Path $output ([Guid]::NewGuid().ToString('N') + '.zip')
try {
    $archive = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $manifest.files) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $loader $file.path), $file.path)
        }
    } finally {
        $archive.Dispose()
    }
    $manifest.archiveSha256 = (Get-FileHash -LiteralPath $temporary).Hash
    Move-Item -LiteralPath $temporary -Destination (Join-Path $output 'loader_bundle.zip') -Force
    [IO.File]::WriteAllText((Join-Path $output 'loader_manifest.json'), ($manifest | ConvertTo-Json -Depth 4))
} finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
}
