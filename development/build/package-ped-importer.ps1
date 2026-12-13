param([string]$CodeWalkerZip)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$tool = Join-Path $repo 'scripts/ReloaderPlugins/Tools/PedImporter'
$output = Join-Path $repo 'development/.build/PedImporter-Portable'
[void][IO.Directory]::CreateDirectory($output)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files = [ordered]@{}
foreach ($name in '1 - Установить всё.cmd','2 - Запустить Ped Importer.cmd','Files/Runtime/PedImporter.exe','Files/Runtime/PedImporter.exe.config','Files/Runtime/InstallPedBatch.ps1') {
    $files[$name] = Join-Path $tool $name
}
$files['Files/README.md'] = Join-Path $tool 'Files/README.md'
$variant = 'Lite'
if ($CodeWalkerZip) {
    if ((Get-FileHash -LiteralPath $CodeWalkerZip).Hash -ne 'AF62AFB149C666F13FCC052CB42F7FCDF6B098E05DC4A6F88F7BB4ECF083ED3B') {
        throw 'Expected the original CodeWalker 30 dev46 ZIP.'
    }
    $files['Files/CodeWalker30_dev46.zip'] = (Get-Item -LiteralPath $CodeWalkerZip).FullName
    $variant = 'Portable'
}
$target = Join-Path $output ("PedImporter-$variant.zip")
$temp = $target + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
try {
    $zip = [IO.Compression.ZipFile]::Open($temp,'Create')
    try {
        foreach ($name in $files.Keys) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$files[$name],"PedImporter/$name")
        }
    } finally { $zip.Dispose() }
    $zip = [IO.Compression.ZipFile]::OpenRead($temp)
    try {
        foreach ($name in $files.Keys) {
            $stream = $zip.GetEntry("PedImporter/$name").Open()
            try {
                if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $files[$name]).Hash) {
                    throw "Archive mismatch: $name"
                }
            } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
    if ([IO.File]::Exists($target)) { [IO.File]::Replace($temp,$target,$target + '.bak') }
    else { [IO.File]::Move($temp,$target) }
    Write-Host "Verified: $target"
} finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
