## ru
- Игра готовит карты в отдельном процессе и ограничивает расход памяти. Если памяти не хватает, можно включить меньше регионов и использовать уже подготовленные карты.
- Новый кеш занимает меньше места на диске. Игра продолжит использовать готовый кеш версии 0.7.4. Сжатие применяется при создании и восстановлении файлов.
- Ускорен поиск адресов и ориентиров при нескольких включённых картах. Улучшена обработка стыков карт и маршрутов общественного транспорта.
- При ошибке чтения карты во время поездки игра возвращает вас в меню без перезаписи последнего сохранения. При следующем открытии игра попытается восстановить повреждённые данные.
- Повышена стабильность озвучивания через SAPI. Если голос не смог произнести сообщение, игра попробует передать его в NVDA.

## en
- AudioDrive now prepares maps in a separate process with a memory limit. If you run out of memory, you can enable fewer regions and reuse any maps you’ve already prepared.
- New map caches take up less disk space. AudioDrive can still read your 0.7.4 cache and will compress files as it creates or repairs them.
- Searching for addresses and landmarks is faster with multiple maps enabled. Improved how the game handles overlapping regions and public transit routes.
- If a map read error interrupts your drive, AudioDrive returns to the menu and leaves your last save intact. It will try to repair the damaged data the next time you open the maps.
- SAPI speech is more reliable. If a SAPI voice fails to read a message, AudioDrive will try to send it to NVDA.
