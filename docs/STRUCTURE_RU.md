# Структура ModPack

## Переносимая папка

Содержимое [scripts](../scripts) соответствует `GTA V/scripts`: в корне находятся `Reloader.dll` и `ReloaderPlugins`. Папка `ReloaderPlugins/Plugins` содержит игровые меню и служебную `_System`. В `ReloaderPlugins/Tools` находятся инструменты. У каждого инструмента в корне файл запуска `.cmd` и папка `Files` с кодом и инструкциями. [Карта меню](MENU_CODE_RU.md) показывает клавиши и владельцев кода.

Внутри каждого меню `Code` содержит игровые `.cs`. Данные находятся отдельно в `GTA V/scripts/ReloaderPluginsData/Plugins` с той же иерархией меню: например, `ReloaderPlugins/Plugins/Misc/Code/Wildlife` и `ReloaderPluginsData/Plugins/Misc/Data/Wildlife`. Пользовательских настроек, журналов и пролёток в репозитории нет. Сохранённые пролётки находятся в `ReloaderPluginsData/Plugins/Camera/Data/Paths`.

Исходники Reloader, CrashWatcher, общие тесты и сборочная инфраструктура лежат в [development](../development). Исходники и тесты отдельных программ находятся рядом с ними в `scripts/ReloaderPlugins/Tools`. Скрипты сборки и проверки — в [development/build](../development/build), реестр исходников — в [development/registry/modules.json](../development/registry/modules.json). `development/.build` и `development/.local` — локальные результаты и резервные копии, в Git не входят. Menyoo и AddonPeds находятся вне модпака.

## Команды

- `modpack.cmd Check` проверяет компиляцию игровых исходников и строит CrashWatcher в `development`, не обновляя переносимую папку.
- `modpack.cmd Build` после проверки обновляет `scripts/Reloader.dll`, оба инструмента и файлы CrashWatcher.
- `modpack.cmd Map` строит локальную поисковую карту `development/.local/project-map.html`.
- `development/build/package-release.ps1` создаёт один ZIP из содержимого `scripts`, распаковывает его во временную папку и сравнивает все файлы по SHA-256.

## Обновление существующей GTA

Обычное копирование заменяет совпадающие имена и оставляет пользовательские `Data`, но не удаляет устаревшие `.cs`. При переходе со старой структуры используйте [инструкцию установки](INSTALL_RU.md) и [карту переноса](MODULES_MIGRATION_RU.md). Перед удалением старых исходников сохраните резервную копию. Прошлые версии и их пути описаны в `docs/history`.
