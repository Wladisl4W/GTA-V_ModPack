param([string]$RenderDir, [string]$PathJson, [switch]$ShortTest)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) -Parent
$game = (Get-Content -LiteralPath (Join-Path $repo 'development/config/modpack.local.json') -Raw | ConvertFrom-Json).GameDirectory
$code = Join-Path $repo 'scripts/ReloaderPlugins/Plugins/Camera/Code'
$references = @('System.Core','System.Xml','System.Drawing','System.Data','System.Runtime.Serialization')
$sdk = Join-Path "$env:ProgramFiles/dotnet/sdk" (dotnet --version)
$json = Join-Path $sdk 'Sdks/Microsoft.NET.Sdk/tools/net472/Newtonsoft.Json.dll'
if (!(Test-Path -LiteralPath $json)) { $json = Join-Path $game 'scripts/Newtonsoft.Json.dll' }
foreach ($path in @((Join-Path $game 'ScriptHookVDotNet3.dll'),$json)) {
    [void][Reflection.Assembly]::LoadFrom($path)
    $references += $path
}
$sources = @("$code/CameraPath.cs","$code/CameraInterpolator.cs","$code/RockstarClip.cs",
    "$code/WorldStepClock.cs","$code/RotatingPropSync.cs","$PSScriptRoot/RockstarClipTests.cs")
Add-Type -Path $sources -ReferencedAssemblies $references
$scratch = Join-Path $repo ('development/.build/clip-test-' + [guid]::NewGuid().ToString('N'))
[ModPack.Camera.Services.RockstarClipTests]::Run($scratch)
Write-Host 'PASS: camera joins, linear stop timing and persistence, animation timing, prop rotation, world steps, holds, frame counts, fractional sampling, recording lifecycle, game time, clip detection, metadata, short paths and preview loop.'
if ($RenderDir) {
    if (!$PathJson) { throw 'Specify the source path JSON for this take.' }
    $timing = Join-Path $RenderDir 'timing.csv'
    [ModPack.Camera.Services.RockstarClipTests]::CheckRender($PathJson, $timing, $ShortTest.IsPresent)
    $file = Join-Path $RenderDir 'video.mp4'
    $meta = & ffprobe.exe -v error -show_streams -of json $file | ConvertFrom-Json
    if ($LASTEXITCODE) { throw 'ffprobe failed.' }
    $video = $meta.streams | Where-Object codec_type -eq video
    $audio = $meta.streams | Where-Object codec_type -eq audio
    $frames = (Get-Content -LiteralPath $timing).Count - 1
    if ($video.codec_name -ne 'h264' -or $video.avg_frame_rate -ne '60/1' -or [int]$video.nb_frames -ne $frames) {
        throw 'Unexpected video stream.'
    }
    # Timing diagnostics are independent of the encoder. Allow earlier RGB takes.
    if ($video.pix_fmt -eq 'gbrp') {
        if ($video.color_range -ne 'pc' -or $video.color_space -ne 'gbr' -or
            $video.has_b_frames -ne 0) { throw 'Unexpected RGB video format.' }
    } elseif ($video.pix_fmt -ne 'yuv420p' -or $video.color_range -ne 'tv' -or
        $video.color_space -ne 'bt709') { throw 'Unexpected YUV video format.' }
    if ($audio.codec_name -ne 'aac' -or $audio.channels -ne 2 -or $audio.sample_rate -ne 48000 -or
        [Math]::Abs([double]$audio.duration - $frames / 60.0) -gt .022) { throw 'Unexpected audio duration or format.' }
    $pts = @(& ffprobe.exe -v error -select_streams v:0 -show_entries packet=pts_time -of csv=p=0 $file |
        ForEach-Object { [double]$_ })
    if ($video.has_b_frames) { $pts = @($pts | Sort-Object) } # Packets are stored in decoding order.
    if ($LASTEXITCODE -or $pts.Count -ne $frames) { throw 'Missing video packets.' }
    for ($i=0; $i -lt $frames; $i++) {
        if ([Math]::Abs($pts[$i] - $i / 60.0) -gt .000001) { throw "Video timestamp error at $i." }
    }
    Write-Host "PASS: $frames consecutive video timestamps at 60 fps, stereo AAC."
}
