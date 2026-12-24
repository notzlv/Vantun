# Vantun

Клиент на базе Xray для Windows с нативным интерфейсом WinUI 3.

> **Alpha.** Проект ещё в разработке. Если столкнулись с ошибкой, сообщите о ней в [Issues](https://github.com/notzlv/Vantun/issues).

[Дорожная карта до беты](docs/ROADMAP.md) · [Диагностика узлов](docs/DIAGNOSTICS.md) · [Скачать Vantun](https://github.com/notzlv/Vantun/releases)

![Vantun 1.0.1 Alpha — демо-серверы](docs/screenshots/vantun-alpha101.png)

## Требования

Windows 10 (19044+) или Windows 11, x64.

## Установка

Скачайте установщик из [Releases](https://github.com/notzlv/Vantun/releases), установите приложение и добавьте собственную подписку или ссылку на сервер.

## Возможности

- VLESS, VMess, Shadowsocks, Trojan, Hysteria2, SOCKS, HTTP и WireGuard.
- Подписки и управление серверами, проверка задержки и диагностика через контекстное меню.
- Настройки с поиском и опциональным восстановлением подключения к тому же серверу.
- Системный прокси, TUN и поддержка HWID.
- Русский интерфейс, светлая и тёмная темы.

## Отличия Vantun

- Настройки и список серверов защищены Windows DPAPI; ключи остаются в профиле пользователя.
- Доступ по LAN только с паролем, отдельным от локального прокси.
- Уведомления о новых версиях ведут на официальный GitHub Vantun, установка вручную.
- Установщик, русская локализация и компактная автономная сборка.

## Обновление

Закройте Vantun, скачайте установщик новой версии из [Releases](https://github.com/notzlv/Vantun/releases) и установите поверх предыдущей. Установщик пока без цифровой подписи, поэтому Windows может показать SmartScreen. Не отключайте системную защиту.

Vantun не выдаёт VPN-серверы. Для работы нужна собственная подписка или конфигурация. Не публикуйте личные ссылки, ключи и пароли в Issues.

## Сборка

[Инструкция по сборке](release/README-SOURCE.md)

## Благодарности

- [XrayUI-dev](https://github.com/PhoenixNil/XrayUI-dev) — основа проекта.
- [Xray-core](https://github.com/XTLS/Xray-core) — сетевое ядро.
- [WinUI 3](https://github.com/microsoft/microsoft-ui-xaml) — интерфейс.

## Лицензия

[Apache-2.0](LICENSE) · [Лицензии сторонних компонентов](release/THIRD-PARTY-NOTICES.txt)
