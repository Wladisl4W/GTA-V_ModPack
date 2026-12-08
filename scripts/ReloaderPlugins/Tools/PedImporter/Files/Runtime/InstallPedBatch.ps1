param(
    [Parameter(Mandatory=$true)][string]$Job,
    [string]$PlanOutput,
    [string]$ApprovedPlan,
    [switch]$RecoverOnly
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)

function Report([string]$message) { [Console]::WriteLine($message) }

function Require-File([string]$path, [string]$label) {
    if (-not [IO.File]::Exists($path)) { throw "$label не найден: $path" }
}

function Assert-Resource([string]$path) {
    $extension = [IO.Path]::GetExtension($path).ToLowerInvariant()
    $types = @{ '.ydd'='YddFile'; '.ytd'='YtdFile'; '.yft'='YftFile'; '.ymt'='YmtFile' }
    if (-not $types.ContainsKey($extension)) {
        if ((Get-Item -LiteralPath $path).Length -eq 0) { throw "Пустой streamed-файл: $path" }
        return
    }
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 16 -or [Text.Encoding]::ASCII.GetString($bytes,0,4) -ne 'RSC7') {
        throw "Файл не является ресурсом GTA V (RSC7): $path"
    }
    try {
        $type = ([CodeWalker.GameFiles.RpfFile]).Assembly.GetType('CodeWalker.GameFiles.' + $types[$extension],$true)
        $file = [Activator]::CreateInstance($type)
        $file.Load($bytes)
        $rootName = @{ '.ydd'='DrawableDict'; '.ytd'='TextureDict'; '.yft'='Fragment'; '.ymt'='Meta' }[$extension]
        if (-not $file.Loaded -or $null -eq $file.$rootName) { throw 'Внутренние данные ресурса не прочитаны.' }
    } catch {
        throw "CodeWalker не смог прочитать $path : $($_.Exception.Message)"
    }
}

function Check-Closed {
    if (Get-Process -Name GTA5,GTA5_Enhanced,'AddonPeds Editor' -ErrorAction SilentlyContinue) {
        throw 'Закройте GTA V и AddonPeds Editor перед установкой педов.'
    }
}

function Read-Archive([string]$path) {
    $type = [CodeWalker.GameFiles.RpfFile]
    $rpf = $type.GetConstructor([type[]]@([string],[string])).Invoke([object[]]@([string]$path,[string]'addonpeds/dlc.rpf'))
    $errors = [Collections.Generic.List[string]]::new()
    $onError = [Action[string]] { param($message) $errors.Add($message) }
    $rpf.ScanStructure($null, $onError)
    if ($errors.Count) { throw ('Ошибка чтения RPF: ' + ($errors -join '; ')) }
    $children = @($rpf.Children | Where-Object { $_.Name -ieq 'peds.rpf' })
    if ($children.Count -ne 1) { throw 'В AddonPeds dlc.rpf должен быть один архив peds.rpf.' }
    $nested = $children[0]
    if ($rpf.Encryption.ToString() -ne 'OPEN' -or $nested.Encryption.ToString() -ne 'OPEN') {
        throw 'Для записи нужен открытый архив AddonPeds (RPF encryption OPEN).'
    }
    return @{ Outer=$rpf; Peds=$nested }
}

function Assert-EntryMatches([string]$sourcePath, $entry, $rpf) {
    if (-not $entry) { throw "Файл отсутствует в peds.rpf: $([IO.Path]::GetFileName($sourcePath))" }
    $bytes = [IO.File]::ReadAllBytes($sourcePath)
    if ($bytes.Length -ge 16 -and [Text.Encoding]::ASCII.GetString($bytes,0,4) -eq 'RSC7') {
        $payload = [byte[]]::new($bytes.Length - 16)
        [Array]::Copy($bytes,16,$payload,0,$payload.Length)
        $expected = [CodeWalker.GameFiles.ResourceBuilder]::Decompress($payload)
    } else { $expected = $bytes }
    $actual = $rpf.ExtractFile($entry)
    if (-not [Linq.Enumerable]::SequenceEqual([byte[]]$expected,[byte[]]$actual)) {
        throw "В peds.rpf уже есть файл с другим содержимым: $([IO.Path]::GetFileName($sourcePath)). Автоматическая замена отменена."
    }
}

function Assert-StreamedFiles([string]$sourceRoot, $directory, $rpf) {
    if (-not $directory) { throw "Папка streamed-модели не найдена в peds.rpf: $sourceRoot" }
    foreach ($path in [IO.Directory]::GetFiles($sourceRoot,'*',[IO.SearchOption]::AllDirectories)) {
        $parts = $path.Substring($sourceRoot.Length + 1) -split '[\\/]'
        $current = $directory
        if ($parts.Length -gt 1) {
            foreach ($part in $parts[0..($parts.Length-2)]) {
                $current = @($current.Directories | Where-Object Name -ieq $part | Select-Object -First 1)[0]
                if (-not $current) { throw "В peds.rpf отсутствует папка streamed-модели: $part" }
            }
        }
        $entry = @($current.Files | Where-Object Name -ieq $parts[-1] | Select-Object -First 1)[0]
        Assert-EntryMatches $path $entry $rpf
    }
}

function Restore-Backup([string]$path, [string]$backup) {
    if (-not $backup -or -not [IO.File]::Exists($backup)) { throw "Резервная копия отсутствует: $backup" }
    $temp = $path + '.restore-' + [guid]::NewGuid().ToString('N') + '.tmp'
    $failed = $path + '.failed-before-restore-' + [guid]::NewGuid().ToString('N') + '.bak'
    try {
        [IO.File]::Copy($backup, $temp)
        [IO.File]::Replace($temp, $path, $failed)
    } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}

function File-Hash([string]$path) { return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }

function Assert-PinnedSources([xml]$plan, $files) {
    $approved = @($plan.InstallPlan.SourceFile)
    if ($approved.Count -ne $files.Count) { throw 'Исходные файлы изменились после предпросмотра: изменился их список.' }
    $known = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($row in $approved) {
        $path = [string]$row.path
        if (-not $known.Add($path) -or -not $files.Contains($path) -or
            -not [IO.File]::Exists($path) -or (File-Hash $path) -ne [string]$row.sha256) {
            throw "Исходные файлы изменились после предпросмотра: $path"
        }
    }
}

function Recover-Transaction([string]$journalPath, [string]$archivePath, [string]$metadataPath, [string]$favoritePath) {
    if (-not [IO.File]::Exists($journalPath)) { return }
    $journal = [xml][IO.File]::ReadAllText($journalPath)
    if ($journal.DocumentElement.Name -ne 'PedImporterTransaction') { throw "Неизвестный журнал установки: $journalPath" }
    $rows = @($journal.DocumentElement.SelectNodes('File'))
    if (-not $rows.Count -or $rows.Count -gt 3) { throw "Повреждён журнал установки: $journalPath" }
    $allowed = @($archivePath,$metadataPath,$favoritePath)
    $seenPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($row in $rows) {
        $target = [string]$row.target
        $backup = [string]$row.backup
        $stage = [string]$row.stage
        if ($target -notin $allowed -or -not $seenPaths.Add($target) -or
            -not $backup.StartsWith($target + '.before-pedimporter-',[StringComparison]::OrdinalIgnoreCase) -or
            -not $backup.EndsWith('.bak',[StringComparison]::OrdinalIgnoreCase) -or
            -not $stage.StartsWith($target + '.pedimporter-',[StringComparison]::OrdinalIgnoreCase) -or
            -not $stage.EndsWith('.tmp',[StringComparison]::OrdinalIgnoreCase) -or
            [string]$row.originalHash -notmatch '^[A-Fa-f0-9]{64}$' -or
            [string]$row.stagedHash -notmatch '^[A-Fa-f0-9]{64}$') {
            throw "Неверные данные журнала установки: $journalPath"
        }
        Require-File $target 'Файл для восстановления'
        $currentHash = File-Hash $target
        if ($currentHash -ne [string]$row.originalHash -and $currentHash -ne [string]$row.stagedHash) {
            throw "Файл изменился после прерванной установки: $target. Проверьте журнал: $journalPath"
        }
        if ($currentHash -eq [string]$row.stagedHash -and
            (-not [IO.File]::Exists($backup) -or (File-Hash $backup) -ne [string]$row.originalHash)) {
            throw "Нет исправной резервной копии для $target. Журнал: $journalPath"
        }
    }
    foreach ($row in $rows) {
        $target = [string]$row.target
        if ((File-Hash $target) -ne [string]$row.originalHash) {
            Restore-Backup $target ([string]$row.backup)
            if ((File-Hash $target) -ne [string]$row.originalHash) { throw "Восстановление не удалось: $target" }
            Report "Восстановлен исходный файл: $target"
        }
    }
    [IO.File]::Delete($journalPath)
    foreach ($row in $rows) {
        $stage = [string]$row.stage
        if ([IO.File]::Exists($stage)) { [IO.File]::Delete($stage) }
    }
    Report 'Прерванная установка восстановлена из резервных копий.'
}

$jobXml = [xml][IO.File]::ReadAllText((Get-Item -LiteralPath $Job).FullName)
$game = [IO.Path]::GetFullPath([string]$jobXml.Job.Game)
$source = [IO.Path]::GetFullPath([string]$jobXml.Job.Source)
$core = [IO.Path]::GetFullPath([string]$jobXml.Job.CodeWalkerCore)
$metadata = [IO.Path]::GetFullPath([string]$jobXml.Job.Metadata)
$archive = [IO.Path]::Combine($game,'mods','update','x64','dlcpacks','addonpeds','dlc.rpf')
$favorite = [IO.Path]::Combine($game,'menyooStuff','FavouritePeds.xml')
$journalPath = $archive + '.pedimporter-transaction.xml'
Check-Closed
$recoveryMutex = [Threading.Mutex]::new($false,'Local\ModPackPedImporterCommit')
try {
    try { $recoveryHeld = $recoveryMutex.WaitOne(60000) } catch [Threading.AbandonedMutexException] { $recoveryHeld = $true }
    if (-not $recoveryHeld) { throw 'Другая установка педов ещё записывает данные.' }
    Recover-Transaction $journalPath $archive $metadata $favorite
} finally {
    if ($recoveryHeld) { $recoveryMutex.ReleaseMutex() }
    $recoveryMutex.Dispose()
}
if ($RecoverOnly) { exit 0 }
$models = @($jobXml.Job.Ped | ForEach-Object {
    [pscustomobject]@{ Name=[string]$_.name; PedType=[string]$_.type; Streamed=([string]$_.streamed -eq 'true') }
})
if (-not $models.Count) { throw 'Не выбраны педы для установки.' }
Require-File ([IO.Path]::Combine($game,'GTA5.exe')) 'GTA V'
Require-File $archive 'Архив AddonPeds'
Require-File $favorite 'Избранное Menyoo'
Require-File $metadata 'Регистрация AddonPeds (ap_m.xml)'
Require-File $core 'CodeWalker.Core.dll'
if (-not [IO.Directory]::Exists($source)) { throw "Папка моделей не найдена: $source" }
Check-Closed
Add-Type -Path $core
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'PedImporter.exe'))

$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$required = @('.ydd','.ytd','.yft','.ymt')
$modelFiles = @{}
$sourcePaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($model in $models) {
    if ($model.Name -notmatch '^[^\\/:*?"<>|.][^\\/:*?"<>|]*$' -or $model.Name.EndsWith(' ')) {
        throw "Недопустимое имя модели: $($model.Name)"
    }
    if (-not $seen.Add($model.Name)) { throw "Модель выбрана повторно: $($model.Name)" }
    if ($model.PedType -notin @('Male','Female')) { throw "Выберите Male или Female для $($model.Name)." }
    $files = @()
    foreach ($ext in $required) {
        $path = [IO.Path]::Combine($source,$model.Name + $ext)
        Require-File $path "Файл модели $($model.Name)"
        Assert-Resource $path
        $files += $path
    }
    if ($model.Streamed) {
        $streamFolder = [IO.Path]::Combine($source,$model.Name)
        if (-not [IO.Directory]::Exists($streamFolder)) { throw "Папка streamed-модели не найдена: $streamFolder" }
        $files += @(Get-ChildItem -LiteralPath $streamFolder -File -Recurse | ForEach-Object FullName)
        if ($files.Count -eq 4) { throw "Папка streamed-модели пуста: $streamFolder" }
        foreach ($path in $files | Where-Object { $_.StartsWith($streamFolder + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) }) {
            Assert-Resource $path
        }
    }
    $modelFiles[$model.Name] = $files
    foreach ($path in $files) { [void]$sourcePaths.Add($path) }
}

if ($ApprovedPlan) {
    $approved = [xml][IO.File]::ReadAllText([IO.Path]::GetFullPath($ApprovedPlan))
    if ($approved.DocumentElement.Name -ne 'InstallPlan' -or [string]$approved.InstallPlan.game -ne $game -or
        [string]$approved.InstallPlan.source -ne $source -or [string]$approved.InstallPlan.metadata -ne $metadata -or
        [string]$approved.InstallPlan.archiveHash -ne (File-Hash $archive) -or
        [string]$approved.InstallPlan.metadataHash -ne (File-Hash $metadata) -or
        [string]$approved.InstallPlan.favoriteHash -ne (File-Hash $favorite)) {
        throw 'Файлы установки изменились после предпросмотра. Проверьте модели заново.'
    }
    $approvedModels = @($approved.InstallPlan.Ped)
    if ($approvedModels.Count -ne $models.Count) { throw 'Выбранные педы изменились после предпросмотра.' }
    foreach ($model in $models) {
        if (@($approvedModels | Where-Object { $_.name -eq $model.Name -and $_.type -eq $model.PedType -and
            $_.streamed -eq $model.Streamed.ToString().ToLowerInvariant() }).Count -ne 1) {
            throw "Выбор модели изменился после предпросмотра: $($model.Name)"
        }
    }
    Assert-PinnedSources $approved $sourcePaths
} elseif (-not $PlanOutput) { throw 'Для установки требуется утверждённый предпросмотр.' }

$existingFavorites = [ModPack.PedImporter.Catalog]::ReadFavoriteHashes($game)
$favoriteHash = File-Hash $favorite
$archiveState = Read-Archive $archive
$archiveOriginal = Get-Item -LiteralPath $archive
$archiveLength = $archiveOriginal.Length
$archiveStamp = $archiveOriginal.LastWriteTimeUtc
$existingFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($entry in $archiveState.Peds.Root.Files) { [void]$existingFiles.Add($entry.Name) }
$existingFolders = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($entry in $archiveState.Peds.Root.Directories) { [void]$existingFolders.Add($entry.Name) }
$toArchive = [Collections.Generic.List[object]]::new()
$archiveStatus = @{}
foreach ($model in $models) {
    $found = @($required | Where-Object { $existingFiles.Contains($model.Name + $_) }).Count
    $folder = $existingFolders.Contains($model.Name)
    if ($found -ne 0 -and $found -ne 4) { throw "В peds.rpf уже есть часть файлов $($model.Name). Исправьте эту модель вручную перед импортом." }
    if ($found -eq 0 -and $folder) { throw "В peds.rpf уже есть папка $($model.Name) без основных файлов." }
    if ($found -eq 4 -and $model.Streamed -and -not $folder) { throw "В peds.rpf уже есть $($model.Name), но нет папки streamed-файлов." }
    if ($found -eq 4 -and -not $model.Streamed -and $folder) { throw "В peds.rpf уже есть папка $($model.Name), но модель отмечена как нестриминговая." }
    if ($found -eq 4) {
        $archiveStatus[$model.Name] = 'Уже установлен'
        foreach ($ext in $required) {
            $entry = @($archiveState.Peds.Root.Files | Where-Object Name -ieq ($model.Name + $ext) | Select-Object -First 1)[0]
            Assert-EntryMatches ([IO.Path]::Combine($source,$model.Name + $ext)) $entry $archiveState.Peds
        }
        if ($model.Streamed) {
            $directory = @($archiveState.Peds.Root.Directories | Where-Object Name -ieq $model.Name | Select-Object -First 1)[0]
            Assert-StreamedFiles ([IO.Path]::Combine($source,$model.Name)) $directory $archiveState.Peds
        }
    }
    if ($found -eq 0) { $toArchive.Add($model); $archiveStatus[$model.Name] = 'Будет установлен' }
}

$utf8 = New-Object System.Text.UTF8Encoding($false,$true)
$metaBytes = [IO.File]::ReadAllBytes($metadata)
$bom = $metaBytes.Length -ge 3 -and $metaBytes[0] -eq 239 -and $metaBytes[1] -eq 187 -and $metaBytes[2] -eq 191
$metaText = $utf8.GetString($metaBytes, $(if ($bom) {3} else {0}), $metaBytes.Length - $(if ($bom) {3} else {0}))
$metaDoc = [xml]$metaText
$items = @($metaDoc.SelectNodes('/CPedModelInfo__InitDataList/InitDatas/Item'))
if (-not $items.Count) { throw 'ap_m.xml пуст или имеет неизвестную структуру.' }
$registered = @{}
foreach ($item in $items) {
    $name = [string]$item.Name
    if (-not $registered.ContainsKey($name)) { $registered[$name] = [Collections.Generic.List[object]]::new() }
    $registered[$name].Add($item)
}
$newMetadata = [Collections.Generic.List[object]]::new()
$registrationStatus = @{}
foreach ($model in $models) {
    $pedType = if ($model.PedType -eq 'Female') { 'CIVFEMALE' } else { 'CIVMALE' }
    $streamed = if ($model.Streamed) { 'true' } else { 'false' }
    if ($registered.ContainsKey($model.Name)) {
        foreach ($entry in $registered[$model.Name]) {
            if ($entry.Pedtype -ne $pedType -or $entry.IsStreamedGfx.GetAttribute('value') -ne $streamed) {
                throw "Конфликт регистрации $($model.Name): в ap_m.xml указано $($entry.Pedtype) / Streamed=$($entry.IsStreamedGfx.GetAttribute('value')), выбрано $pedType / Streamed=$streamed."
            }
        }
        $registrationStatus[$model.Name] = 'Уже зарегистрирован'
    } else {
        $newMetadata.Add($model)
        $registrationStatus[$model.Name] = 'Будет зарегистрирован'
    }
}
$inserts = [Text.StringBuilder]::new()
foreach ($model in $newMetadata) {
    $pedType = if ($model.PedType -eq 'Female') { 'CIVFEMALE' } else { 'CIVMALE' }
    $streamed = if ($model.Streamed) { 'true' } else { 'false' }
    $templates = @($items | Where-Object {
        $_.Pedtype -eq $pedType -and $_.IsStreamedGfx.GetAttribute('value') -eq $streamed
    })
    if (-not $templates.Count) { throw "В ap_m.xml нет шаблона $pedType / streamed=$streamed для $($model.Name)." }
    $clip = if ($model.PedType -eq 'Female') { 'move_f@generic' } else { 'move_m@generic' }
    $template = @($templates | Where-Object ClipDictionaryName -eq $clip | Select-Object -First 1)
    if (-not $template.Count) { $template = @($templates | Select-Object -First 1) }
    $newItem = $template[0].CloneNode($true)
    $newItem.SelectSingleNode('Name').InnerText = $model.Name
    [void]$inserts.Append($newItem.OuterXml)
}
$closeTag = '</InitDatas>'
$position = $metaText.LastIndexOf($closeTag,[StringComparison]::Ordinal)
if ($position -lt 0 -or $position -ne $metaText.IndexOf($closeTag,[StringComparison]::Ordinal)) {
    throw 'Неизвестная структура ap_m.xml: закрывающий тег InitDatas не найден однозначно.'
}
$updatedMeta = $metaText.Insert($position,$inserts.ToString())
$verifiedMeta = [xml]$updatedMeta
if (@($verifiedMeta.SelectNodes('/CPedModelInfo__InitDataList/InitDatas/Item')).Count -ne $items.Count + $newMetadata.Count) {
    throw 'Проверка записей ap_m.xml не прошла.'
}
$newFavorites = @($models | Where-Object { -not $existingFavorites.Contains([ModPack.PedImporter.Catalog]::Hash($_.Name)) })
$favoriteStatus = @{}
foreach ($model in $models) {
    $favoriteStatus[$model.Name] = if ($existingFavorites.Contains([ModPack.PedImporter.Catalog]::Hash($model.Name))) {
        'Уже в избранном'
    } else { 'Будет добавлен' }
}
$spaceNeeded = @{}
$spaceItems = @()
if ($toArchive.Count) {
    [long]$newBytes = 0
    foreach ($model in $toArchive) {
        foreach ($path in $modelFiles[$model.Name]) { $newBytes += (Get-Item -LiteralPath $path).Length }
    }
    $spaceItems += @{ Path=$archive; Bytes=([long]$archiveLength * 3 + $newBytes * 3 + 134217728L) }
}
if ($newMetadata.Count) { $spaceItems += @{ Path=$metadata; Bytes=([long]$metaBytes.Length * 3 + 10485760L) } }
if ($newFavorites.Count) { $spaceItems += @{ Path=$favorite; Bytes=([long](Get-Item -LiteralPath $favorite).Length * 3 + 10485760L) } }
foreach ($item in $spaceItems) {
    $drive = [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($item.Path))
    if (-not $spaceNeeded.ContainsKey($drive)) { $spaceNeeded[$drive] = [long]0 }
    $spaceNeeded[$drive] += [long]$item.Bytes
}
$spaceFree = @{}
$spaceOk = $true
foreach ($drive in $spaceNeeded.Keys) {
    $spaceFree[$drive] = [IO.DriveInfo]::new($drive).AvailableFreeSpace
    if ($spaceFree[$drive] -lt $spaceNeeded[$drive]) { $spaceOk = $false }
}
if ($PlanOutput) {
    $plan = [Xml.XmlDocument]::new()
    $planRoot = $plan.CreateElement('InstallPlan')
    $planRoot.SetAttribute('spaceOk',$spaceOk.ToString().ToLowerInvariant())
    $planRoot.SetAttribute('game',$game)
    $planRoot.SetAttribute('source',$source)
    $planRoot.SetAttribute('metadata',$metadata)
    $planRoot.SetAttribute('archiveHash',(File-Hash $archive))
    $planRoot.SetAttribute('metadataHash',(File-Hash $metadata))
    $planRoot.SetAttribute('favoriteHash',(File-Hash $favorite))
    [void]$plan.AppendChild($planRoot)
    foreach ($model in $models) {
        $row = $plan.CreateElement('Ped')
        $row.SetAttribute('name',$model.Name)
        $row.SetAttribute('type',$model.PedType)
        $row.SetAttribute('streamed',$model.Streamed.ToString().ToLowerInvariant())
        $row.SetAttribute('archive',$archiveStatus[$model.Name])
        $row.SetAttribute('registration',$registrationStatus[$model.Name])
        $row.SetAttribute('favorite',$favoriteStatus[$model.Name])
        [void]$planRoot.AppendChild($row)
    }
    foreach ($path in $sourcePaths) {
        $row = $plan.CreateElement('SourceFile')
        $row.SetAttribute('path',$path)
        $row.SetAttribute('sha256',(File-Hash $path))
        [void]$planRoot.AppendChild($row)
    }
    foreach ($drive in $spaceNeeded.Keys) {
        $row = $plan.CreateElement('Drive')
        $row.SetAttribute('root',$drive)
        $row.SetAttribute('requiredBytes',[string]$spaceNeeded[$drive])
        $row.SetAttribute('freeBytes',[string]$spaceFree[$drive])
        [void]$planRoot.AppendChild($row)
    }
    [IO.File]::WriteAllText([IO.Path]::GetFullPath($PlanOutput),$plan.OuterXml,[Text.UTF8Encoding]::new($false))
    exit 0
}
Report ("Проверено: моделей {0}; файлы в RPF {1}; регистрация {2}; избранное {3}." -f $models.Count,$toArchive.Count,$newMetadata.Count,$newFavorites.Count)
if (-not $toArchive.Count -and -not $newMetadata.Count -and -not $newFavorites.Count) {
    Report 'Все выбранные педы уже установлены и добавлены в избранное.'
    exit 0
}
if (-not $spaceOk) {
    $details = @($spaceNeeded.Keys | ForEach-Object { "$_ свободно $($spaceFree[$_]) байт, нужно $($spaceNeeded[$_]) байт" }) -join '; '
    throw "Недостаточно места для копий и установки: $details"
}

$tag = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8)
$archiveStage = $archive + '.pedimporter-' + $tag + '.tmp'
$metadataStage = $metadata + '.pedimporter-' + $tag + '.tmp'
$favoriteStage = $favorite + '.pedimporter-' + $tag + '.tmp'
$archiveBackup = $archive + '.before-pedimporter-' + $tag + '.bak'
$metadataBackup = $metadata + '.before-pedimporter-' + $tag + '.bak'
$favoriteBackup = $favorite + '.before-pedimporter-' + $tag + '.bak'
$stageManifest = $Job + '.stage'
$commitMutex = [Threading.Mutex]::new($false,'Local\ModPackPedImporterCommit')
$commitHeld = $false
try {
    [IO.File]::WriteAllLines($stageManifest,[string[]]@($archiveStage,$metadataStage,$favoriteStage))
    if ($toArchive.Count) {
        Report 'Подготавливаю копию dlc.rpf...'
        [IO.File]::Copy($archive,$archiveStage)
        $staged = Read-Archive $archiveStage
        foreach ($model in $toArchive) {
            $files = $modelFiles[$model.Name]
            foreach ($ext in $required) {
                $path = @($files | Where-Object { $_.Equals([IO.Path]::Combine($source,$model.Name + $ext),[StringComparison]::OrdinalIgnoreCase) })[0]
                [void][CodeWalker.GameFiles.RpfFile]::CreateFile($staged.Peds.Root,$model.Name + $ext,[IO.File]::ReadAllBytes($path),$false)
            }
            if ($model.Streamed) {
                $directory = [CodeWalker.GameFiles.RpfFile]::CreateDirectory($staged.Peds.Root,$model.Name)
                $streamRoot = [IO.Path]::Combine($source,$model.Name)
                foreach ($path in $files | Where-Object { $_.StartsWith($streamRoot + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) }) {
                    $relative = $path.Substring($streamRoot.Length + 1)
                    $parts = $relative -split '[\\/]'
                    $current = $directory
                    if ($parts.Length -gt 1) {
                        foreach ($part in $parts[0..($parts.Length-2)]) {
                            $next = @($current.Directories | Where-Object Name -ieq $part | Select-Object -First 1)
                            $current = if ($next.Count) { $next[0] } else { [CodeWalker.GameFiles.RpfFile]::CreateDirectory($current,$part) }
                        }
                    }
                    [void][CodeWalker.GameFiles.RpfFile]::CreateFile($current,$parts[-1],[IO.File]::ReadAllBytes($path),$false)
                }
            }
            Report ("Архив: добавлен {0}" -f $model.Name)
        }
        $check = Read-Archive $archiveStage
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($entry in $check.Peds.Root.Files) { [void]$names.Add($entry.Name) }
        foreach ($entry in $archiveState.Peds.Root.Files) {
            if (-not $names.Contains($entry.Name)) { throw "После записи исчез исходный файл RPF: $($entry.Name)" }
        }
        foreach ($model in $toArchive) {
            foreach ($ext in $required) {
                $fileName = $model.Name + $ext
                if (-not $names.Contains($fileName)) { throw "RPF не содержит $fileName после записи." }
                $entry = @($check.Peds.Root.Files | Where-Object Name -ieq $fileName)[0]
                Assert-EntryMatches ([IO.Path]::Combine($source,$fileName)) $entry $check.Peds
            }
            if ($model.Streamed) {
                $directory = @($check.Peds.Root.Directories | Where-Object Name -ieq $model.Name | Select-Object -First 1)[0]
                Assert-StreamedFiles ([IO.Path]::Combine($source,$model.Name)) $directory $check.Peds
            }
        }
        Report 'Копия dlc.rpf повторно прочитана и проверена.'
    }
    if ($newMetadata.Count) {
        [IO.File]::WriteAllText($metadataStage,$updatedMeta,(New-Object System.Text.UTF8Encoding($bom)))
        $testMeta = [xml][IO.File]::ReadAllText($metadataStage)
        if (@($testMeta.SelectNodes('/CPedModelInfo__InitDataList/InitDatas/Item')).Count -ne $items.Count + $newMetadata.Count) {
            throw 'Проверка сохранённого ap_m.xml не прошла.'
        }
    }
    if ($newFavorites.Count) {
        $favoriteDoc = [Xml.XmlDocument]::new()
        $favoriteDoc.PreserveWhitespace = $true
        $favoriteDoc.Load($favorite)
        if ($favoriteDoc.DocumentElement.Name -ne 'FavouritePeds') { throw 'Неизвестная структура FavouritePeds.xml.' }
        foreach ($model in $newFavorites) {
            $ped = $favoriteDoc.CreateElement('Ped')
            $ped.SetAttribute('hash',('0x' + [ModPack.PedImporter.Catalog]::Hash($model.Name).ToString('x8')))
            $ped.SetAttribute('customName',$model.Name)
            [void]$favoriteDoc.DocumentElement.AppendChild($ped)
        }
        $favoriteDoc.Save($favoriteStage)
        $checkFavorite = [xml][IO.File]::ReadAllText($favoriteStage)
        if (@($checkFavorite.FavouritePeds.Ped).Count -ne @($favoriteDoc.DocumentElement.SelectNodes('Ped')).Count) {
            throw 'Проверка сохранённого FavouritePeds.xml не прошла.'
        }
    }
    Check-Closed
    $currentArchive = Get-Item -LiteralPath $archive
    if ($currentArchive.Length -ne $archiveLength -or $currentArchive.LastWriteTimeUtc -ne $archiveStamp) {
        throw 'Архив AddonPeds изменился во время подготовки. Установка отменена.'
    }
    if (-not [Linq.Enumerable]::SequenceEqual([byte[]][IO.File]::ReadAllBytes($metadata),[byte[]]$metaBytes)) {
        throw 'ap_m.xml изменился во время подготовки. Установка отменена.'
    }
    if ($ApprovedPlan) { Assert-PinnedSources $approved $sourcePaths }
    if ($favoriteHash -ne (File-Hash $favorite)) {
        throw 'Избранное Menyoo изменилось во время подготовки.'
    }
    if (-not $commitMutex.WaitOne(60000)) { throw 'Другая установка педов ещё записывает данные.' }
    $commitHeld = $true
    if ($ApprovedPlan) { Assert-PinnedSources $approved $sourcePaths }
    $changes = [Collections.Generic.List[object]]::new()
    if ($toArchive.Count) { $changes.Add(@{Target=$archive;Stage=$archiveStage;Backup=$archiveBackup}) }
    if ($newMetadata.Count) { $changes.Add(@{Target=$metadata;Stage=$metadataStage;Backup=$metadataBackup}) }
    if ($newFavorites.Count) { $changes.Add(@{Target=$favorite;Stage=$favoriteStage;Backup=$favoriteBackup}) }
    $journal = [Xml.XmlDocument]::new()
    $journalRoot = $journal.CreateElement('PedImporterTransaction')
    [void]$journal.AppendChild($journalRoot)
    foreach ($change in $changes) {
        $row = $journal.CreateElement('File')
        $row.SetAttribute('target',$change.Target)
        $row.SetAttribute('stage',$change.Stage)
        $row.SetAttribute('backup',$change.Backup)
        $row.SetAttribute('originalHash',(File-Hash $change.Target))
        $row.SetAttribute('stagedHash',(File-Hash $change.Stage))
        [void]$journalRoot.AppendChild($row)
    }
    [IO.File]::WriteAllText($journalPath + '.tmp',$journal.OuterXml,[Text.UTF8Encoding]::new($false))
    [IO.File]::Move($journalPath + '.tmp',$journalPath)
    if ($toArchive.Count) {
        [IO.File]::Replace($archiveStage,$archive,$archiveBackup)
        Report ("Архив установлен. Копия: {0}" -f $archiveBackup)
        if ($env:MODPACK_PEDIMPORTER_TEST_CRASH -eq 'archive') { [Environment]::Exit(99) }
    }
    if ($newMetadata.Count) {
        [IO.File]::Replace($metadataStage,$metadata,$metadataBackup)
        Report ("Регистрация обновлена. Копия: {0}" -f $metadataBackup)
        if ($env:MODPACK_PEDIMPORTER_TEST_CRASH -eq 'metadata') { [Environment]::Exit(99) }
    }
    if ($newFavorites.Count) {
        [IO.File]::Replace($favoriteStage,$favorite,$favoriteBackup)
        Report ("Избранное обновлено. Копия: {0}" -f $favoriteBackup)
        if ($env:MODPACK_PEDIMPORTER_TEST_CRASH -eq 'favorite') { [Environment]::Exit(99) }
    }
    [IO.File]::Delete($journalPath)
    Report ("Готово: файлы {0}, регистрация {1}, избранное {2}." -f $toArchive.Count,$newMetadata.Count,$newFavorites.Count)
} catch {
    $failure = $_
    if ([IO.File]::Exists($journalPath)) {
        try { Recover-Transaction $journalPath $archive $metadata $favorite }
        catch { throw ($failure.Exception.Message + ' Восстановление не завершено: ' + $_.Exception.Message) }
    }
    throw $failure
} finally {
    if ($commitHeld) { $commitMutex.ReleaseMutex() }
    $commitMutex.Dispose()
    if ([IO.File]::Exists($stageManifest)) { [IO.File]::Delete($stageManifest) }
    foreach ($path in @($archiveStage,$metadataStage,$favoriteStage)) {
        if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) }
    }
}
