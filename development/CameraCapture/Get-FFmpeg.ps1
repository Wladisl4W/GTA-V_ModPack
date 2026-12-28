param([Parameter(Mandatory)][string]$Cache, [switch]$IncludeProbe)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[void][IO.Directory]::CreateDirectory($Cache)

# Network access is restricted to the build machine. Never run a downloaded
# program or unpack an archive until its digest has been checked.
function Get-CameraDependency([string]$Url, [string]$Digest) {
    $path = Join-Path $Cache ([IO.Path]::GetFileName($Url))
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Digest) {
            throw "Unexpected SHA-256 for cached file $path. Remove this file and rebuild."
        }
        return $path
    }
    $partial = $path + '.' + [guid]::NewGuid().ToString('N') + '.partial'
    try {
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $partial -TimeoutSec 300
        if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $Digest) {
            throw "Download hash mismatch: $Url"
        }
        [IO.File]::Move($partial, $path)
    } finally {
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
    }
    return $path
}

# Gyan.FFmpeg.Essentials 8.0.1, same standalone Win64 build as the WinGet package.
$version = '8.0.1'
$prefix = "ffmpeg-$version-essentials_build"
$package = Get-CameraDependency "https://github.com/GyanD/codexffmpeg/releases/download/$version/$prefix.zip" 'E2AAEAA0FDBC397D4794828086424D4AAA2102CEF1FB6874F6FFD29C0B88B673'
$source = Get-CameraDependency "https://ffmpeg.org/releases/ffmpeg-$version.tar.xz" '05EE0B03119B45C0BDB4DF654B96802E909E0A752F72E4FE3794F487229E5A41'
$entries = @{
    'ffmpeg.exe' = 'bin/ffmpeg.exe'
    'ffmpeg-LICENSE.txt' = 'LICENSE'
    'ffmpeg-README.txt' = 'README.txt'
}
if ($IncludeProbe) { $entries['ffprobe.exe'] = 'bin/ffprobe.exe' }
$files = @{ 'ffmpeg-source.tar.xz' = $source }
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    foreach ($name in $entries.Keys) {
        $entry = $zip.GetEntry("$prefix/" + $entries[$name])
        if (!$entry) { throw "Missing FFmpeg archive entry: $name" }
        $file = Join-Path $Cache $name
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file, $true)
        $files[$name] = $file
    }
} finally { $zip.Dispose() }
return $files
