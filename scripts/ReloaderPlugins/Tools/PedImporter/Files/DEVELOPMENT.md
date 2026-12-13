# Импорт педов (PedImporter)

[Порядок установки и отката](README.md). Рабочие файлы программы находятся в `Runtime`, исходники — в `Source`. Данные пользователя хранятся в `%LOCALAPPDATA%\ModPack\PedImporter`.

## Защита данных

- Предпросмотр запоминает выбор моделей, SHA-256 исходных и целевых файлов и CodeWalker.Core. Перед записью импортёр повторяет проверку. При проблеме с ресурсом или конфликте имени исправьте причину или исключите модель. Новые строки получают Male и Streamed=false.
- Проверяется подключение стандартного списка и архива через appdata.xml. Поддерживаются устройства o_addonpeds и o_pedselector в соответствующих папках DLC. Если присутствуют обе, пользователь выбирает архив явно. Путь фиксируется в предпросмотре. Журнал и откат привязаны к выбранному архиву. При наличии scripts/PedSelector.dll требуется ap_m.xml текущего пользователя. Новые элементы добавляются в конец InitDatas по шаблону подходящего типа. Существующие записи сохраняются. Файл избранного Menyoo обновляется только при его наличии.
- Параметр `-PedSelectorArchive` массового теста принимает путь к исходному dlc.rpf из PedSelector.oiv. Проверка выполняется на временной копии, включая автопоиск и выбор при наличии обоих DLC.
- Консервативная оценка размера ограничивает таблицу имён peds.rpf до 64 КиБ, а размер dlc.rpf — до 4 ГиБ. Доступное место проверяется по дискам. Конкретный предел по числу моделей зависит от набора файлов и конфигурации игры.
- Код готовит копию архива, сравнивает байты и параметры старых файлов, извлекает добавленные ресурсы и сверяет их с источниками. Замены отдельных файлов через File.Replace объединены журналом транзакции. Во время записи нет принудительной остановки по таймеру.
- При ошибке запускается восстановление по журналу. После подтверждения всех хешей журнал становится записью последнего импорта. Для ручного отката программа сверяет текущие файлы и резервные копии до начала замены. При изменении данных автоматический откат блокируется. Копии могут занимать значительное место.

## Команды из корня проекта

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File development/build/build-ped-importer.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/ReloaderPlugins/Tools/PedImporter/Files/Tests/test-ped-importer.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/ReloaderPlugins/Tools/PedImporter/Files/Tests/test-ped-importer-full.ps1 -FixtureRoot $folder -FixtureName $model
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/ReloaderPlugins/Tools/PedImporter/Files/Tests/test-ped-importer-batch.ps1 -GameDirectory $game -FixtureYdd $ydd -CodeWalkerCore $core
powershell.exe -NoProfile -ExecutionPolicy Bypass -File development/build/package-ped-importer.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File development/build/package-ped-importer.ps1 -CodeWalkerZip $zip
```

Для полного теста укажите папку и имя набора из четырёх ресурсов. Он использует временный RPF и проверяет повторный запуск, конфликт регистрации, повреждения, блокировку XML, отсутствие Menyoo и три точки прерывания. Для массового теста укажите папку игры, путь к одному YDD и путь к CodeWalker.Core.dll или ZIP dev46. Тест использует копии DLC, списка и избранного во временной папке, повторяет один набор под 100 именами и сверяет SHA-256 после отката. На диске временных файлов потребуется место для нескольких копий архива.

Комплекты создаются в `development/.build/PedImporter-Portable`. Лёгкий вариант использует внешний CodeWalker. Переносимый содержит исходный ZIP CodeWalker 30 dev46 со штатным Notice.txt. Упаковщик проверяет SHA-256 ZIP и содержимое каждого упакованного файла.
