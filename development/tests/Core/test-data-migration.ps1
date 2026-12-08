$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) -Parent
$script = Join-Path $repo 'scripts/ReloaderPlugins/Tools/DataMigration/Files/MigrateData.ps1'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$root = Join-Path $tempRoot ('ModPackDataMigrationTest-' + [guid]::NewGuid().ToString('N'))
if (-not $root.StartsWith($tempRoot + '\ModPackDataMigrationTest-', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Unsafe test directory.'
}
try {
    $scripts = Join-Path $root 'scripts'
    $relative = 'Camera/Data/Paths/flight.json'
    $old = Join-Path $scripts ('ReloaderPlugins/Plugins/' + $relative)
    $new = Join-Path $scripts ('ReloaderPluginsData/Plugins/' + $relative)
    $backup1 = Join-Path $root 'backup-first'
    [IO.Directory]::CreateDirectory((Split-Path -Parent $old)) | Out-Null
    [IO.File]::WriteAllText($old, 'original path')
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -ScriptsDirectory $scripts -BackupDirectory $backup1 | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $new) -or
        [IO.File]::ReadAllText($old) -ne 'original path' -or
        [IO.File]::ReadAllText($new) -ne 'original path' -or
        [IO.File]::ReadAllText((Join-Path $backup1 $relative)) -ne 'original path') {
        throw 'Migration did not preserve and verify the original.'
    }
    [IO.File]::WriteAllText($old, 'newer original')
    $backup2 = Join-Path $root 'backup-conflict'
    $ErrorActionPreference = 'Continue'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -ScriptsDirectory $scripts -BackupDirectory $backup2 2>&1 | Out-Null
    $failedCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($failedCode -eq 0 -or [IO.File]::ReadAllText($new) -ne 'original path' -or
        [IO.File]::ReadAllText($old) -ne 'newer original' -or
        [IO.File]::ReadAllText((Join-Path $backup2 $relative)) -ne 'newer original') {
        throw 'Conflict was not stopped with both versions preserved.'
    }
    Write-Host 'PASS: data copy, verified backup, originals retained and conflict protection.'
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
