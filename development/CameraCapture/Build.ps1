param([switch]$Install, [switch]$TestEncoder)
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
if ($TestEncoder) {
    & $cmake --build $build --config Release --target CameraEncoderTest
    if ($LASTEXITCODE) { throw 'Encoder test build failed.' }
    $scratch = Join-Path $build ('test-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($scratch)
    Push-Location -LiteralPath $scratch
    try {
        & (Join-Path $build 'Release/CameraEncoderTest.exe') (Get-Command ffmpeg.exe).Source
        if ($LASTEXITCODE) { throw "Encoder test failed in $scratch" }
        & python (Join-Path $root 'development/tests/Camera/check-camera-encoder.py')
        if ($LASTEXITCODE) { throw "Video verification failed in $scratch" }
    }
    finally { Pop-Location }
}
if (!$Install) { Write-Output $binary; return }

$game = (Get-Content -LiteralPath (Join-Path $root 'development/config/modpack.local.json') -Raw | ConvertFrom-Json).GameDirectory
$module = Join-Path $game 'scripts/ReloaderPlugins/Plugins/Camera'
if (!(Test-Path -LiteralPath (Join-Path $module 'Code/CameraPlugin.cs'))) { throw 'Deploy Camera before installing CameraCapture.' }
if (Get-Process -Name CameraCapture -ErrorAction SilentlyContinue) { throw 'Wait for the current capture to end.' }
$tools = Join-Path $module 'Tools'
[void][System.IO.Directory]::CreateDirectory($tools)
$dest = Join-Path $tools 'CameraCapture.exe'
Copy-Item -LiteralPath $binary -Destination $dest
if ((Get-FileHash -LiteralPath $dest).Hash -ne (Get-FileHash -LiteralPath $binary).Hash) { throw 'Binary verification failed.' }
Write-Output "Installed and verified $dest"
