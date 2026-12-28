# Установка и обновление

Для текущей структуры нужен GTA V с Script Hook V, ScriptHookVDotNet3 и LemonUI.SHVDN3. Содержимое [scripts](../scripts) или единого архива `ModPack-<версия>.zip` копируется прямо в `Grand Theft Auto V/scripts`. Закройте GTA перед заменой `Reloader.dll`.

## Новая установка

1. Скопируйте содержимое папки проекта `scripts` в `GTA V/scripts`. В результате `scripts/Reloader.dll` и `scripts/ReloaderPlugins/Plugins` должны существовать рядом.
2. Запустите GTA. F5 открывает каталог меню. В `scripts/ReloaderPluginsData/Plugins/_System/Diagnostics/Data/Loader/Logs/Reloader.log` должна появиться свежая запись загрузки плагинов.
3. Ped Importer и PedToProp находятся в `scripts/ReloaderPlugins/Tools`; игра их автоматически не запускает.
4. Для рендера пролёток скопируйте папку `ReloaderPlugins/Plugins/Camera/Tools` целиком. В ней уже есть FFmpeg. Устанавливать его в Windows или менять PATH не требуется. При отсутствии NVIDIA NVENC камера автоматически использует процессор.

## Обновление из предыдущей структуры

1. Закройте GTA. Сохраните копию `scripts/Reloader.dll` и старой папки `scripts/ReloaderPlugins`.
2. Из нового архива скопируйте только `ReloaderPlugins/Tools/DataMigration` в игровую папку. Запустите `MigrateData.cmd`. Скрипт создаст проверенную резервную копию всех старых `Plugins/**/Data` в `%LOCALAPPDATA%/ModPack/DataMigration` и скопирует их в `scripts/ReloaderPluginsData/Plugins`. При несовпадении файлов с уже существующими данными он остановится без перезаписи.
3. Проверьте копию и сохраните старую папку до успешного запуска игры. Затем удалите старую `scripts/ReloaderPlugins` целиком и скопируйте содержимое архива в `GTA V/scripts`, включая новый `Reloader.dll`. `ReloaderPluginsData` не удаляйте и не заменяйте.
4. Запустите GTA. Проверьте F5, меню камеры K, сохранённые пролётки и новый журнал загрузчика. Системные пути CrashWatcher и дампов Windows перенастройте через инструменты `_System/Diagnostics/Tools` с правами администратора; простое копирование папки их не меняет.

Обновление с 3.3.0 описано в [примечаниях к 3.3.1](releases/v3.3.1.md). Для более старых версий сначала прочитайте [3.3.0](releases/v3.3.0.md), [3.2.1](releases/v3.2.1.md), [3.2.0](releases/v3.2.0.md) и [перенос данных 3.1.0](releases/v3.1.0.md). Исторический установщик и пять раздельных архивов версии 2.0 описаны в [старой инструкции](releases/v2.0.0.md). Menyoo, AddonPeds и игровые архивы GTA не входят в архив обновления.
