param([switch]$Install, [switch]$TestEncoder, [switch]$Publish)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$build = Join-Path $root 'development/.build/CameraCapture'
$cmake = (Get-Command cmake.exe -ErrorAction SilentlyContinue).Source
if (!$cmake) {
    $locator = Join-Path "${env:ProgramFiles(x86)}" 'Microsoft Visual Studio/Installer/vswhere.exe'
    $cmake = & $locator -latest -products '*' -find 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe' |
        Select-Object -First 1
}
if (!$cmake) { throw 'Install CMake and the Visual Studio C++ desktop tools with the Windows SDK.' }
& $cmake -S $PSScriptRoot -B $build -A x64
if ($LASTEXITCODE) { throw 'CMake configuration failed.' }
& $cmake --build $build --config Release
if ($LASTEXITCODE) { throw 'CameraCapture build failed.' }
$binary = Join-Path $build 'Release/CameraCapture.exe'
if ($Install -or $TestEncoder -or $Publish) {
    . (Join-Path $root 'development/build/publish-tool.ps1')
    $files = & (Join-Path $PSScriptRoot 'Get-FFmpeg.ps1') -Cache (Join-Path $build 'deps') -IncludeProbe:$TestEncoder
    $files['CameraCapture.exe'] = $binary
    $probe = $files['ffprobe.exe']
    $files.Remove('ffprobe.exe')
}
if ($TestEncoder) {
    & $cmake --build $build --config Release --target CameraEncoderTest
    if ($LASTEXITCODE) { throw 'Encoder test build failed.' }
    foreach ($mode in @('auto', 'cpu')) {
        $scratch = Join-Path $build ("test-$mode-" + [guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($scratch)
        Push-Location -LiteralPath $scratch
        try {
            & (Join-Path $build 'Release/CameraEncoderTest.exe') $files['ffmpeg.exe'] $mode
            if ($LASTEXITCODE) { throw "Encoder test failed in $scratch" }
            & python (Join-Path $root 'development/tests/Camera/check-camera-encoder.py') $files['ffmpeg.exe'] $probe
            if ($LASTEXITCODE) { throw "Video verification failed in $scratch" }
        }
        finally { Pop-Location }
    }
}
if ($Publish) {
    Publish-ModPackTool -Files $files -Destination (Join-Path $root 'scripts/ReloaderPlugins/Plugins/Camera/Tools')
}
if (!$Install) { Write-Output $binary; return }

$game = (Get-Content -LiteralPath (Join-Path $root 'development/config/modpack.local.json') -Raw | ConvertFrom-Json).GameDirectory
$module = Join-Path $game 'scripts/ReloaderPlugins/Plugins/Camera'
if (!(Test-Path -LiteralPath (Join-Path $module 'Code/CameraPlugin.cs'))) { throw 'Deploy Camera before installing CameraCapture.' }
if (Get-Process -Name CameraCapture -ErrorAction SilentlyContinue) { throw 'Wait for the current capture to end.' }
Publish-ModPackTool -Files $files -Destination (Join-Path $module 'Tools')
