param([string]$ScriptsDirectory = '', [string]$BackupDirectory = '')
$ErrorActionPreference = 'Stop'
if (!$ScriptsDirectory) {
    $ScriptsDirectory = Split-Path (Split-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) -Parent) -Parent
}
$scripts = [IO.Path]::GetFullPath($ScriptsDirectory)
$old = Join-Path $scripts 'ReloaderPlugins/Plugins'
$new = Join-Path $scripts 'ReloaderPluginsData/Plugins'
if (!(Test-Path -LiteralPath $old -PathType Container)) { throw "Plugin folder not found: $old" }
if (!$BackupDirectory) {
    $BackupDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('ModPack/DataMigration/' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
}
$backup = [IO.Path]::GetFullPath($BackupDirectory)
if (Test-Path -LiteralPath $backup) { throw "Backup folder already exists: $backup" }
$dataDirectories = @(Get-ChildItem -LiteralPath $old -Directory -Recurse | Where-Object Name -eq 'Data')
$files = @($dataDirectories | ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -File -Recurse })
if (!$files.Count) { Write-Host 'No plugin data to migrate.'; return }
function SameHash([string]$First, [string]$Second) {
    return (Get-FileHash -LiteralPath $First -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $Second -Algorithm SHA256).Hash
}
foreach ($directory in $dataDirectories) {
    $relative = $directory.FullName.Substring($old.Length + 1)
    [IO.Directory]::CreateDirectory((Join-Path $backup $relative)) | Out-Null
    [IO.Directory]::CreateDirectory((Join-Path $new $relative)) | Out-Null
}
foreach ($file in $files) {
    $relative = $file.FullName.Substring($old.Length + 1)
    $saved = Join-Path $backup $relative
    [IO.Directory]::CreateDirectory((Split-Path -Parent $saved)) | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $saved
    if (!(SameHash $file.FullName $saved)) { throw "Backup verification failed: $relative" }
}
foreach ($file in $files) {
    $relative = $file.FullName.Substring($old.Length + 1)
    $target = Join-Path $new $relative
    [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
    if (Test-Path -LiteralPath $target) {
        if (!(SameHash $file.FullName $target)) { throw "Existing data differs; resolve manually: $relative" }
    } else { Copy-Item -LiteralPath $file.FullName -Destination $target }
    if (!(SameHash $file.FullName $target)) { throw "Migration verification failed: $relative" }
}
Write-Host "Copied and verified $($files.Count) files. Backup: $backup"
Write-Host 'Old data was retained. Check the new version before removing ReloaderPlugins.'
