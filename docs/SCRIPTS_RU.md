# GTA V ModPack — папка для копирования

Содержимое папки `scripts` копируется в `Grand Theft Auto V/scripts`: `Reloader.dll` и `ReloaderPlugins`. Пользовательские настройки, журналы и пролётки находятся отдельно в игровой `scripts/ReloaderPluginsData`; переносимая папка проекта их не содержит. Перед удалением старой `ReloaderPlugins` запустите `ReloaderPlugins/Tools/DataMigration/MigrateData.cmd` и проверьте копию.

Перед обновлением старой версии закройте GTA и сохраните копию `scripts/ReloaderPlugins/Plugins`. Обычное копирование не удаляет старые `.cs`: точные пути удаления при переименованиях перечисляются в примечании к релизу. Файлы Menyoo и AddonPeds за пределами этого модпака.

Игровые меню находятся в `ReloaderPlugins/Plugins`, отдельные программы — в `ReloaderPlugins/Tools`. В `Plugins/_System` лежат общие компоненты загрузки и диагностики. Подробная карта меню и клавиш доступна в игре по F5.
