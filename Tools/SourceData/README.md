# Исходные данные FFOne

Файлы в этой папке используют инструменты разработки. Клиент загружает опубликованные
`NativeDataDocument` из `Assets/Data/Tables` и `Assets/Data/Localization/Documents`.
У документа XDT путь `Assets/Data/Tables/data/tables/xdt.asset`, а логический
идентификатор для загрузки остался `data/tables/xdt.json`.
При обновлении XDT сверяйте игровые секции командой `python Tools/Validation/check_tabledata.py`.
Изменение исходного JSON само по себе не обновляет опубликованный документ.
Тест `NativeContentTests.PublishedXdtMatchesReviewedSource` сравнивает документ
Unity с принятым исходником и проверяет его GUID.

В `map/shared` лежат два эталона для `NativeEffectPublicationTests`.
Для ES743 используется `projectiles/effects/es743.closure.json`, для ES800 —
`effects/es800.closure.json`. Эти файлы нужны для сравнения текстур в редакторе.

## Варианты персонажей

В `data/tables/xdt.json` запись NPC из `m_pNpcTable.m_pNpcData` выбирает строку
`m_pNpcMeshData` через `m_iMesh`. Имя модели сопоставляется с записью
`_ffone.tables → native_asset_routes → m_pCharacterModelData`.
Варианты могут иметь отдельные модели, а одна модель может использовать разные текстуры.

| Вариант | NPC | Строка меша | Идентификатор модели | Исходный GLB |
| --- | --- | --- | --- | --- |
| Бен, исходный вариант | 732 | 13 | `npc/npc_ben` | `characters/npcs/npc_ben/npc_ben.glb` |
| Бен, Omniverse | 3464 | 653 | `npc/omniverse_ben` | `characters/npcs/omniverse_ben/npc_bentennyson.glb` |

Это примеры связей в принятой XDT. При перепубликации сверяйте их с таблицами.
Физические пути и GUID в проекте разрешаются через `Tools/content_paths.py`.

## Ссылки на модели

В [карте переноса](../ContentMigration/glb-subassets.csv) можно найти прежний
адрес или GUID отдельного меша и получить пару `glb_guid` и `local_file_id`.
У общего меша может быть несколько строк. Для конкретного префаба сверяйте
`guid` и `fileID` у поля `m_Mesh` в файле префаба. Старые адреса служат
для поиска в истории и больше не публикуются как отдельные ключи Addressables.
При открытии CSV в таблице импортируйте идентификаторы как текст, чтобы
сохранить все цифры 64-битного номера.

GLB импортируются через glTFast. Для новых моделей в Preset Manager задан
`FFOneGlb.preset` с режимом Legacy для компонента `Animation`. Внешние
изображения должны разрешаться по относительным путям от файла GLB.
Поле `extras.ffoneSourceUri` у перенесённых изображений хранит прежний путь.
Для проверки ссылок используйте `python Tools/audit_content_references.py`.

Префабы хранят игровые материалы, коллайдеры и настройки эффектов. У составных
моделей отдельные редактируемые части должны иметь собственные именованные
меши внутри GLB. После переименования меша проверяйте его локальный ID
и ссылки префабов.
