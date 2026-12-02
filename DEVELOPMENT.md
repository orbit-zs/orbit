# Разработка и сборка (v2.0)

Этот документ предназначен для разработчиков и мейнтейнеров. Инструкция для пользователей находится в [README.md](README.md), подробная архитектура — в [ARCHITECTURE.md](ARCHITECTURE.md).

## Требования

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (сборка и unit-тесты работают на Windows и Linux; публикация Windows-дистрибутивов — на Windows 10/11 x64).
- Для сборки инсталлятора `.exe`: [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`ISCC.exe` в `PATH` или в стандартной папке установки).

## Структура решения

```text
VpnZapretTray.sln
├── Directory.Build.props          # Единая версия (VersionPrefix), Nullable, Analyzers, TreatWarningsAsErrors
├── Directory.Packages.props       # Central Package Management
├── .editorconfig                  # Правила стиля и Roslyn-анализаторов
├── schemas/settings.schema.json   # JSON Schema для settings.json
├── src/
│   ├── VpnZapretTray.Core/        # Бизнес-логика (net8.0, без привязки к ОС и UI)
│   ├── VpnZapretTray.Ipc/         # Протокол, фрейминг, ACL Named Pipe сервер/клиент
│   ├── VpnZapretTray.Providers/   # Windows SCM, zero-trust executor, Happ, WinDivert/TUN детектор
│   ├── VpnZapretTray.Service/     # Служба VpnZapretTraySvc (net8.0-windows)
│   └── VpnZapretTray.UI/          # Интерфейс на Avalonia 11 (net8.0-windows)
├── tests/
│   └── VpnZapretTray.Tests/       # Unit- и IPC-тесты на xUnit
├── installer/
│   └── VpnZapretTray.iss          # Скрипт инсталлятора Inno Setup
├── build.ps1                      # Локальная сборка, проверка форматирования и тесты
└── release.ps1                    # Сборка Portable ZIP, Inno Setup .exe и SHA256SUMS.txt
```

## Быстрые команды (.NET CLI)

```bash
# Сборка всех 6 проектов в Release (со строгими анализаторами и TreatWarningsAsErrors)
dotnet build VpnZapretTray.sln -c Release

# Запуск всех unit- и IPC-тестов
dotnet test VpnZapretTray.sln -c Release --no-build --verbosity normal

# Проверка форматирования (та же проверка, что и в CI)
dotnet format VpnZapretTray.sln --verify-no-changes --no-restore
```

На Windows также доступны скрипты PowerShell:

```powershell
# Полная проверка: format -> build -> test
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Публикация Portable ZIP + инсталлятора (если установлен Inno Setup) + SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File .\release.ps1
```

Portable ZIP содержит только `VpnZapretTray.exe` и `VpnZapretTray.Service.exe`: документация и JSON Schema остаются в репозитории, лицензия встроена в оба EXE. Для отдельной выходной папки используйте `-ArtifactsDirectory <путь внутри репозитория>`. Приложение из целевой папки публикации должно быть закрыто: ошибка замены EXE прерывает упаковку.

Готовые артефакты сохраняются в папку `artifacts/`:
- `VpnZapretTray-<версия>-win-x64-portable.zip`
- `VpnZapretTray-Setup-<версия>-win-x64.exe`
- `SHA256SUMS.txt`

## Локальный запуск и отладка фоновой службы (Windows)

```powershell
# Установка и запуск фоновой службы (из консоли администратора)
.\artifacts\publish\win-x64\VpnZapretTray.Service.exe --install

# Интерактивный консольный режим для отладки IPC без SCM
.\artifacts\publish\win-x64\VpnZapretTray.Service.exe --console

# Удаление службы
.\artifacts\publish\win-x64\VpnZapretTray.Service.exe --uninstall
```

## Единое версионирование

Версия задаётся **в одном единственном месте** — в файле `Directory.Build.props`:

```xml
<VersionPrefix>2.0.0</VersionPrefix>
```

Из `Directory.Build.props` версия автоматически подставляется во все `.csproj`, метаданные сборок (UI читает версию через `AppVersionInfo`), `release.ps1`, инсталлятор `VpnZapretTray.iss` и workflow GitHub Actions. Дополнительно при релизе обновляется только `CHANGELOG.md`.

## CI/CD и выпуск релиза

Workflow `.github/workflows/build.yml` запускается на `windows-latest`:
1. Проверяет форматирование (`dotnet format --verify-no-changes`).
2. Собирает решение в `Release` с детерминированной сборкой и `TreatWarningsAsErrors=true`.
3. Прогоняет xUnit-тесты со сбором покрытия (Cobertura).
4. Публикует self-contained single-file `VpnZapretTray.exe` и `VpnZapretTray.Service.exe`.
5. Собирает Portable ZIP, инсталлятор Inno Setup `.exe` и генерирует `SHA256SUMS.txt`.
6. При пуше тега `v*` проверяет совпадение тега с `Directory.Build.props` и публикует GitHub Release со всеми артефактами.

```bash
git tag v2.0.0
git push origin v2.0.0
```

## Проверка первого запуска

Мастер проверяет наличие файлов и подготовленность выбранных компонентов, затем сохраняет настройки. Переключения режимов, сетевой проверки VPN и перебора стратегий при настройке нет. После завершения пользователь может отдельно проверить одну выбранную стратегию Zapret; её проверка восстанавливает исходный режим и не изменяет выбранную стратегию или признак завершённой настройки. Настройка VPN-подписки выполняется в самом клиенте. Закрытие или отмена незавершённой подготовки не устанавливает признак готовности; повторный запуск доступен в настройках.

Привилегированная установка (`VpnZapretTray.Service.exe --prepare-zapret`) загружает проверенный официальный архив, создаёт пустые пользовательские списки и размещает runtime и копию службы в `%ProgramFiles%\VpnZapretTray.Managed`. Она не импортирует исполняемые файлы из пользовательской папки. При ограничении API используется закреплённый SHA-256 выпуска 1.10.4; ошибки целостности не обходятся. Системная установка после UAC завершается перед обработкой отмены мастера.

Перед стабильным выпуском требуется ручная проверка установки и отмены UAC на чистых Windows 10/11, включая Zapret-only, VPN-only, оба режима и восстановление после ошибки сети. Автоматические тесты не заменяют эту проверку с реальными драйверами и SCM.

Импорт своей сборки выполняется через одноразовый локальный канал: обычный UI читает выбранную папку, формирует снимок и передаёт его повышенному helper-процессу. В командной строке передаётся SHA-256 снимка; helper не открывает пользовательские исходные пути. Перед активацией проверяются размер, контрольная сумма, пути архива и ACL защищённой копии. BAT-файлы при импорте не исполняются. Изменения в исходной папке требуют повторного импорта.

## Обновление приложения

ORBIT получает список опубликованных релизов, фильтрует stable/preview и выбирает установщик Windows x64. URL ограничен официальным репозиторием. Загрузка ограничена по времени и размеру, проверяется SHA-256 из контрольных сумм и digest GitHub, если он присутствует.

Отдельный непривилегированный процесс из копии helper-EXE создаёт резервную копию двух EXE и settings.json/settings.ini, затем запускает проверенный Setup с UAC. Отмена UAC сохраняет текущий процесс. Установщик работает в режиме обновления: не запускает подготовку Zapret, не меняет автозапуск, не удаляет README и пользовательские файлы. Для переносного запуска отключены деинсталлятор и регистрация установки. Пользовательские каталоги не исполняются с повышенными правами: временные проверочные EXE извлекаются в защищённый каталог установщика.

Перед завершением установщик проверяет загрузку ресурсов интерфейса и версию службы через IPC. При ошибке восстанавливается резервная копия защищённого helper, а Inno Setup откатывает файлы приложения. Настройки хранятся отдельно в AppData; неизвестные поля JSON сохраняются при чтении и записи. Резервные копии доступны в updates/backups внутри каталога профиля. Подписей Authenticode и отдельного подписанного манифеста пока нет; доверие к пакету основано на HTTPS, официальном GitHub-репозитории и контрольных суммах.

В CI tests/Test-InstallerUpdate.ps1 проверяет успешное обновление переносного приложения и искусственную ошибку проверки запуска с откатом обоих EXE и службы. Успешный выпуск также обновляет два готовых EXE в корне main для Code → Download ZIP.
