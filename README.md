**Русский** · [English](README.en.md)

<h1 align="center">
  <picture>
    <source media="(prefers-reduced-motion: no-preference) and (prefers-color-scheme: dark)" srcset="docs/readme/motion/hero-ru-dark.svg"/>
    <source media="(prefers-reduced-motion: no-preference) and (prefers-color-scheme: light)" srcset="docs/readme/motion/hero-ru-light.svg"/>
    <source media="(prefers-color-scheme: dark)" srcset="docs/readme/hero-ru-dark.svg"/>
    <img src="docs/readme/hero-ru-light.svg" alt="Vantun Beta 2. VPN-клиент для Windows на базе Xray-core." width="1040"/>
  </picture>
</h1>

<p align="center">
  <a href="https://github.com/notzlv/Vantun/releases/download/v1.1.0-beta.2/Vantun-1.1.0-beta.2-win-x64-Setup.exe"><img src="docs/readme/download-ru.svg" width="214" height="40" alt="Скачать для Windows x64"/></a>
  <a href="https://t.me/notzlvv"><img src="docs/readme/telegram.svg" width="132" height="40" alt="Канал в Telegram"/></a>
</p>

<p align="center"><a href="https://github.com/notzlv/Vantun/releases/tag/v1.1.0-beta.2">Что нового в Beta 2</a> · <a href="https://github.com/notzlv/Vantun/releases">Все выпуски</a></p>

Подключите свою подписку или добавьте ссылку на сервер. Vantun покажет, какие сайты отвечают через него, и поможет сравнить задержку до подключения. Серверы и подписки в комплект не входят.

## Как выглядит Vantun

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/frame-ru-dark.png"/>
  <img src="docs/readme/frame-ru-glass.png" alt="Главный экран Vantun: слева список серверов, справа статус подключения, задержка и карточки проверенных сайтов." width="1024"/>
</picture>

Главный экран с демонстрационными серверами и результатами: [тёмная тема](docs/readme/screen-ru-dark.png) · [светлый Liquid Glass](docs/readme/screen-ru-glass.png).

## Что умеет клиент

<p align="center">
  <picture><source media="(prefers-reduced-motion: no-preference)" srcset="docs/readme/motion/card-sites-ru.svg"/><img src="docs/readme/card-sites-ru.svg" width="384" alt="23 сервиса: + свои HTTPS-адреса"/></picture>
  <picture><source media="(prefers-reduced-motion: no-preference)" srcset="docs/readme/motion/card-ping-ru.svg"/><img src="docs/readme/card-ping-ru.svg" width="384" alt="4 метода: GET / HEAD / TCP / ICMP"/></picture>
</p>

<p align="center">
  <picture><source media="(prefers-reduced-motion: no-preference)" srcset="docs/readme/motion/card-routes-ru.svg"/><img src="docs/readme/card-routes-ru.svg" width="384" alt="5 профилей: Сравнение узлов"/></picture>
  <picture><source media="(prefers-reduced-motion: no-preference)" srcset="docs/readme/motion/card-subs-ru.svg"/><img src="docs/readme/card-subs-ru.svg" width="384" alt="Подписки: Обновление из списка"/></picture>
</p>

<details>
<summary><strong>Подробнее о возможностях</strong></summary>

- **Проверка сайтов.** Выберите из 23 сервисов или добавьте до шести своих HTTPS-адресов. Нажмите карточку: Vantun объяснит ответ и подскажет, что попробовать.
- **Четыре способа измерить пинг.** GET и HEAD проверяют путь через прокси. TCP и ICMP измеряют связь с самим узлом. Результаты разных методов не смешиваются.
- **Подбор сервера.** Пять профилей оценки помогают сравнить узлы по задержке и стабильности. Можно исключить сервер из подбора, не удаляя его из списка.
- **Подписки и избранное.** Обновляйте выбранную подписку прямо из списка. Vantun запоминает группу и сортировку, а нужные серверы можно добавить в избранное.

</details>

**Профили:** VLESS, VMess, Shadowsocks, Trojan, Hysteria2, SOCKS, HTTP и WireGuard.

**Оформление.** Liquid Glass, AMOLED, Material You с акцентом Windows, Графит, Фьорд и Терракота. Анимации можно уменьшить в настройках.

## Установка

**Windows 10 (сборка 19044 и новее) или Windows 11, x64.**

1. Скачайте [установщик Beta 2](https://github.com/notzlv/Vantun/releases/download/v1.1.0-beta.2/Vantun-1.1.0-beta.2-win-x64-Setup.exe). При обновлении сначала отключите VPN и полностью закройте Vantun, в том числе в трее.
2. Запустите установщик. Для обновления установите новую версию поверх старой.
3. В **Добавить** импортируйте подписку или ссылку на узел, выберите сервер и нажмите **Подключить**.

> Установщик пока без цифровой подписи. Windows SmartScreen может показать предупреждение. Берите файл из официальных [Releases](https://github.com/notzlv/Vantun/releases); отключать защиту Windows не нужно.

## Частые вопросы

<details>
<summary><strong>Что значат «Неясно», «Переход» и «Ограничен»?</strong></summary>

«Неясно» означает, что проверка не подтвердила доступ. Например, стартовая страница Gemini ответила, но про чат это ничего не говорит. «Переход» означает, что сайт перенаправил запрос, а Vantun не проверял конечную страницу. «Ограничен» означает, что сайт отклонил запрос или потребовал вход либо проверку браузера. Выберите карточку, чтобы увидеть пояснение именно для этого ответа. Для проверки чата или входа откройте сервис в браузере через тот же сервер.

</details>

<details>
<summary><strong>Какой метод пинга выбрать?</strong></summary>

Начните с GET: он измеряет время ответа контрольного сайта через прокси. Низкое значение TCP или ICMP само по себе не гарантирует, что сайт откроется. [Подробнее о замерах](docs/PING-METHODS.md).

</details>

<details>
<summary><strong>Чем TUN отличается от системного прокси?</strong></summary>

Системный прокси подходит для приложений, которые учитывают настройки Windows. TUN направляет трафик через виртуальный сетевой адаптер и подходит в том числе для программ, не использующих системный прокси. Для запуска TUN могут понадобиться права администратора.

</details>

## Проект

Vantun основан на [XrayUI-dev](https://github.com/PhoenixNil/XrayUI-dev), использует [Xray-core](https://github.com/XTLS/Xray-core) и [WinUI 3](https://github.com/microsoft/microsoft-ui-xaml).

[Все выпуски](https://github.com/notzlv/Vantun/releases) · [Сборка из исходников](release/README-SOURCE.md) · [Сообщить об ошибке](https://github.com/notzlv/Vantun/issues) · [План до 1.1.0](docs/ROADMAP.md)

[Apache-2.0](LICENSE) · [Лицензии сторонних компонентов](release/THIRD-PARTY-NOTICES.txt). Не публикуйте ссылки на подписки, ключи и пароли в Issues.
