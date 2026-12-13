param(
    [Parameter(Mandatory=$true)][string]$Job,
    [string]$PlanOutput,
    [string]$ApprovedPlan,
    [switch]$RecoverOnly,
    [string]$UndoHash
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)

trap {
    $cause = $_.Exception.GetBaseException()
    [Console]::Error.WriteLine('PED_IMPORT_ERROR: ' + ($cause.Message -replace '[\r\n]+',' '))
    [Console]::Error.WriteLine($_.ScriptStackTrace)
    exit 1
}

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
    if (Get-Process -Name GTA5,GTA5_Enhanced,'AddonPeds Editor',PedSelector,OpenIV,'CodeWalker RPF Explorer' -ErrorAction SilentlyContinue) {
        throw 'Закройте GTA V, редакторы Ped Selector и AddonPeds, OpenIV и CodeWalker RPF Explorer перед записью.'
    }
}

function Read-Archive([string]$path) {
    $type = [CodeWalker.GameFiles.RpfFile]
    $rpf = $type.GetConstructor([type[]]@([string],[string])).Invoke([object[]]@([string]$path,[string]"$pack/dlc.rpf"))
    $errors = [Collections.Generic.List[string]]::new()
    $onError = [Action[string]] { param($message) $errors.Add($message) }
    $rpf.ScanStructure($null, $onError)
    if ($errors.Count) { throw ('Ошибка чтения RPF: ' + ($errors -join '; ')) }
    $children = @($rpf.Children | Where-Object { $_.Name -ieq 'peds.rpf' })
    if ($children.Count -ne 1) { throw "В $pack/dlc.rpf должен быть один архив peds.rpf." }
    $nested = $children[0]
    if ($rpf.Encryption.ToString() -ne 'OPEN' -or $nested.Encryption.ToString() -ne 'OPEN') {
        throw "Для записи нужен открытый архив $pack (RPF encryption OPEN)."
    }
    return @{ Outer=$rpf; Peds=$nested }
}

function Assert-DlcLayout($state) {
    $app = @($state.Outer.Root.Files | Where-Object Name -ieq 'appdata.xml')
    if ($app.Count -ne 1) { throw "Не найден стандартный appdata.xml в $pack." }
    $xml = [xml][Text.Encoding]::UTF8.GetString($state.Outer.ExtractFile($app[0])).TrimStart([char]0xfeff)
    $files = @($xml.SelectNodes('/CDataFileMgr__ContentsOfDataFileXml/dataFiles/Item'))
    $enable = @($xml.SelectNodes('//filesToEnable/Item') | ForEach-Object InnerText)
    foreach ($pair in @{ PEDSTREAM_FILE=('o_' + $pack + ':/peds.rpf'); PED_METADATA_FILE='user:/UserMods/ap_m.xml' }.GetEnumerator()) {
        $entries = @($files | Where-Object { $_.fileType -eq $pair.Key -and $_.filename -eq $pair.Value })
        if ($entries.Count -ne 1 -or ($entries[0].disabled.value -eq 'true' -and $pair.Value -notin $enable)) {
            throw "В appdata.xml не подтверждено подключение $($pair.Value). Проверьте DLC $pack."
        }
    }
}

function Assert-PreservedEntries($before, $after, [string]$original, [string]$copy) {
    $compare = [ModPack.PedImporter.ArchiveCheck]::new($original,$copy)
    try {
        foreach ($key in 'Outer','Peds') {
            $index = @{}
            foreach ($entry in $after[$key].AllEntries) {
                if ($index.ContainsKey($entry.Path)) { throw "Повтор пути в копии RPF: $($entry.Path)" }
                $index[$entry.Path] = $entry
            }
            foreach ($old in $before[$key].AllEntries) {
                $new = $index[$old.Path]
                if (-not $new -or $new.GetType() -ne $old.GetType() -or $new.Name -cne $old.Name) {
                    throw "Изменилась запись RPF: $($old.Path)"
                }
                if ($old -isnot [CodeWalker.GameFiles.RpfFileEntry] -or ($key -eq 'Outer' -and $old.Name -ieq 'peds.rpf')) { continue }
                if ($old.GetFileSize() -ne $new.GetFileSize() -or $old.IsEncrypted -ne $new.IsEncrypted -or
                    $old.SystemFlags.Value -ne $new.SystemFlags.Value -or $old.GraphicsFlags.Value -ne $new.GraphicsFlags.Value -or
                    $old.FileUncompressedSize -ne $new.FileUncompressedSize) { throw "Изменились параметры RPF: $($old.Path)" }
                $compare.Verify($old.Path,([long]$before[$key].StartPos + 512L * $old.FileOffset),
                    ([long]$after[$key].StartPos + 512L * $new.FileOffset),$old.GetFileSize())
            }
        }
    } finally { $compare.Dispose() }
}

function Assert-NameHash([string]$name) {
    $hash = [ModPack.PedImporter.Catalog]::Hash($name)
    if ($selectedHashes.ContainsKey($hash) -and $selectedHashes[$hash] -ine $name) {
        throw "Одинаковый хеш GTA у моделей $name и $($selectedHashes[$hash]). Выберите другое имя."
    }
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

function Get-FavoriteHash {
    if ([IO.File]::Exists($favorite)) { return File-Hash $favorite }
    return 'absent'
}

function Assert-TargetsUnchanged {
    if ((File-Hash $archive) -ne $archiveHash -or (File-Hash $metadata) -ne $metadataHash -or
        (Get-FavoriteHash) -ne $favoriteHash) {
        throw 'Файлы установки изменились после предпросмотра. Проверьте модели заново.'
    }
}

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

function Recover-Transaction([string]$journalPath, [string]$archivePath, [string]$metadataPath, [string]$favoritePath, [switch]$Undo) {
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
            $backup -notmatch ('^' + [regex]::Escape($target) + '\.before-pedimporter-\d{8}-\d{6}-[a-f0-9]{8}\.bak$') -or
            $stage -notmatch ('^' + [regex]::Escape($target) + '\.pedimporter-\d{8}-\d{6}-[a-f0-9]{8}\.tmp$') -or
            [string]$row.originalHash -notmatch '^[A-Fa-f0-9]{64}$' -or
            [string]$row.stagedHash -notmatch '^[A-Fa-f0-9]{64}$') {
            throw "Неверные данные журнала установки: $journalPath"
        }
        Require-File $target 'Файл для восстановления'
        $currentHash = File-Hash $target
        if ($Undo -and $currentHash -ne [string]$row.stagedHash) {
            throw "После импорта файл изменился. Откат отменён, чтобы сохранить правки: $target"
        }
        if ($currentHash -ne [string]$row.originalHash -and $currentHash -ne [string]$row.stagedHash) {
            throw "Файл изменился после прерванной установки: $target. Проверьте журнал: $journalPath"
        }
        if ($currentHash -eq [string]$row.stagedHash -and
            (-not [IO.File]::Exists($backup) -or (File-Hash $backup) -ne [string]$row.originalHash)) {
            throw "Нет исправной резервной копии для $target. Журнал: $journalPath"
        }
    }
    Check-Closed
    if ($Undo) {
        $pending = $archivePath + '.pedimporter-transaction.xml'
        if ((File-Hash $journalPath) -ne $UndoHash) { throw 'Сведения об импорте изменились. Повторите проверку.' }
        [IO.File]::Move($journalPath,$pending)
        $journalPath = $pending
    }
    foreach ($row in $rows) {
        $target = [string]$row.target
        $now = File-Hash $target
        if ($now -ne [string]$row.originalHash) {
            if ($now -ne [string]$row.stagedHash) { throw "Файл изменился при восстановлении: $target" }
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
    Report 'Исходные файлы восстановлены из резервных копий.'
}

$jobXml = [xml][IO.File]::ReadAllText((Get-Item -LiteralPath $Job).FullName)
$game = [IO.Path]::GetFullPath([string]$jobXml.Job.Game)
$metadata = [IO.Path]::GetFullPath([string]$jobXml.Job.Metadata)
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'PedImporter.exe'))
$pack = [ModPack.PedImporter.Catalog]::ResolvePack($game,[string]$jobXml.Job.Pack)
$archive = [ModPack.PedImporter.Catalog]::ArchivePath($game,$pack)
$favorite = [IO.Path]::Combine($game,'menyooStuff','FavouritePeds.xml')
$journalPath = $archive + '.pedimporter-transaction.xml'
$lastPath = $archive + '.pedimporter-last.xml'
$selector = [IO.Path]::Combine($game,'scripts','PedSelector.dll')
$standardMetadata = [IO.Path]::Combine([Environment]::GetFolderPath('MyDocuments'),'Rockstar Games','GTA V','UserMods','ap_m.xml')
if ([IO.Path]::GetFileName($metadata) -ine 'ap_m.xml') { throw 'Выберите файл регистрации ap_m.xml.' }
if ([IO.File]::Exists($selector) -and $metadata -ine $standardMetadata) {
    throw "Ped Selector читает другой список. Выберите $standardMetadata"
}
if (@($PlanOutput,$ApprovedPlan,$RecoverOnly,$UndoHash | Where-Object { $_ }).Count -ne 1) {
    throw 'Выберите одно действие: просмотр, установка, восстановление или откат.'
}
Check-Closed
$recoveryMutex = [Threading.Mutex]::new($false,'Local\ModPackPedImporterCommit')
try {
    try { $recoveryHeld = $recoveryMutex.WaitOne(60000) } catch [Threading.AbandonedMutexException] { $recoveryHeld = $true }
    if (-not $recoveryHeld) { throw 'Другая установка педов ещё записывает данные.' }
    if ($UndoHash) {
        if ([IO.File]::Exists($journalPath)) { throw 'Сначала восстановите прерванную установку.' }
        Require-File $lastPath 'Запись последней установки'
        if ((File-Hash $lastPath) -ne $UndoHash) { throw 'Сведения об импорте изменились. Повторите проверку.' }
        Recover-Transaction $lastPath $archive $metadata $favorite -Undo
    } elseif ($RecoverOnly -or [IO.File]::Exists($journalPath)) {
        if ($RecoverOnly -and -not [IO.File]::Exists($journalPath)) { throw 'Журнал восстановления не найден. Проверьте состояние установки.' }
        Recover-Transaction $journalPath $archive $metadata $favorite
    }
} finally {
    if ($recoveryHeld) { $recoveryMutex.ReleaseMutex() }
    $recoveryMutex.Dispose()
}
if ($RecoverOnly -or $UndoHash) { exit 0 }
$source = [IO.Path]::GetFullPath([string]$jobXml.Job.Source)
$core = [IO.Path]::GetFullPath([string]$jobXml.Job.CodeWalkerCore)
$models = @($jobXml.Job.Ped | ForEach-Object {
    [pscustomobject]@{ Name=[string]$_.name; PedType=[string]$_.type; Streamed=([string]$_.streamed -eq 'true') }
})
if (-not $models.Count) { throw 'Не выбраны педы для установки.' }
Require-File ([IO.Path]::Combine($game,'GTA5.exe')) 'GTA V'
Require-File $archive "Архив $pack"
Require-File $metadata 'Список регистрации (ap_m.xml)'
Require-File $core 'CodeWalker.Core.dll'
if (-not [IO.Directory]::Exists($source)) { throw "Папка моделей не найдена: $source" }
Check-Closed
$core = [ModPack.PedImporter.CodeWalkerPackage]::Resolve($core)
$coreHash = File-Hash $core
if ([IO.Path]::GetFileName($core) -ine 'CodeWalker.Core.dll') { throw 'Выберите CodeWalker.Core.dll из папки CodeWalker.' }
if ($ApprovedPlan) {
    $approved = [xml][IO.File]::ReadAllText([IO.Path]::GetFullPath($ApprovedPlan))
    if ($approved.InstallPlan.core -ne $core -or $approved.InstallPlan.coreHash -ne $coreHash) { throw 'После проверки изменился CodeWalker.' }
}
Add-Type -LiteralPath $core

$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$selectedHashes = @{}
$processed = 0
$required = @('.ydd','.ytd','.yft','.ymt')
$modelFiles = @{}
$sourcePaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($model in $models) {
    if ($model.Name -notmatch '^[\x20-\x7e]+$' -or $model.Name -match '[\\/:*?"<>|]' -or
        $model.Name.Trim(' ','.') -cne $model.Name -or $model.Name -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)') {
        throw "Недопустимое имя модели: $($model.Name)"
    }
    if (-not $seen.Add($model.Name)) { throw "Модель выбрана повторно: $($model.Name)" }
    Assert-NameHash $model.Name
    $selectedHashes[[ModPack.PedImporter.Catalog]::Hash($model.Name)] = $model.Name
    $processed++
    if ($processed % 10 -eq 1 -or $processed -eq $models.Count) { Report "Проверка $processed из $($models.Count): $($model.Name)" }
    if ($model.PedType -notin @('Male','Female')) { throw "Выберите Male или Female для $($model.Name)." }
    $files = @()
    foreach ($ext in $required) {
        $path = [IO.Path]::Combine($source,$model.Name + $ext)
        Require-File $path "Файл модели $($model.Name)"
        Assert-Resource $path
        $files += $path
    }
    $extra = [IO.Path]::Combine($source,$model.Name)
    if (-not $model.Streamed -and [IO.Directory]::Exists($extra) -and
        (Get-ChildItem -LiteralPath $extra -File -Recurse | Where-Object Extension -in '.ydd','.ytd','.yft','.ymt','.yld' | Select-Object -First 1)) {
        throw "У $($model.Name) найдены дополнительные ресурсы. Проверьте Streamed или исключите модель из партии."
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

$archiveHash = File-Hash $archive
$metadataHash = File-Hash $metadata
$favoriteHash = Get-FavoriteHash
$useFavorites = $favoriteHash -ne 'absent'
if ($ApprovedPlan) {
    if ($approved.DocumentElement.Name -ne 'InstallPlan' -or [string]$approved.InstallPlan.game -ne $game -or
        [string]$approved.InstallPlan.source -ne $source -or [string]$approved.InstallPlan.metadata -ne $metadata -or
        [string]$approved.InstallPlan.archivePath -ne $archive -or [string]$approved.InstallPlan.archiveHash -ne $archiveHash -or
        [string]$approved.InstallPlan.metadataHash -ne $metadataHash -or
        [string]$approved.InstallPlan.favoriteHash -ne $favoriteHash) {
        throw 'Файлы установки изменились после предпросмотра. Проверьте модели заново.'
    }
    $approvedModels = @($approved.InstallPlan.Ped)
    if ($approvedModels.Count -ne $models.Count) { throw 'Выбранные педы изменились после предпросмотра.' }
    $byName = @{}
    foreach ($row in $approvedModels) { $byName.Add([string]$row.name,$row) }
    foreach ($model in $models) {
        $row = $byName[$model.Name]
        if ($row.name -cne $model.Name -or $row.type -cne $model.PedType -or
            $row.streamed -ne $model.Streamed.ToString().ToLowerInvariant()) {
            throw "Выбор модели изменился после предпросмотра: $($model.Name)"
        }
    }
    Assert-PinnedSources $approved $sourcePaths
} elseif (-not $PlanOutput) { throw 'Для установки требуется утверждённый предпросмотр.' }

$existingFavorites = [Collections.Generic.HashSet[uint32]]::new()
if ($useFavorites) { $existingFavorites = [ModPack.PedImporter.Catalog]::ReadFavoriteHashes($game) }
$archiveState = Read-Archive $archive
Assert-DlcLayout $archiveState
$archiveOriginal = Get-Item -LiteralPath $archive
$archiveLength = $archiveOriginal.Length
$archiveStamp = $archiveOriginal.LastWriteTimeUtc
$existingFiles = @{}
foreach ($entry in $archiveState.Peds.Root.Files) {
    $existingFiles.Add($entry.Name,$entry)
    Assert-NameHash ([IO.Path]::GetFileNameWithoutExtension($entry.Name))
}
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
            $entry = $existingFiles[$model.Name + $ext]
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
$templates = @{}
foreach ($item in $items) {
    $name = [string]$item.Name
    if ([string]::IsNullOrWhiteSpace($name)) { throw 'В списке Ped Selector есть запись без имени.' }
    Assert-NameHash $name
    if ($item.IsStreamedGfx -is [Xml.XmlElement]) {
        $key = $item.Pedtype + '/' + $item.IsStreamedGfx.GetAttribute('value')
        $clip = if ($item.Pedtype -eq 'CIVFEMALE') { 'move_f@generic' } else { 'move_m@generic' }
        if (-not $templates.ContainsKey($key) -or ($item.ClipDictionaryName -eq $clip -and $templates[$key].ClipDictionaryName -ne $clip)) {
            $templates[$key] = $item
        }
    }
    if (-not $registered.ContainsKey($name)) { $registered[$name] = [Collections.Generic.List[object]]::new() }
    $registered[$name].Add($item)
}
$newMetadata = [Collections.Generic.List[object]]::new()
$registrationStatus = @{}
foreach ($model in $models) {
    $pedType = if ($model.PedType -eq 'Female') { 'CIVFEMALE' } else { 'CIVMALE' }
    $streamed = if ($model.Streamed) { 'true' } else { 'false' }
    if ($registered.ContainsKey($model.Name)) {
        if ($registered[$model.Name].Count -gt 1) { throw "В ap_m.xml несколько записей $($model.Name). Исключите эту модель и проверьте дубликаты." }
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
    $template = $templates["$pedType/$streamed"]
    if (-not $template) { throw "В ap_m.xml нет шаблона $pedType / streamed=$streamed для $($model.Name)." }
    $newItem = $template.CloneNode($true)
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
$newFavorites = @($models | Where-Object { $useFavorites -and -not $existingFavorites.Contains([ModPack.PedImporter.Catalog]::Hash($_.Name)) })
$favoriteStatus = @{}
foreach ($model in $models) {
    $favoriteStatus[$model.Name] = if (-not $useFavorites) { 'Нет XML, пропуск' }
    elseif ($existingFavorites.Contains([ModPack.PedImporter.Catalog]::Hash($model.Name))) {
        'Уже в избранном'
    } else { 'Будет добавлен' }
}
$spaceNeeded = @{}
$spaceItems = @()
if ($toArchive.Count) {
    [long]$newBytes = 0
    [long]$nameBytes = $archiveState.Peds.NamesLength
    foreach ($model in $toArchive) {
        foreach ($path in $modelFiles[$model.Name]) {
            $newBytes += (Get-Item -LiteralPath $path).Length + 512
            $nameBytes += [Text.Encoding]::UTF8.GetByteCount($path.Substring($source.TrimEnd('\').Length + 1)) + 1
        }
    }
    if ($nameBytes -gt 65536) { throw 'Недостаточно места в таблице имён peds.rpf. Сократите имена или используйте дополнительный DLC.' }
    if ($archiveLength + $newBytes -ge 4294967296L) { throw 'Прогноз размера dlc.rpf достигает 4 ГиБ. Нужен отдельный DLC.' }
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
    $planRoot.SetAttribute('archivePath',$archive)
    $planRoot.SetAttribute('archiveHash',$archiveHash)
    $planRoot.SetAttribute('metadataHash',$metadataHash)
    $planRoot.SetAttribute('favoriteHash',$favoriteHash)
    $planRoot.SetAttribute('core',$core)
    $planRoot.SetAttribute('coreHash',$coreHash)
    $planRoot.SetAttribute('selector',[IO.File]::Exists($selector).ToString().ToLowerInvariant())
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
$commitMutex = [Threading.Mutex]::new($false,'Local\ModPackPedImporterCommit')
$commitHeld = $false
$journalOwned = $false
try {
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
        if ((Get-Item -LiteralPath $archiveStage).Length -ge 4294967296L -or $check.Peds.NamesLength -gt 65536) {
            throw 'Копия архива превысила допустимый размер или размер таблицы имён.'
        }
        Assert-DlcLayout $check
        Report 'Сравниваю старые файлы в исходном архиве и копии...'
        Assert-PreservedEntries $archiveState $check $archive $archiveStage
        $names = @{}
        foreach ($entry in $check.Peds.Root.Files) { $names.Add($entry.Name,$entry) }
        if ($names.Count -ne $existingFiles.Count + 4 * $toArchive.Count) { throw 'Неверное количество файлов в peds.rpf.' }
        foreach ($model in $toArchive) {
            foreach ($ext in $required) {
                $fileName = $model.Name + $ext
                if (-not $names.Contains($fileName)) { throw "RPF не содержит $fileName после записи." }
                $entry = $names[$fileName]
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
        throw "Архив $pack изменился во время подготовки. Установка отменена."
    }
    if (-not [Linq.Enumerable]::SequenceEqual([byte[]][IO.File]::ReadAllBytes($metadata),[byte[]]$metaBytes)) {
        throw 'ap_m.xml изменился во время подготовки. Установка отменена.'
    }
    try { $commitHeld = $commitMutex.WaitOne(60000) } catch [Threading.AbandonedMutexException] { $commitHeld = $true }
    if (-not $commitHeld) { throw 'Другая установка педов ещё записывает данные.' }
    if ([IO.File]::Exists($journalPath)) { throw 'Другая установка прервана. Повторите проверку.' }
    if ($ApprovedPlan) { Assert-PinnedSources $approved $sourcePaths }
    $changes = [Collections.Generic.List[object]]::new()
    if ($toArchive.Count) { $changes.Add(@{Target=$archive;Stage=$archiveStage;Backup=$archiveBackup}) }
    if ($newMetadata.Count) { $changes.Add(@{Target=$metadata;Stage=$metadataStage;Backup=$metadataBackup}) }
    if ($newFavorites.Count) { $changes.Add(@{Target=$favorite;Stage=$favoriteStage;Backup=$favoriteBackup}) }
    $journal = [Xml.XmlDocument]::new()
    $journalRoot = $journal.CreateElement('PedImporterTransaction')
    $journalRoot.SetAttribute('date',(Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    $journalRoot.SetAttribute('models',($models.Name -join ', '))
    $originalHashes = @{ $archive=$archiveHash; $metadata=$metadataHash; $favorite=$favoriteHash }
    [void]$journal.AppendChild($journalRoot)
    foreach ($change in $changes) {
        $row = $journal.CreateElement('File')
        $row.SetAttribute('target',$change.Target)
        $row.SetAttribute('stage',$change.Stage)
        $row.SetAttribute('backup',$change.Backup)
        $row.SetAttribute('originalHash',$originalHashes[$change.Target])
        $row.SetAttribute('stagedHash',(File-Hash $change.Stage))
        [void]$journalRoot.AppendChild($row)
    }
    Assert-TargetsUnchanged
    Check-Closed
    $journalTemp = $journalPath + '.' + $tag + '.tmp'
    $stream = [IO.File]::Open($journalTemp,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $journal.Save($stream); $stream.Flush($true) } finally { $stream.Dispose() }
    [IO.File]::Move($journalTemp,$journalPath)
    $journalOwned = $true
    if ($toArchive.Count) {
        [IO.File]::Replace($archiveStage,$archive,$archiveBackup)
        Report ("Архив установлен. Копия: {0}" -f $archiveBackup)
        if ($env:MODPACK_PEDIMPORTER_TEST_CRASH -eq 'archive') { [Environment]::Exit(99) }
    }
    if ($newMetadata.Count) {
        if ((File-Hash $metadata) -ne $metadataHash) { throw 'Регистрация изменилась во время установки.' }
        [IO.File]::Replace($metadataStage,$metadata,$metadataBackup)
        Report ("Регистрация обновлена. Копия: {0}" -f $metadataBackup)
        if ($env:MODPACK_PEDIMPORTER_TEST_CRASH -eq 'metadata') { [Environment]::Exit(99) }
    }
    if ($newFavorites.Count) {
        if ((Get-FavoriteHash) -ne $favoriteHash) { throw 'Избранное изменилось во время установки.' }
        [IO.File]::Replace($favoriteStage,$favorite,$favoriteBackup)
        Report ("Избранное обновлено. Копия: {0}" -f $favoriteBackup)
        if ($env:MODPACK_PEDIMPORTER_TEST_CRASH -eq 'favorite') { [Environment]::Exit(99) }
    }
    foreach ($row in $journalRoot.SelectNodes('File')) {
        if ((File-Hash $row.target) -ne $row.stagedHash -or (File-Hash $row.backup) -ne $row.originalHash) {
            throw "Не удалось подтвердить запись и резервную копию: $($row.target)"
        }
    }
    if ([IO.File]::Exists($lastPath)) { [IO.File]::Replace($journalPath,$lastPath,$lastPath + '.' + $tag + '.bak') }
    else { [IO.File]::Move($journalPath,$lastPath) }
    $journalOwned = $false
    Report ("Готово: файлы {0}, регистрация {1}, избранное {2}." -f $toArchive.Count,$newMetadata.Count,$newFavorites.Count)
} catch {
    $failure = $_
    if ($journalOwned -and [IO.File]::Exists($journalPath)) {
        try { Recover-Transaction $journalPath $archive $metadata $favorite }
        catch { throw ($failure.Exception.Message + ' Восстановление не завершено: ' + $_.Exception.Message) }
    }
    throw $failure
} finally {
    if ($commitHeld) { $commitMutex.ReleaseMutex() }
    $commitMutex.Dispose()
    if ($journalTemp -and [IO.File]::Exists($journalTemp)) { [IO.File]::Delete($journalTemp) }
    foreach ($path in @($archiveStage,$metadataStage,$favoriteStage)) {
        if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) }
    }
}
