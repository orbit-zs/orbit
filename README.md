<div align="center">

<p>
  <img src="docs/orbit-banner.png" width="520" alt="ORBIT" />
</p>

# [orbit-zs](https://github.com/orbit-zs) / ORBIT

**Переключение между Zapret, Гибридом (Zapret + Proxy) и VPN на Windows.**

[![Build / Release](https://github.com/orbit-zs/orbit/actions/workflows/build.yml/badge.svg?branch=main&event=push)](https://github.com/orbit-zs/orbit/actions/workflows/build.yml)
[![Release 2.0 RC](https://img.shields.io/badge/Release-2.0.0--rc.11-orange)](https://github.com/orbit-zs/orbit/releases/tag/v2.0.0-rc.11)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

[Скачать 2.0 RC](https://github.com/orbit-zs/orbit/releases/tag/v2.0.0-rc.11) · [English](README.en.md) · [Сообщить о баге](https://github.com/orbit-zs/orbit/issues)

</div>

## Зачем он нужен

ORBIT переключает **Zapret** (`winws.exe` / `winws2.exe`), **Гибрид** (Zapret + точечный локальный SOCKS5-прокси по доменам и приложениям без TUN) и полный **VPN**, останавливает конфликтующие драйверы и откатывается к предыдущему режиму при ошибке.

## Быстрый старт

В архиве **Code → Download ZIP** готовые EXE находятся в корне: распакуйте архив целиком и запустите `VpnZapretTray.exe`.

1. Скачайте [архив или установщик ORBIT 2.0 RC](https://github.com/orbit-zs/orbit/releases/tag/v2.0.0-rc.11) и запустите `VpnZapretTray.exe`.
2. В мастере выберите Zapret, VPN или оба режима. Для Zapret выберите свою папку (поддерживаются `winws.exe` и `winws2.exe` с Lua) или загрузку официальной сборки. После UAC мастер подготовит защищённую копию для службы.
3. Для VPN или прокси-слоя Гибрида укажите любой поддерживаемый клиент: [v2rayN](https://github.com/2dust/v2rayN/releases), [Happ](https://github.com/Happ-proxy/happ-desktop/releases), [AmneziaVPN](https://github.com/amnezia-vpn/amnezia-client/releases), Cloudflare WARP, Nekoray / Nekobox, Hysteria 2 или свой локальный SOCKS5-порт.

> Сборки выпускаются прозрачно через GitHub Actions с `SHA256SUMS.txt` и `gh attestation verify`.

## Интерфейс

| Элемент | Управление |
| --- | --- |
| Сфера | По умолчанию в правом нижнем углу. Клик переключает режим, двойной клик или наведение открывает панель. Можно перетаскивать. |
| Главное окно | Переключатель `ВЫКЛ — ZAPRET — ГИБРИД — VPN`, активная стратегия и пинг. |
| Нижняя панель | **Компоненты**, **Гибрид и перфичи**, **Хоткеи**, **Диагностика и проверка сервисов**, **Настройки**. |

## Возможности

- **Режим ГИБРИД**: весь обычный трафик и игры идут напрямую через Zapret, а выбранные категории («Нейросети», «Соцсети», «Музыка и работа») и свои домены — через локальный SOCKS5-прокси по PAC без включения TUN.
- **Per-App и Telegram**: запуск отдельных `.exe` с SOCKS5, генерация конфигурации для `ProxiFyre` (NDISAPI TCP/UDP), подключение прокси в Telegram Desktop и опциональный запуск `tg-ws-proxy`.
- **Матрица проверки сервисов**: тест YouTube, Discord, Telegram, ChatGPT, Claude, Gemini, Instagram, Spotify, Twitch и GitHub напрямую и через прокси с добавлением в Гибрид в 1 клик.
- **Обновление ORBIT**: **Настройки → Обновления ORBIT** с проверкой SHA-256 и сохранением настроек, сборки Zapret и стратегии.
- Автоподбор стратегии Zapret (`winws.exe` / `winws2.exe`), кастомный трей, горячие клавиши и экспорт диагностики.

<details>
<summary><b>Горячие клавиши</b></summary>

| Действие | По умолчанию |
| --- | --- |
| Zapret | `Ctrl + Alt + Z` |
| Гибрид | `Ctrl + Alt + H` |
| VPN | `Ctrl + Alt + V` |
| Выключить | `Ctrl + Alt + X` |
| Показать окно | `Ctrl + Alt + T` |
| Свернуть в сферу | `Esc` |

Комбинации меняются в разделе **Хоткеи**.

</details>

<details>
<summary><b>Свои изображения маскота</b></summary>

Положите прозрачные `off.png`, `zapret.png` и `vpn.png` в `themes\custom\` рядом с EXE или в `%APPDATA%\VpnZapretTray\themes\custom\`.

</details>

<details>
<summary><b>Настройки и логи</b></summary>

- Настройки: `%APPDATA%\VpnZapretTray\settings.json`
- Логи: `%APPDATA%\VpnZapretTray\logs\app.log`
- [Сборка из исходников](DEVELOPMENT.md)

</details>

## Если что-то не работает

- **Нет службы:** **Компоненты → Установить службу** или **UAC Portable**.
- **Служба отклоняет папку Zapret:** откройте **Настройки → Мастер настройки**, чтобы подготовить защищённую установку. Для своей portable-папки доступен **UAC Portable**.
- **v2rayN работает без TUN:** включите **Полный VPN (TUN) для v2rayN** в настройках и подтвердите UAC.
- **Конфликт WinDivert:** **Компоненты → WinDivert → Очистить**. Сторонний GoodbyeDPI остановите отдельно.
- **Не найден путь:** запустите **Автопоиск** в настройках или укажите папку вручную.

Для сообщения об ошибке экспортируйте ZIP в **Диагностике**, проверьте его на личные данные и приложите к [Issues](https://github.com/orbit-zs/orbit/issues/new/choose).

Лицензия: [MIT](LICENSE).
