# Архитектура VpnZapretTray v2.0 (RFC)

Этот документ фиксирует архитектурные решения эволюции **VpnZapretTray** от прототипа `v1.7.2` (.NET Framework 4.8, WinForms, `csc.exe`, монолит под UAC) к production-ready комплексу `v2.0.0`.

---

## 1. Аудит прототипа v1.7.2 и ключевые ограничения

Анализ исходной кодовой базы выявил системные ограничения, препятствующие надёжной эксплуатации:

| Область | Состояние в v1.7.2 | Риск / Ограничение | Решение в v2.0.0 |
|---|---|---|---|
| **Привилегии** | `requireAdministrator` в `app.manifest`, весь UI работает от Local Admin | Повышенная поверхность атаки UI, необходимость UAC, обход через Task Scheduler | Разделение на user-space UI (`asInvoker`) и службу `VpnZapretTraySvc` (`LocalSystem`) + Portable UAC fallback |
| **Архитектура** | Монолит WinForms (`TrayApp.cs` совмещает UI, переключения и драйверы) | Невозможно тестировать бизнес-логику без ОС и UI; риск гонок при быстрых кликах | Чистые слои `Core` / `Ipc` / `Providers` / `Service` / `UI` + `ModeSwitchStateMachine` с отменой и откатом |
| **Парсинг `.bat`** | Упрощённые regex-замены по строкам | Ломается на `set`, многострочных `^`, комментариях `rem`/`::`, `game_filter.enabled`, нет валидации | Полноценный `BatStrategyParser` + `StrategyValidator` (dry-run проверка путей и опасных конструкций) |
| **Связь и подбор** | Только TCP-пинг сервера Happ | Не проверяет реальную проходимость HTTPS/TLS и не умеет искать рабочую стратегию | `HttpConnectivityProbe` (HTTPS/TLS health-check) + `StrategyAutoSelector` |
| **Обновления** | Прямой запрос к GitHub API без кэша | Упирается в rate limit (60 req/h на IP), нет обновления самого приложения | ETag (`If-None-Match` / `304`) + fallback на redirect `/releases/latest` + `SelfUpdater` с SHA-256 |
| **Конфигурация** | `settings.ini` без схемы и атомарности | Ручной парсинг, риск повреждения файла при сбое питания | `settings.json` v2 + JSON Schema + атомарная запись (`.tmp` + replace) + автомиграция `settings.ini` |
| **Сборка и релиз** | `csc.exe`, версия правится вручную в 6 файлах, только ZIP | Высокий риск рассинхронизации версий, нет CI-тестов и инсталлятора службы | SDK-style `.sln` (.NET 8), `Directory.Build.props` (единая версия), xUnit, Roslyn analyzers, Inno Setup + Portable ZIP |

---

## 2. Целевая модульная структура

```
VpnZapretTray.sln
├── Directory.Build.props            # Единая версия (2.0.0), Nullable=enable, TreatWarningsAsErrors=true
├── Directory.Packages.props         # Central Package Management (единые версии NuGet)
├── schemas/settings.schema.json     # JSON Schema (draft 2020-12) для settings.json
├── src/
│   ├── VpnZapretTray.Core/          # [net8.0] 100% OS/UI-независимая бизнес-логика
│   │   ├── Abstractions/            # IDpiBypassProvider, IVpnProvider, IPrivilegedServiceClient, IConflictDetector
│   │   ├── Configuration/           # AppSettings v2, LegacyIniMigrator, атомарный SettingsStore
│   │   ├── Diagnostics/             # RollingFileLogger, HttpConnectivityProbe, DiagnosticBundleExporter
│   │   ├── Domain/                  # Неизменяемые модели (SwitchMode, StrategyValidationResult, ConflictInfo...)
│   │   ├── StateMachine/            # ModeSwitchStateMachine (отмена, защита от гонок, откат)
│   │   ├── Strategies/              # BatStrategyParser, StrategyValidator, StrategyAutoSelector
│   │   ├── Updates/                 # GitHubUpdateService (ETag + redirect fallback), SelfUpdater (SHA-256)
│   │   └── Versioning/              # SemanticVersion (SemVer + Win32 версии)
│   ├── VpnZapretTray.Ipc/           # [net8.0] Контракт, фрейминг, ACL Named Pipe сервер/клиент
│   ├── VpnZapretTray.Providers/     # [net8.0] Windows SCM, zero-trust executor, Happ, WinDivert/TUN детектор
│   ├── VpnZapretTray.Service/       # [net8.0-windows] Служба VpnZapretTraySvc (LocalSystem)
│   └── VpnZapretTray.UI/            # [net8.0-windows] Avalonia 11 tray UI, хоткеи, мастер первого запуска
├── tests/
│   └── VpnZapretTray.Tests/         # [net8.0] xUnit unit + in-process IPC loopback тесты
└── installer/
    └── VpnZapretTray.iss            # Inno Setup: установка/обновление/удаление службы + ярлыки
```

### Принцип инверсии зависимостей

- `Core` не зависит ни от `Windows`, ни от `Avalonia`, ни от `Ipc`. Все системные взаимодействия проходят через контракты (`IDpiBypassProvider`, `IVpnProvider`, `IConflictDetector`, `IPrivilegedServiceClient`, `IConnectivityProbe`, `IAppLogger`).
- Это позволяет гонять весь набор бизнес-тестов быстро, детерминированно и кроссплатформенно.

---

## 3. Разделение привилегий и модель угроз IPC

### Два режима исполнения

1. **Service Mode (основной, после установки через инсталлятор)**
   - `VpnZapretTray.exe` запускается с манифестом `asInvoker` (обычный пользователь, **без UAC**).
   - `VpnZapretTray.Service.exe` работает как Windows Service (`VpnZapretTraySvc`) под `LocalSystem` с автозапуском и политикой восстановления SCM (`sc.exe failure` — перезапуск при сбое).
   - Связь идёт по локальному именованному каналу `\\.\pipe\VpnZapretTray.Ipc.v1`.
   - Автозапуск UI — стандартная ветка реестра `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` без хаков с Планировщиком.

2. **Portable Elevated Mode (fallback)**
   - Если фоновая служба не установлена (распакован Portable ZIP), UI проверяет доступность канала.
   - При наличии прав администратора (запуск от имени администратора или перезапуск с UAC из интерфейса) `SwitchablePrivilegedClient` прозрачно переключается на `InProcessPrivilegedClient`, используя тот же `PrivilegedZapretExecutor` локально.
   - Без службы и без прав администратора интерфейс работает в режиме чтения/настройки с явным индикатором статуса.

### Защита Named Pipe и Zero-Trust Executor

- **ACL канала (`NamedPipeServerStreamAcl`)**:
  - `Allow FullControl`: `LocalSystem`, `BuiltinAdministrators`.
  - `Allow ReadWrite`: `Interactive` (только локальная интерактивная сессия пользователя).
  - `Deny FullControl`: `NetworkSid` (полный запрет удалённого доступа по SMB/сети).
- **Ограничение фреймов (`IpcFrameCodec`)**:
  - Длина фрейма — 4-байтовый little-endian заголовок + UTF-8 JSON.
  - Жёсткий лимит размера сообщения — `256 KiB` (защита от исчерпания памяти).
- **Zero-Trust на стороне службы (`PrivilegedZapretExecutor`)**:
  - Перед запуском проверяются владелец и ACL всего каталога Zapret (включая стратегии, DLL и драйверы), права замены у родительских каталогов и отсутствие reparse points. Запись разрешена только Administrators/SYSTEM/TrustedInstaller. Пользовательская portable-папка допускается только локально после явного UAC, без передачи такого разрешения через IPC.
  - Изменяющие состояние IPC-команды выполняются последовательно на сервере. Соединение несёт один запрос; его закрытие отменяет обработчик. Следующая изменяющая команда ждёт завершения очистки предыдущей.

  - Служба **никогда не принимает** от клиента готовую командную строку `winws.exe`.
  - Клиент передаёт только `ZapretDirectory` и имя файла стратегии (`StrategyFileName`).
  - Служба сама проверяет отсутствие обхода директорий (`..`, разделители пути, выход за границы `ZapretDirectory`), сама парсит `.bat`, запускает `StrategyValidator` (блокирует опасные шелл-конструкции `&&`, `||`, `|`, `;`, `` ` ``, `$(`, `>`, `<`, проверяет существование `bin\winws.exe` и всех `--hostlist`/`--dpi-desync-fake-*` файлов), и только после этого формирует `binPath` службы `zapret`.

---

## 4. Конечный автомат переключений (`ModeSwitchStateMachine`)

Переходы между `Off`, `Zapret` и `Happ` управляются детерминированным автоматом:

1. **Защита от гонок и отмена**:
   - Каждый новый вызов `SwitchAsync(targetMode)` отменяет предыдущую незавершённую операцию через связанный `CancellationTokenSource` и дожидается освобождения `SemaphoreSlim(1, 1)` — две операции переключения никогда не выполняются одновременно.
2. **Детектор конфликтов перед включением (`IConflictDetector`)**:
   - Проверяет зависшие драйверы `WinDivert` / `WinDivert14`, осиротевшие процессы `winws.exe`, конкурирующий `GoodbyeDPI` и активные TUN-адаптеры (`Wintun`, `sing-box`, `Happ`).
   - Автоматически устраняемые конфликты (например, остаточный `WinDivert` или `winws.exe`) очищаются при включённом `AutoResolveConflicts`.
   - Неустранимые конфликты (активный сторонний VPN/DPI) блокируют переход с понятным сообщением.
3. **Транзакционность и откат (Rollback)**:
   - Перед выключением предыдущего провайдера фиксируется `previousMode`.
   - Если включение целевого провайдера падает с ошибкой, автомат гарантированно гасит частично запущенную цель и восстанавливает `previousMode` (с `CancellationToken.None`, чтобы откат нельзя было случайно оборвать).
   - Все изменения состояния транслируются в UI через иммутабельный `SwitchStateSnapshot`.

---

## 5. Парсер `.bat`-стратегий, валидация и автоподбор

### `BatStrategyParser` & `StrategyValidator`
- Объединяет многострочные переносы `^` (с учётом CRLF/LF).
- Игнорирует комментарии `rem` и `::`.
- Отслеживает `set VAR=value` и `set "VAR=value"`, разворачивает `%VAR%`, `~dp0`, `%~dp0`, `BIN`, `LISTS`, `GameFilter` (читая `utils\game_filter.enabled` с поддержкой режимов `all`/`tcp`/`udp`/`disabled`).
- Корректно обрабатывает batch-экранирование `^!` (включая стратегии `FAKE TLS AUTO`) и delayed expansion `!VAR!`.
- Dry-run валидатор проверяет наличие `bin\winws.exe`, существование всех файлов из аргументов `--hostlist=`, `--hostlist-exclude=`, `--ipset=`, `--dpi-desync-fake-*`, а также отсутствие потенциально опасных shell-операторов.

### Health-check и автоподбор (`HttpConnectivityProbe` + `StrategyAutoSelector`)
- UI запускает автоподбор через `ModeSwitchStateMachine.AutoSelectStrategyAsync` под общим семафором переключений. VPN отключается до измерений; отмена или ошибка восстанавливает фактический исходный режим, включая Off. На время автоподбора переключения в UI и хоткеи блокируются.

- `HttpConnectivityProbe` проверяет реальную HTTPS/TLS доступность набора целей (`Discord`, `YouTube`, `Cloudflare` и др.) с замером латентности, а не только TCP handshake.
- `StrategyAutoSelector` последовательно прогоняет валидные стратегии из папки zapret (пропуская битые на этапе dry-run), включает каждую, ждёт прогрева, запускает `HttpConnectivityProbe` и выбирает стратегию с максимальным числом успешных проходов и минимальной средней задержкой. При отмене или неудаче восстанавливает исходную стратегию.

---

## 6. Обоснование выбора UI-стека: Avalonia 11

| Критерий | WinForms (.NET 8) | WPF (.NET 8) | WinUI 3 | **Avalonia 11 (.NET 8)** |
|---|---|---|---|---|
| Современный тёмный UI и стилизация | Слабый, требует ручного owner-draw | Хороший, но устаревшая тема по умолчанию | Отличный | **Отличный (Fluent Dark из коробки)** |
| Размер self-contained сборки | ~65 МБ | ~80 МБ | ~130+ МБ (Windows App SDK) | **~45–55 МБ (Single-File + Compression)** |
| Потребление RAM в трее | ~25–35 МБ | ~45–60 МБ | ~90–140 МБ | **~35–50 МБ** |
| Кроссплатформенная сборка XAML в CI | Только Windows | Только Windows | Только Windows + MSIX | **Компилируется на Windows и Linux** |
| Нативный трей и Win32 interop | Да | Через WinForms NotifyIcon | Нет встроенного TrayIcon | **Встроенный `TrayIcon` + полный P/Invoke** |

**Выбор: Avalonia 11.2.3 (`net8.0-windows`)** — даёт современный тёмный Fluent UI, встроенный системный трей, компактный single-file дистрибутив без тяжёлого Windows App SDK, полный доступ к Win32 API (`RegisterHotKey` для глобальных хоткеев, `DwmSetWindowAttribute` для тёмного заголовка окна) и чистую MVVM-архитектуру.

---

## 7. Обновления, Self-Update и миграция конфигурации

- **Защита от GitHub API rate limit (`GitHubUpdateService`)**:
  - Хранит локальный кэш `{ ETag, TagName, HtmlUrl, CheckedAtUtc }`.
  - Отправляет заголовок `If-None-Match`: ответ `304 Not Modified` не расходует лимит GitHub API.
  - При получении `403`/`429` автоматически переключается на fallback-запрос `HEAD/GET https://github.com/{owner}/{repo}/releases/latest` (без API), извлекая версию из конечного URL редиректа `/releases/tag/...`.
- **Self-Update (`SelfUpdater`, `AppUpdateCoordinator`)**:
  - Отдельные стабильный и предварительный каналы ORBIT, проверка раз в сутки или вручную.
  - Принимает только установщик Windows x64 и контрольные суммы из официальных релизов `orbit-zs/orbit`; проверяет SHA-256 и, если доступен, digest GitHub API.
  - Не выполняет скрипты обновления. Отдельный процесс пользователя сохраняет копии EXE и настроек, запускает проверенный установщик с UAC и возвращает интерфейс после установки.
  - Установщик проверяет загрузку ресурсов интерфейса и версию службы. При ошибке восстанавливает защищённые EXE и службу; файлы portable-сборки восстанавливает процесс пользователя. Ошибка проверки возвращает ненулевой код установки.
  - Обновление не перезаписывает настройки, стратегии, сборку Zapret, конфигурацию VPN, автозапуск и пользовательские файлы рядом с приложением. Неизвестные поля JSON сохраняются при записи настроек.
  - Portable обновляется в своей папке без создания деинсталлятора и ярлыков. У установленной версии сохраняется существующий деинсталлятор.
  - Для первой версии механизма доверие основано на HTTPS и контрольных суммах официального GitHub-релиза; подписи издателя и отдельного подписанного манифеста пока нет.
- **Миграция конфигурации (`SettingsStore` + `LegacyIniMigrator`)**:
  - При первом запуске v2.0, если `settings.json` отсутствует, а `settings.ini` существует, автоматически переносит пути, стратегию, опции Happ и автозапуск в `settings.json` (`schemaVersion: 2`), сохраняя резервную копию `settings.ini.migrated.bak`.
  - Повреждённый `settings.json` не ломает запуск: файл архивируется как `.corrupt.<timestamp>.bak`, и восстанавливаются безопасные значения по умолчанию.

---

## 8. CI/CD и дистрибуция

- **Единый источник версии**: `<VersionPrefix>2.0.0</VersionPrefix>` в `Directory.Build.props`. Из неё автоматически формируются версии всех сборок, имя Portable ZIP, версия инсталлятора Inno Setup и `SHA256SUMS.txt`.
- **Качество кода**: `Nullable=enable`, `AnalysisLevel=latest-recommended`, `TreatWarningsAsErrors=true`, `EnforceCodeStyleInBuild=true`, `Deterministic=true`, проверка форматирования `dotnet format --verify-no-changes` в CI.
- **Артефакты релиза**:
  1. `VpnZapretTray-Setup-<ver>-win-x64.exe` — инсталлятор Inno Setup (устанавливает и запускает `VpnZapretTraySvc`, обновляет поверх старой версии с корректной остановкой службы и удаляет всё чисто при деинсталляции).
  2. `VpnZapretTray-<ver>-win-x64-portable.zip` — автономный портативный архив.
  3. `SHA256SUMS.txt` — контрольные суммы всех артефактов релиза.
