# Разработка ModPack

## Где менять код

Игровые `.cs` находятся в [scripts/ReloaderPlugins/Plugins](../scripts/ReloaderPlugins/Plugins). Папка верхнего уровня соответствует меню в GTA; подразделы внутри `Code` — отдельные функции или плагины. Общий код и пользовательские названия меню — в `_System/Shared/Code`. Исходники и тесты Ped Importer и PedToProp находятся в `scripts/ReloaderPlugins/Tools/<инструмент>/Files`; проекты загрузчика и CrashWatcher, общие тесты и сборка — в [development](../development). Все игровые `.cs` перечислены в [реестре](../development/registry/modules.json).

Загрузчик компилирует файлы во всех вложенных `Code`, пропускает `Data` и `Tools`. Изменяя пункт меню, сохраняйте связь его названия с `ModuleMenus.cs` и проверьте F5. Пользовательские файлы записываются только в отдельную установленную папку `GTA V/scripts/ReloaderPluginsData`, а не в `ReloaderPlugins`.

## Проверка и сборка

Команды из корня репозитория:

```text
modpack.cmd Check
modpack.cmd Build
modpack.cmd Map
powershell.exe -NoProfile -ExecutionPolicy Bypass -File development/build/package-release.ps1
```

`Check` проверяет исходники компилятором, который использует GTA, и строит CrashWatcher в проекте разработки; переносимая папка не меняется. `Build` после успешной проверки копирует собранный `Reloader.dll` в `scripts`, публикует Ped Importer и PedToProp в `scripts/ReloaderPlugins/Tools`, обновляет CrashWatcher и собирает `CameraCapture.exe` в `Camera/Tools`. Для последнего нужны CMake, Visual Studio с C++ и Windows SDK. Архив релиза содержит содержимое `scripts` и повторно проверяется после распаковки.

Профильные проверки: `development/Loader/tests/test-reloader.ps1`, `development/tests/Core/test-modpack.ps1`, `development/tests/Core/test-storage.ps1`, `development/tests/Camera/test-camera-zero-duration.ps1`, `development/tests/Paint/test-rainbow-diagnostics.ps1`, а также `development/build/test-docs.py`, `development/build/test-data-ownership.py`, `development/build/test-update.ps1` и `development/build/test-project-map.ps1`. Сборка не подтверждает игровое поведение; после изменения меню проверяйте его в GTA и свежий журнал `_System/Diagnostics/Data/Loader/Logs/Reloader.log`.

## Данные и доставка

При первой сборке `Build` скрипт [Get-FFmpeg.ps1](../development/CameraCapture/Get-FFmpeg.ps1) скачивает FFmpeg 8.0.1 Essentials для Windows x64 и архив исходников FFmpeg. Скрипт проверяет SHA-256 и сохраняет оба архива в `development/.build/CameraCapture/deps`. Повторная сборка с этим кэшем работает без загрузки FFmpeg. В `Camera/Tools` попадают отдельная программа `ffmpeg.exe`, лицензия, описание сборки, исходники FFmpeg и `CameraCapture.exe`. Программа `ffprobe.exe` используется только в тестах.

Репозиторная папка `scripts` не содержит пользовательских данных. У установленной игры настройки, журналы и сохранённые пролётки находятся в `scripts/ReloaderPluginsData/Plugins/<раздел>/Data`; пути камеры — в `Camera/Data/Paths`. При переходе со старой версии все файлы и `.bak` копируются с проверкой SHA-256, старый путь сохраняется до проверки в игре. Menyoo и AddonPeds не входят в модпак.

Для существующей установки читайте [инструкцию обновления](INSTALL_RU.md): копирование папки заменяет файлы с тем же именем, но не удаляет прежние `.cs`. `Reloader.dll` заменяйте только при закрытой GTA. Команда `modpack.cmd Update -Offline` служит для локальной разработки: она проверяет код и синхронизирует игровые `.cs`, но не устанавливает новый загрузчик. Отдельные бинарные инструменты публикуются командой `Build` и копируются вместе с `scripts`.

При изменении CrashWatcher учитывайте внешние системные пути дампов. Переименование папки инструмента в игре само по себе не меняет пути в реестре Windows. Не удаляйте старую папку Crash/Data, пока захват дампов не перенастроен и не проверен.
