# FFOne на Windows x64

Для запуска из исходников нужны доступ к трём репозиториям GitHub и интернет для первого скачивания пакетов. Архивный клиент, FusionForge и отдельная установка SQLite для локальной игры не требуются.

## 1. Установите инструменты

- [Git для Windows](https://git-scm.com/download/win) и [Git LFS](https://git-lfs.com/). Git должен быть в PATH до запуска Unity Hub. Один из пакетов Unity загружается прямо из Git.
- [Visual Studio или Build Tools](https://visualstudio.microsoft.com/downloads/) с набором «Разработка классических приложений на C++», MSVC x64 и Windows SDK. Для работы с C# в Visual Studio добавьте «Разработка игр с помощью Unity».
- [Rustup](https://rustup.rs/) для Windows x64 MSVC. Версия Rust **1.98.1** закреплена в `RustyFusion/rust-toolchain.toml`.
- [Unity Hub](https://unity.com/download) и **Unity 6000.7.1f1**, ревизия `d6f3d73be958`. Найдите эту версию в [архиве Unity](https://unity.com/releases/editor/archive) и установите через Hub. Для сборки под Windows с IL2CPP добавьте модуль Windows Build Support (IL2CPP). Версию проекта можно сверить в `ProjectSettings/ProjectVersion.txt`.
- Для проверки и редактирования таблиц установите [Python](https://www.python.org/downloads/windows/) 3.11 или новее. Здесь проверки выполнялись на 3.14.

## 2. Получите согласованные исходники

Откройте новый PowerShell. Выберите короткий путь без синхронизации с облаком. Вместо `D:\FF` подойдёт любая доступная папка.

```powershell
git lfs install
git lfs version
rustup toolchain install 1.98.1-x86_64-pc-windows-msvc --profile minimal --component rustfmt
New-Item -ItemType Directory -Force D:\FF
Set-Location D:\FF
git clone -c core.longpaths=true --recurse-submodules https://github.com/Ambfibia/RustyFusion.git
git clone -c core.longpaths=true https://github.com/Ambfibia/FFOneUnity.git
git -C FFOneUnity lfs pull
git -C RustyFusion submodule status
```

Проверьте расположение папок. Названия соседних каталогов важны для автоматического поиска сервера.

```text
D:\FF\
  FFOneUnity\
    Assets\
    Packages\
    ProjectSettings\
  RustyFusion\
    Cargo.toml
    scripts\
    sql\
    tabledata\
      xdt.json
```

Если отсутствует `xdt.json` или строка подмодуля начинается с минуса, из общей папки выполните `git -C RustyFusion submodule update --init --recursive`. Используйте ревизию tabledata, закреплённую сервером. При ошибке доступа проверьте права на [tabledata](https://github.com/Ambfibia/tabledata).

## 3. Подготовьте сервер до первого запуска из Unity

```powershell
Set-Location .\RustyFusion
rustc --version
cargo build --locked --bin hybrid
Test-Path .\config.toml
Test-Path .\tabledata\xdt.json
Set-Location ..\FFOneUnity
python Tools/Validation/check_tabledata.py
```

Ожидаются Rust 1.98.1, успешная сборка и два значения True. Первичная сборка создаёт локальный config.toml из config_schema.toml. Unity проверяет его наличие ещё до запуска Cargo. В результате Python-проверки ищите `gameplayMatches: true`. При `publicationMetadataMatches: true` метаданные совпадают с учётом правил публикации. Статус `identical` означает полное совпадение метаданных. Статус `expected_unity_prefab_routes` означает, что в Unity сохранены дополнительные прямые ссылки на префабы. Их число указано в `unityOnlyPrefabRouteCount`, и SHA-256 файлов при этом могут различаться. При `unexpected_difference` проверьте раздел `_ffone` перед публикацией. Код возврата команды отражает совпадение игровых данных.

## 4. Запустите игру и проверьте изменения

1. В Unity Hub добавьте проект с диска, выбрав папку **FFOneUnity**. Откройте её в указанной версии редактора. Дождитесь импорта ассетов и компиляции без ошибок. Если видите текстовые указатели Git LFS вместо моделей, закройте редактор, выполните `git lfs pull` из папки клиента и откройте проект снова.
2. Сохраните правки открытых сцен. Выберите **FFOne → Development → Open Controls**. В поле **RustyFusion directory** ожидается соседняя папка RustyFusion. Если репозитории лежат раздельно, укажите полный путь к папке с Cargo.toml. В **Cargo executable** можно указать путь из `(Get-Command cargo).Source`.
3. Оставьте **Isolated development database** включённым. Нажмите **Play with Server**. Если нужно выбрать сервер вручную, используйте **Copy Address**. По умолчанию вход идёт через `127.0.0.1:24300`, игровой порт — `24301`. Используйте отдельные тестовые логин и пароль. Локальный режим допускает передачу пароля в открытом виде. Не открывайте эти порты в интернет.
4. Дождитесь экрана входа, создайте персонажа, войдите в мир и проверьте нужное действие. Выйдите из Play Mode перед правками. Для перезапуска после изменений Rust используйте **Stop Server**, затем **Play with Server**. Для проверки отдельного приложения доступно меню **FFOne → Development → Build and Run with RustyFusion**.

Изолированная база хранится в `RustyFusion/target/ffone-unity/database.db`. Команда `cargo clean` удаляет и эту базу. Журнал Unity для сервера находится в `FFOneUnity/Library/FFOneDevelopment/rustyfusion.log` и открывается кнопкой **Open Log**. Если порты заняты, выберите два свободных разных порта в окне управления.

Для передачи сборки Windows x64 сохраняйте всю папку сборки. В Unity 6.7 оставьте включённым **Player → Windows → Publishing Settings → Copy Visual C++ runtime libraries**. Рядом с `UnityPlayer.dll` должны остаться поставляемые редактором `vcruntime140.dll`, `vcruntime140_1.dll` и `msvcp140.dll`. Без них на чистой системе клиент может завершиться до запуска игрового кода.

## 5. Проверьте сервер отдельно

Из корня FFOneUnity выполните команды ниже. Сначала остановите сервер в редакторе. Для независимой проверки здесь выбраны другие порты и отдельная база.

```powershell
Push-Location ..\RustyFusion
New-Item -ItemType Directory -Force target\local-test
cargo dev -- general.enable_tui=false general.db_path=target/local-test/database.db login.listen_addr=127.0.0.1:47310 shard.listen_addr=127.0.0.1:47311 shard.external_addr=127.0.0.1:47311 shard.login_server_addr=127.0.0.1:47310
# После проверки остановите сервер сочетанием Ctrl+C
Pop-Location
```

В журнале ожидаются сообщения Connected to database и Connected to login server. Рабочая папка процесса должна быть корнем RustyFusion. От неё считаются пути к config.toml, tabledata, sql, scripts и базе. Встроенный запуск Unity сам задаёт эту папку. При ручном запуске из другой папки одного пути к hybrid.exe недостаточно.

## 6. Где вносить правки

- Игровой код находится в `Assets/Runtime`, расширения редактора в `Assets/Editor`. Стартовую сцену открывает **FFOne → Open Client**. Сохраняйте файлы .meta вместе с ассетами. Проверяйте изменения через Play with Server и тесты в **Window → General → Test Runner**.
- Серверный код находится в `RustyFusion/src`. Из корня сервера выполняйте `cargo check-all` и `cargo test-all`.
- Для правок XDT следуйте [инструкции по таблицам](https://github.com/Ambfibia/tabledata/blob/master/authoring/README.md). Сначала публикуйте изменения в tabledata, затем фиксируйте ссылку на коммит подмодуля в RustyFusion. После обновления клиентских данных повторите проверку из шага 3.
- Перед обновлением сохраните свою работу во всех трёх репозиториях. После получения изменений сервера выполните из RustyFusion `git submodule update --init --recursive`, а после обновления клиента из FFOneUnity — `git lfs pull`.
