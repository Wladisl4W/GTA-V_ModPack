param(
    [string]$CodeWalkerCore = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'CodeWalker30_dev46/CodeWalker.Core.dll'),
    [string]$FixtureRoot = '',
    [string]$FixtureName = 'sf_the_thing_symbiote_thi_eac1cd'
)
$ErrorActionPreference = 'Stop'
$repo = (Split-Path (Split-Path (Split-Path (Split-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) -Parent) -Parent) -Parent) -Parent)
$runtime = Join-Path $repo 'scripts/ReloaderPlugins/Tools/PedImporter/Files/Runtime'
$script = Join-Path $runtime 'InstallPedBatch.ps1'
if (-not $FixtureRoot) { $FixtureRoot = Join-Path $repo 'development/!PEDS/Готовые педы' }
if (-not (Test-Path -LiteralPath $CodeWalkerCore) -or -not (Test-Path -LiteralPath $script)) {
    throw 'Build PedImporter and provide CodeWalker.Core.dll before the full-import test.'
}
foreach ($ext in '.ydd','.ytd','.yft','.ymt') {
    if (-not (Test-Path -LiteralPath (Join-Path $FixtureRoot ($FixtureName+$ext)))) {
        throw 'The local PED resource fixture is missing.'
    }
}
[void][Reflection.Assembly]::LoadFrom($CodeWalkerCore)
$tempBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$root = Join-Path $tempBase ('PedImporterFullTest-' + [guid]::NewGuid().ToString('N'))
$resolved = [IO.Path]::GetFullPath($root)
if (-not $resolved.StartsWith($tempBase + '\PedImporterFullTest-', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Unexpected test directory.'
}
try {
    $game = Join-Path $root 'GTA V'
    $archiveDir = Join-Path $game 'mods/update/x64/dlcpacks/addonpeds'
    $source = Join-Path $root 'source'
    $metadata = Join-Path $root 'UserMods/ap_m.xml'
    $favorites = Join-Path $game 'menyooStuff/FavouritePeds.xml'
    foreach ($dir in @($archiveDir,$source,(Split-Path $metadata -Parent),(Split-Path $favorites -Parent))) {
        [IO.Directory]::CreateDirectory($dir) | Out-Null
    }
    [IO.File]::WriteAllBytes((Join-Path $game 'GTA5.exe'),[byte[]]@())
    [IO.File]::WriteAllText($metadata,'<CPedModelInfo__InitDataList><InitDatas><Item><Name>template</Name><Pedtype>CIVFEMALE</Pedtype><ClipDictionaryName>move_f@generic</ClipDictionaryName><IsStreamedGfx value="true"/></Item></InitDatas></CPedModelInfo__InitDataList>')
    [IO.File]::WriteAllText($favorites,'<FavouritePeds/>')
    $outer = [CodeWalker.GameFiles.RpfFile]::CreateNew($archiveDir,'dlc.rpf',[CodeWalker.GameFiles.RpfEncryption]::OPEN)
    $app = '<CDataFileMgr__ContentsOfDataFileXml><dataFiles><Item><filename>o_addonpeds:/peds.rpf</filename><fileType>PEDSTREAM_FILE</fileType></Item><Item><filename>user:/UserMods/ap_m.xml</filename><fileType>PED_METADATA_FILE</fileType></Item></dataFiles></CDataFileMgr__ContentsOfDataFileXml>'
    [void][CodeWalker.GameFiles.RpfFile]::CreateFile($outer.Root,'appdata.xml',[Text.Encoding]::UTF8.GetBytes($app),$false)
    [void][CodeWalker.GameFiles.RpfFile]::CreateNew($outer.Root,'peds.rpf',[CodeWalker.GameFiles.RpfEncryption]::OPEN)
    $archive = Join-Path $archiveDir 'dlc.rpf'
    $nameA = 'codex_test_a_' + [guid]::NewGuid().ToString('N').Substring(0,8)
    $nameB = 'codex_test_b_' + [guid]::NewGuid().ToString('N').Substring(0,8)
    $names = @($nameA,$nameB)
    if ($names.Count -ne 2) { throw 'Expected two test models' }
    foreach ($name in $names) {
        foreach ($ext in '.ydd','.ytd','.yft','.ymt') {
            [IO.File]::Copy((Join-Path $FixtureRoot ($FixtureName+$ext)),(Join-Path $source ($name+$ext)))
        }
        $folder = Join-Path $source $name
        [IO.Directory]::CreateDirectory((Join-Path $folder 'subdir')) | Out-Null
        [IO.File]::Copy((Join-Path $FixtureRoot ($FixtureName+'.ytd')),(Join-Path $folder 'extra.ytd'))
        [IO.File]::Copy((Join-Path $FixtureRoot ($FixtureName+'.ytd')),(Join-Path $folder 'subdir/more.ytd'))
    }
    $writeJob = {
        param([string]$name)
        $job = '<Job><Game>'+[Security.SecurityElement]::Escape($game)+'</Game><Source>'+
            [Security.SecurityElement]::Escape($source)+'</Source><CodeWalkerCore>'+
            [Security.SecurityElement]::Escape($CodeWalkerCore)+'</CodeWalkerCore><Metadata>'+
            [Security.SecurityElement]::Escape($metadata)+'</Metadata><Ped name="'+$name+
            '" type="Female" streamed="true"/></Job>'
        [IO.File]::WriteAllText((Join-Path $root 'job.xml'),$job)
    }
    & $writeJob ($names[0])
    $planPath = Join-Path $root 'plan.xml'
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -PlanOutput $planPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Plan failed: $output" }
    $plan = [xml][IO.File]::ReadAllText($planPath)
    if ($plan.InstallPlan.spaceOk -ne 'true' -or $plan.InstallPlan.Ped.archive -ne 'Будет установлен' -or
        $plan.InstallPlan.Ped.registration -ne 'Будет зарегистрирован' -or
        $plan.InstallPlan.Ped.favorite -ne 'Будет добавлен') { throw 'Plan statuses missing' }
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -ApprovedPlan $planPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Full install failed: $output" }
    $rpf = [CodeWalker.GameFiles.RpfFile]::new($archive,'addonpeds/dlc.rpf')
    $rpf.ScanStructure($null,$null)
    $peds = @($rpf.Children | Where-Object Name -ieq 'peds.rpf')[0]
    foreach ($ext in '.ydd','.ytd','.yft','.ymt') {
        if (-not @($peds.Root.Files | Where-Object Name -ieq ($names[0]+$ext)).Count) { throw "RPF missing $ext" }
    }
    $stream = @($peds.Root.Directories | Where-Object Name -ieq $names[0])[0]
    if (-not $stream -or -not @($stream.Files | Where-Object Name -ieq 'extra.ytd').Count -or
        -not @($stream.Directories | Where-Object Name -ieq 'subdir').Count) { throw 'Streamed files missing' }
    $meta = [xml][IO.File]::ReadAllText($metadata)
    $new = @($meta.SelectNodes('/CPedModelInfo__InitDataList/InitDatas/Item') | Where-Object Name -eq $names[0])
    if ($new.Count -ne 1 -or $new[0].Pedtype -ne 'CIVFEMALE' -or $new[0].IsStreamedGfx.value -ne 'true') {
        throw 'AddonPeds registration missing'
    }
    $favorite = [xml][IO.File]::ReadAllText($favorites)
    if (-not @($favorite.FavouritePeds.Ped | Where-Object customName -eq $names[0]).Count) {
        throw 'Menyoo favorite missing'
    }
    $archiveHash = (Get-FileHash -LiteralPath $archive).Hash
    $metaHash = (Get-FileHash -LiteralPath $metadata).Hash
    $favoriteHash = (Get-FileHash -LiteralPath $favorites).Hash
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -PlanOutput $planPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Repeat plan failed: $output" }
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -ApprovedPlan $planPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Repeat import was not idempotent' }
    $originalMeta = [IO.File]::ReadAllBytes($metadata)
    try {
        $wrongMeta = [IO.File]::ReadAllText($metadata).Replace(
            '<Name>'+$names[0]+'</Name><Pedtype>CIVFEMALE',
            '<Name>'+$names[0]+'</Name><Pedtype>CIVMALE')
        [IO.File]::WriteAllText($metadata,$wrongMeta)
        $ErrorActionPreference = 'Continue'
        $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -PlanOutput $planPath 2>&1
        $exit = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop'; [IO.File]::WriteAllBytes($metadata,$originalMeta) }
    if ($exit -eq 0 -or ($output -join ' ') -notmatch 'Конфликт регистрации') { throw 'Mismatched metadata was accepted' }
    & $writeJob ($names[1])
    $invalidResource = Join-Path $source ($names[1]+'.ydd')
    $originalResource = [IO.File]::ReadAllBytes($invalidResource)
    try {
        [IO.File]::WriteAllText($invalidResource,'This is not a GTA resource.')
        $ErrorActionPreference = 'Continue'
        $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -PlanOutput $planPath 2>&1
        $exit = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop'; [IO.File]::WriteAllBytes($invalidResource,$originalResource) }
    if ($exit -eq 0 -or ($output -join ' ') -notmatch 'RSC7') { throw 'Invalid resource was accepted' }
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -PlanOutput $planPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Second plan failed: $output" }
    try {
        [IO.File]::AppendAllText($invalidResource,'changed after preview')
        $ErrorActionPreference = 'Continue'
        $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -ApprovedPlan $planPath 2>&1
        $exit = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop'; [IO.File]::WriteAllBytes($invalidResource,$originalResource) }
    if ($exit -eq 0 -or ($output -join ' ') -notmatch 'Исходные файлы изменились') { throw 'Changed source was accepted after preview' }
    $originalFavorites = [IO.File]::ReadAllBytes($favorites)
    try {
        [IO.File]::AppendAllText($favorites,' ')
        $ErrorActionPreference = 'Continue'
        $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -ApprovedPlan $planPath 2>&1
        $exit = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop'; [IO.File]::WriteAllBytes($favorites,$originalFavorites) }
    if ($exit -eq 0 -or ($output -join ' ') -notmatch 'Файлы установки изменились') { throw 'Changed target was accepted after preview' }
    $lock = [IO.File]::Open($favorites,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    try {
        $ErrorActionPreference = 'Continue'
        $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -ApprovedPlan $planPath 2>&1
        $exit = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop'; $lock.Dispose() }
    if ($exit -eq 0 -or ($output -join ' ') -notmatch 'Архив установлен' -or
        ($output -join ' ') -notmatch 'Регистрация обновлена') {
        throw 'Locked favorites did not reach the rollback scenario'
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $archiveHash -or
        (Get-FileHash -LiteralPath $metadata).Hash -ne $metaHash -or
        (Get-FileHash -LiteralPath $favorites).Hash -ne $favoriteHash) {
        throw 'Full import did not roll back after the Menyoo write failed'
    }
    $journal = $archive + '.pedimporter-transaction.xml'
    foreach ($point in @('archive','metadata','favorite')) {
        $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -PlanOutput $planPath 2>&1
        if ($LASTEXITCODE -ne 0) { throw "Crash plan failed ($point): $output" }
        $env:MODPACK_PEDIMPORTER_TEST_CRASH = $point
        try {
            $ErrorActionPreference = 'Continue'
            $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -ApprovedPlan $planPath 2>&1
            $exit = $LASTEXITCODE
        } finally { $ErrorActionPreference = 'Stop'; Remove-Item Env:MODPACK_PEDIMPORTER_TEST_CRASH -ErrorAction SilentlyContinue }
        if ($exit -ne 99 -or -not (Test-Path -LiteralPath $journal)) { throw "Crash hook failed ($point): $output" }
        if ($point -eq 'archive') {
            $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -PlanOutput $planPath 2>&1
        } else {
            $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -RecoverOnly 2>&1
        }
        if ($LASTEXITCODE -ne 0 -or (Test-Path -LiteralPath $journal)) { throw "Recovery failed ($point): $output" }
        if ((Get-FileHash -LiteralPath $archive).Hash -ne $archiveHash -or
            (Get-FileHash -LiteralPath $metadata).Hash -ne $metaHash -or
            (Get-FileHash -LiteralPath $favorites).Hash -ne $favoriteHash) {
            throw "Recovery changed original files ($point)"
        }
    }
    [IO.File]::Delete($favorites)
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -PlanOutput $planPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Plan without Menyoo failed: $output" }
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Job (Join-Path $root 'job.xml') -ApprovedPlan $planPath 2>&1
    if ($LASTEXITCODE -ne 0 -or [IO.File]::Exists($favorites)) { throw "Import without Menyoo failed: $output" }
    Write-Host 'PASS: full import, source pinning, streamed files, Female registration, optional favorites, repeat, rollback and crash recovery.'
} finally {
    if (Test-Path -LiteralPath $root) {
        if (-not ([IO.Path]::GetFullPath($root)).StartsWith($tempBase + '\PedImporterFullTest-', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Refusing to remove unexpected test directory.'
        }
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
