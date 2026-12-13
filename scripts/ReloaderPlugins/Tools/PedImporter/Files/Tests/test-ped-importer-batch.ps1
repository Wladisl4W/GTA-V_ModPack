param(
    [Parameter(Mandatory=$true)][string]$GameDirectory,
    [Parameter(Mandatory=$true)][string]$FixtureYdd,
    [string]$Metadata = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Rockstar Games/GTA V/UserMods/ap_m.xml'),
    [string]$CodeWalkerCore = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'CodeWalker30_dev46/CodeWalker.Core.dll'),
    [ValidateRange(1,500)][int]$Count = 100,
    [string]$Runtime = '',
    [string]$PedSelectorArchive
)
$ErrorActionPreference = 'Stop'
if (-not $Runtime) { $Runtime = Join-Path (Split-Path $PSScriptRoot -Parent) 'Runtime' }
$worker = Join-Path $runtime 'InstallPedBatch.ps1'
[void][Reflection.Assembly]::LoadFrom((Join-Path $runtime 'PedImporter.exe'))
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$root = Join-Path $temp ('PedImporterBatch-' + [guid]::NewGuid().ToString('N'))
$game = Join-Path $root 'GTA'
$source = Join-Path $root 'models'
$pack = if ($PedSelectorArchive) { 'pedselector' } else { 'addonpeds' }
$archiveName = "mods/update/x64/dlcpacks/$pack/dlc.rpf"
$archive = Join-Path $game $archiveName
$meta = Join-Path $root 'UserMods/ap_m.xml'
$favorites = Join-Path $game 'menyooStuff/FavouritePeds.xml'
$job = Join-Path $root 'job.xml'
$plan = Join-Path $root 'plan.xml'
$last = $archive + '.pedimporter-last.xml'
function Invoke-TestWorker([string[]]$Options, [string]$ExpectedError) {
    $ErrorActionPreference = 'Continue'
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $worker -Job $job @Options 2>&1
    $exitCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($ExpectedError) {
        if ($exitCode -eq 0 -or ($output -join ' ') -notmatch $ExpectedError) { throw "Expected $ExpectedError. $output" }
    } elseif ($exitCode -ne 0) { throw ($output | Select-Object -Last 12 | Out-String) }
}
try {
    foreach ($dir in $source,(Split-Path $archive),(Split-Path $meta),(Split-Path $favorites),(Join-Path $game 'scripts')) {
        [void][IO.Directory]::CreateDirectory($dir)
    }
    [IO.File]::WriteAllText((Join-Path $game 'GTA5.exe'),'')
    if ($PedSelectorArchive) { [IO.File]::Copy((Get-Item -LiteralPath $PedSelectorArchive).FullName,$archive) }
    else { [IO.File]::Copy((Join-Path $GameDirectory $archiveName),$archive) }
    [IO.File]::Copy($Metadata,$meta)
    [IO.File]::Copy((Join-Path $GameDirectory 'menyooStuff/FavouritePeds.xml'),$favorites)
    $before = @(Get-FileHash -LiteralPath $archive,$meta,$favorites)
    $fixture = (Get-Item -LiteralPath $FixtureYdd).FullName
    foreach ($i in 1..$Count) {
        foreach ($ext in '.ydd','.ytd','.yft','.ymt') {
            [IO.File]::Copy([IO.Path]::ChangeExtension($fixture,$ext),(Join-Path $source ("pi_batch_$i" + $ext)))
        }
    }
    $models = [ModPack.PedImporter.Catalog]::Scan($source)
    if ($models.Count -ne $Count -or @($models | Where-Object { !$_.Selected -or $_.PedType -cne 'Male' -or $_.Streamed }).Count) {
        throw 'Unexpected scan defaults'
    }
    $doc = [xml]'<Job><Game/><Source/><Metadata/><CodeWalkerCore/></Job>'
    $doc.Job.Game = [string]$game
    $doc.Job.Source = [string]$source
    $doc.Job.Metadata = [string]$meta
    $doc.Job.CodeWalkerCore = [string]$CodeWalkerCore
    foreach ($model in $models) {
        $ped = $doc.CreateElement('Ped')
        $ped.SetAttribute('name',$model.Name)
        $ped.SetAttribute('type',$model.PedType)
        $ped.SetAttribute('streamed',$model.Streamed.ToString().ToLowerInvariant())
        [void]$doc.Job.AppendChild($ped)
    }
    $doc.Save($job)
    $selector = Join-Path $game 'scripts/PedSelector.dll'
    [IO.File]::WriteAllText($selector,'')
    Invoke-TestWorker @('-PlanOutput',$plan) 'Ped Selector'
    [IO.File]::Delete($selector)
    Invoke-TestWorker @('-PlanOutput',$plan)
    if (([xml][IO.File]::ReadAllText($plan)).InstallPlan.archivePath -ne $archive) { throw 'Wrong DLC selected' }
    if ($PedSelectorArchive) {
        $other = Join-Path $game 'mods/update/x64/dlcpacks/addonpeds/dlc.rpf'
        [void][IO.Directory]::CreateDirectory((Split-Path $other))
        [IO.File]::WriteAllText($other,'untouched')
        Invoke-TestWorker @('-PlanOutput',$plan) 'оба DLC'
        $choice = $doc.CreateElement('Pack')
        $choice.InnerText = 'pedselector'
        [void]$doc.Job.AppendChild($choice)
        $doc.Save($job)
    }
    Invoke-TestWorker @('-ApprovedPlan',$plan)
    $list = [xml][IO.File]::ReadAllText($meta)
    $added = @($list.SelectNodes('/CPedModelInfo__InitDataList/InitDatas/Item') | Where-Object { $_.Name -like 'pi_batch_*' })
    if ($added.Count -ne $Count -or @($added | Where-Object { $_.Pedtype -ne 'CIVMALE' -or $_.IsStreamedGfx.value -ne 'false' }).Count) {
        throw 'Wrong registration in selector list'
    }
    $fav = [xml][IO.File]::ReadAllText($favorites)
    if (@($fav.FavouritePeds.Ped | Where-Object customName -like 'pi_batch_*').Count -ne $Count) { throw 'Batch favorites missing' }
    Write-Host "PASS: $Count Male/non-streamed models, original archive and selector list checked."
    $receiptHash = (Get-FileHash -LiteralPath $last).Hash
    $afterArchive = (Get-FileHash -LiteralPath $archive).Hash
    $saved = [IO.File]::ReadAllBytes($meta)
    [IO.File]::AppendAllText($meta,' ')
    Invoke-TestWorker @('-UndoHash',$receiptHash) 'После импорта файл изменился'
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $afterArchive) { throw 'Partial undo despite conflict' }
    [IO.File]::WriteAllBytes($meta,$saved)
    Invoke-TestWorker @('-UndoHash',$receiptHash)
    if ($PedSelectorArchive -and [IO.File]::ReadAllText($other) -ne 'untouched') { throw 'Other DLC was changed' }
    foreach ($file in $before) {
        if ((Get-FileHash -LiteralPath $file.Path).Hash -ne $file.Hash) { throw "Undo mismatch: $($file.Path)" }
    }
    Write-Host 'PASS: refused changed metadata and restored all three original SHA-256 hashes.'
} finally {
    if ([IO.Path]::GetFullPath($root).StartsWith($temp + '\PedImporterBatch-', [StringComparison]::OrdinalIgnoreCase) -and
        (Test-Path -LiteralPath $root)) { Remove-Item -LiteralPath $root -Recurse -Force }
}
