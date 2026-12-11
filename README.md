<div align="center">

<img src="docs/images/icon.png" width="96" alt="WPIC logo" />

# Windows Post-Install Client (WPIC)

**One tool to bring a freshly installed Windows 10/11 back to life — even with no network at all.**

[![Release](https://img.shields.io/github/v/release/denvisss/WPIC?label=release&sort=semver)](https://github.com/denvisss/WPIC/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/denvisss/WPIC/total?label=downloads)](https://github.com/denvisss/WPIC/releases)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](#-building-from-source)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D6?logo=windows&logoColor=white)](#-requirements)
[![Tests](https://img.shields.io/badge/tests-273%20passing-2ea44f)](#-verification)
[![UI languages](https://img.shields.io/badge/UI-EN%20%7C%20RU-informational)](#)

**English** · [Русский](#-русский)

</div>

---

## 📖 About

WPIC prepares a freshly installed Windows 10/11 (x64) for real use: it brings the network up, installs the software you select and tunes the system — every step offline-capable, logged and reversible.

- 🖧 **Offline drivers** — detects NIC/Wi-Fi adapters without a driver, matches hardware IDs against a curated pack, installs the newest matching version via `pnputil`; third-party drivers can be **exported** to a folder (optionally packed into a single 7z) and **restored** after reinstalling Windows — the export shows a live progress bar with the percentage and estimated time remaining.
- 🧭 **Environment panel** — a bar above the tabs shows the state of winget, Microsoft Store and the NIC driver, each with its own button: install winget with or without the Store (payload is downloaded from official Microsoft sources and verified by SHA-256), restore the Store, update winget, or match a NIC driver from a pack.
- 🗂 **App catalog & winget search** — the *Installing apps* tab opens a curated catalog of 49 popular apps in 7 sections with real app icons, version chips and colored install status; *Popular* is pinned at the top and every section collapses with a click. That is only a starting point: the built-in search installs **any** package from the entire winget repository. Versions and install statuses refresh from winget at startup; multi-select, one install button.
- 🛠 **65 system tweaks** — six collapsible icon categories, collapsed by default, per-category *Select all*, risk dots, automatic registry snapshot, one-click undo.
- 🧹 **Built-in app removal** — 203 curated apps from `configs/bloat.json` in four tiers: **recommended** (nothing breaks), **optional** (your call, the app is replaceable), **caution** (breaks a specific scenario — recorded per app) and **system** (blocked for good: Store, winget, Defender UI, search, shell, codecs). Every row shows what the app is and what happens if you remove it; system entries can never be selected. Category filter, sets (*Ads*, *Games*, *Xbox*, *Social*, *Third-party*, *OEM utilities*), verified removal, optional provisioned cleanup, restore. Edge and OneDrive are desktop programs: they are detected and removed through winget.
- 🩺 **System health** — activation, free disk space, pending reboot, .NET Framework 4.8 / .NET 8 desktop runtime and devices with driver errors, on one panel.
- 🧰 **winget uninstall & driver rollback** — remove any package straight from search results, and drop a third-party driver from the Windows store when a fresh one broke a device.
- ⬆️ **Self-update** — GitHub releases are checked at startup; the update installs in place from Settings.
- 💾 **Setup profiles** — the selected apps and tweaks are saved to a JSON profile and restored after reinstalling Windows or on another machine; catalog and tweaks have their own filter boxes, and *Update all* upgrades every available package in one go.
- 🌐 **Bilingual UI** (EN/RU), dark/light themes, full activity log on screen and on disk.

## 🖼 Screenshots

| App catalog | Built-in app removal |
|---|---|
| ![Catalog](docs/images/catalog-en.png) | ![Built-in apps](docs/images/bloat-ru.png) |

| Drivers tab | System tweaks |
|---|---|
| ![Drivers](docs/images/live-drivers.png) | ![Tweaks](docs/images/tweaks-ru-top.png) |

## 📥 Releases

Download from [GitHub Releases](https://github.com/denvisss/WPIC/releases/latest). Every artifact has a `.sha256` sidecar — verify with `Get-FileHash` or `sha256sum`.

| Artifact | Size | Contents |
|---|---|---|
| `WPIC_1.4.0-full.exe` (also `.zip`) | 302.0 MiB | Inno Setup installer: app + embedded LAN/Wi-Fi driver pack — for a clean machine without network: install, open *Drivers*, press one button |
| `WPIC_1.4.0-lite.exe` (also `.zip`) | 59.0 MiB | The same installer without the driver pack |
| `WPIC_1.4.0-portable.exe` (also `.zip`) | 64.0 MiB | Single-file app, no installer — a USB toolkit, pair it with any compatible driver pack |

Windows 10 (1809+) / 11 x64, administrator rights; the .NET runtime is embedded, internet is needed only for app installation from winget.

## 🖧 Driver packs

The *Drivers* tab finds adapterless NIC/Wi-Fi devices automatically and offers *Match & install*. Any compatible pack works:

- **WPIC format** — a folder with `WPIC-Drivers.7z` (hardware-ID index is read from inside the archive, or from `index.tsv` next to it);
- **External pack** — a folder with `Drivers\*.7z` and `Index\DIA\*.txt`; WPIC builds the index itself and keeps only the newest version per device.

A pack folder (or any file inside it) can be **drag & drop**ped onto the window. Packs are auto-searched next to the exe, in every local drive root and on removable media.

If the adapter is not covered by any local pack, the app consults a remote pack catalog (`catalog/drivers.json`): it names the pack that matches the hardware ID and offers to download it, verifying the SHA-256 from the manifest. `build\make-driver-index.ps1` builds that manifest for a pack folder.

## ⚙️ Customization (no rebuild needed)

`configs/apps.json` and `configs/tweaks.json` sit next to the exe; an embedded copy is used when the file is absent (portable).

```json
{
  "id": "steam",
  "name": "Steam",
  "wingetId": "Valve.Steam",
  "wingetIds": ["Optional.MultiPackage"],
  "windowsFeature": "NetFx3"
}
```

Tweak actions: `registry` (original value and its real type are saved automatically), `systemParameter` (`animations`, `stickyKeysHotkey`, `filterKeysHotkey`) and `command` (cmd command with `undoCommand`). `minBuild`/`maxBuild` and `editions` limit applicability.

`configs/bloat.json` holds the built-in app catalog (format version 2):

```json
{
  "id": "Microsoft.BingNews", "name": "Новости Bing", "nameEn": "Bing News",
  "about": "Лента новостей Microsoft с рекламой.", "aboutEn": "Microsoft news feed with ads.",
  "impact": "Новости останутся доступны в браузере.", "impactEn": "News stay available in the browser.",
  "tier": "recommended", "category": "ads", "os": ["win10", "win11"], "removal": "appx"
}
```

`tier` is `recommended`, `optional`, `caution` or `system`; `system` entries cannot be selected at all, `caution` needs the permission toggle and carries a mandatory `impact`. `os` limits an entry to Windows 10 or 11, `removal` is `appx` or `winget` (desktop programs such as Edge and OneDrive). The file is editable next to the exe and embedded as a fallback; a catalog without `version: 2` is ignored in favour of the built-in one.

**Automatic run** — apply a profile from the command line. The plan is shown and confirmed in the window before anything changes; `--dry-run` stops at the plan:

```
WindowsPostInstallClient.exe --profile=office.json          # apply the profile
WindowsPostInstallClient.exe --profile=office.json --dry-run # show the plan only
```

The plan lists the apps, tweaks and built-in apps that will change, so an unfamiliar machine can be checked before anything is applied.

**Setup profiles** are stored in `%LOCALAPPDATA%\WPIC\profiles\` by default: `{"name": "...", "apps": ["firefox"], "tweaks": ["show-file-extensions"], "bloat": ["Microsoft.BingNews"]}`. Use the *Profile* button in the header to save or load one; unknown identifiers are ignored on load. The same menu exports the selected apps as a winget configuration file (`configuration.dsc.yaml`) that `winget configure` can apply without this app.

## 🔄 Catalog updates

The app and tweak catalogs can be refreshed without a new release. *Settings → Update catalog* downloads `catalog/manifest.json`, and every file is accepted only when its SHA-256 matches and its content parses — a damaged or substituted download cannot replace the catalog. The previous file is kept as `*.bak` next to the new one, and changes apply at the next start.

To publish a catalog change: edit `src/WPIC/configs/*.json`, run `build\make-catalog.ps1`, commit `catalog\`. CI fails if `catalog\` drifts from `configs\`.

## 🧾 Activity report

The *Report* button in the log header writes a self-contained HTML file to `%LOCALAPPDATA%\WPIC\`: what was installed, upgraded, removed, applied and which drivers were installed, with the result of each action and a summary of successes and failures. The report contains no external styles or scripts, so it can be attached to a work order or sent to a customer.

## 🩺 Health panel → catalog

Checks that have a known fix show an *Install* button: the missing .NET runtime is selected in the catalog, ready to install. The check reports the problem and offers the action in one place.

## 🔨 Building from source

Requires .NET 8 SDK, Windows and Inno Setup 6.3+ (installers only). The full installer additionally needs the curated driver pack in `build\payload\DriverPack\` — `run-curate.ps1` rebuilds it from source lists; tests and the portable/lite builds work without it.

```powershell
dotnet test tests\WPIC.Tests\WPIC.Tests.csproj
.\build\build-release.ps1
```

`build-release.ps1` runs Release tests, publishes the app and produces six artifacts — `full` / `lite` / `portable` exe plus a zip of each, all with `.sha256` sidecars — in `build\release\`. The lite installer ships without the driver pack. CI runs the tests on Windows for every push and PR.

## 📁 Data locations

| Data | Path |
|---|---|
| Logs | `%LOCALAPPDATA%\WPIC\logs\` |
| Registry backups / tweak originals | `%LOCALAPPDATA%\WPIC\backup\`, `tweak-originals.json` |
| Driver extraction cache, bundled 7-Zip | `%LOCALAPPDATA%\WPIC\driver-cache\`, `tools\` |
| Downloaded winget payload (cached) | `%LOCALAPPDATA%\WPIC\winget\` |
| Catalog version cache | `%LOCALAPPDATA%\WPIC\catalog-versions.json` |
| Removed built-in apps journal | `%LOCALAPPDATA%\WPIC\bloat-removed.json` |

## ✅ Verification

309 xUnit tests (catalog contract, winget parsing, tweak engine, driver index, localization) plus six offscreen WPF harnesses that drive the real views: catalog rendering and batch install, tweak expanders/select-all/apply/undo on an isolated registry key, winget banner states, pack drag & drop and index-in-archive loading, driver export progress panel states, bloat removal tiers and the system health panel. Run them all with `pwsh -File build\verification\run-harnesses.ps1`.

## 📜 License

The code is licensed under the [MIT License](LICENSE) — copying is permitted with attribution. Bundled component: `7za64.exe` (7-Zip, LGPL). Winget packages are downloaded at runtime from official Microsoft sources and verified by SHA-256. Third-party driver licensing remains the user's responsibility.

---

<div align="center">

## 🇷🇺 Русский

[English](#windows-post-install-client-wpic) · **Русский**

</div>

## 📖 О программе

WPIC готовит чистую Windows 10/11 (x64) к работе: поднимает сеть, устанавливает выбранные приложения и настраивает систему — каждый шаг работает офлайн, пишется в журнал и откатывается.

- 🖧 **Офлайн-драйверы** — находит NIC/Wi-Fi без драйвера, подбирает по ID оборудования из курируемого пака, ставит новейшую подходящую версию через `pnputil`; сторонние драйверы можно **экспортировать** в папку (опционально в один 7z) и **восстановить** после переустановки Windows — экспорт показывает живую полосу прогресса с процентами и примерным временем до конца.
- 🧭 **Панель окружения** — полоса над вкладками показывает состояние winget, Microsoft Store и драйвера сетевой карты; у каждого свой пункт: установка winget с магазином или без (пак скачивается из официальных источников Microsoft и проверяется по SHA-256), восстановление магазина, обновление winget или подбор драйвера NIC из пака.
- 🗂 **Каталог и поиск winget** — вкладка «Установка приложений» открывает курируемый каталог из 49 популярных приложений в 7 разделах с настоящими иконками, чипами версий и цветным статусом установки; «Популярное» закреплено сверху, любой раздел сворачивается кликом. Это только отправная точка: встроенный поиск устанавливает **любое** приложение из всего репозитория winget. Версии и статусы установки обновляются из winget при каждом запуске; мультивыбор, одна кнопка установки.
- 🛠 **65 твиков** — шесть раскрываемых категорий с иконками, свёрнутые по умолчанию, «выбрать все» по категории, точки риска, снимок реестра до применения, откат одной кнопкой.
- 🧹 **Удаление встроенных приложений** — 203 курируемых приложения из `configs/bloat.json` в четырёх уровнях: **безопасно** (ничего не ломается), **по желанию** (решение осознанное, приложение заменяемо), **осторожно** (ломает конкретный сценарий — написано у каждой записи) и **не удалять** (заблокировано навсегда: Магазин, winget, Безопасность Windows, поиск, оболочка, кодеки). В каждой строке написано, что это за приложение и что произойдёт при удалении; системные записи выбрать нельзя. Фильтр по категориям, наборы («Реклама», «Игры», «Xbox», «Соцсети и стриминг», «Сторонний софт», «Утилиты производителей ПК»), проверка факта удаления, опциональная очистка provisioned-пакетов, восстановление. Edge и OneDrive — отдельные программы: они определяются и удаляются через winget.
- 🩺 **Состояние системы** — активация, свободное место, ожидающая перезагрузка, .NET Framework 4.8 / среда выполнения .NET 8 и устройства с ошибкой драйвера на одной панели.
- 🧰 **Удаление через winget и откат драйвера** — удалить любой пакет прямо из результатов поиска и убрать сторонний драйвер из хранилища Windows, если новый сломал устройство.
- ⬆️ **Самообновление** — проверка релизов GitHub при запуске, установка поверх из настроек.
- 💾 **Профили настройки** — выбранные приложения и твики сохраняются в JSON и восстанавливаются после переустановки Windows или на другой машине; в каталоге и твиках появился фильтр, а «Обновить всё» ставит все доступные обновления одной кнопкой.
- 🌐 **Интерфейс** EN/RU, тёмная и светлая темы, полный журнал операций.

## 🖼 Скриншоты

| Каталог приложений | Удаление встроенных приложений |
|---|---|
| ![Каталог](docs/images/catalog-ru.png) | ![Встроенные приложения](docs/images/bloat-ru.png) |

| Вкладка «Драйверы» | Твики системы |
|---|---|
| ![Драйверы](docs/images/live-drivers.png) | ![Твики](docs/images/tweaks-ru-top.png) |

## 📥 Релизы

Скачивание: [GitHub Releases](https://github.com/denvisss/WPIC/releases/latest). У каждого артефакта есть `.sha256` — проверка через `Get-FileHash` или `sha256sum`.

| Артефакт | Размер | Содержимое |
|---|---|---|
| `WPIC_1.4.0-full.exe` (и `.zip`) | 302.0 МиБ | Установщик Inno Setup: приложение + встроенный пак драйверов LAN/Wi-Fi — для чистой машины без сети: установил, открыл «Драйверы», одна кнопка |
| `WPIC_1.4.0-lite.exe` (и `.zip`) | 59.0 МиБ | Тот же установщик без пака драйверов |
| `WPIC_1.4.0-portable.exe` (и `.zip`) | 64.0 МиБ | Портативный exe без установщика — для флешки, в связке с любым совместимым паком |

Windows 10 (1809+) / 11 x64, права администратора; .NET встроен, интернет нужен только для установки приложений через winget.

## 🖧 Паки драйверов

Вкладка «Драйверы» сама находит устройства без драйвера и предлагает «Подобрать и установить». Подойдёт любой совместимый пак:

- **формат WPIC** — папка с `WPIC-Drivers.7z` (индекс читается из архива или из `index.tsv` рядом);
- **внешний пак** — папка с `Drivers\*.7z` и `Index\DIA\*.txt`; индекс строится автоматически, остаются только новейшие версии на устройство.

Папку пака (или любой файл внутри неё) можно **перетащить** на окно. Автопоиск: рядом с exe, в корне локальных дисков и на съёмных носителях.

Если адаптер не покрыт ни одним локальным паком, приложение смотрит удалённый каталог паков (`catalog/drivers.json`): называет пак, подходящий по hardware ID, и предлагает его скачать, сверяя SHA-256 из манифеста. Манифест собирает `build\make-driver-index.ps1` по папке с паками.

## ⚙️ Настройка без пересборки

`configs/apps.json` и `configs/tweaks.json` лежат рядом с exe; при отсутствии файла используется встроенная копия (portable).

```json
{
  "id": "steam",
  "name": "Steam",
  "wingetId": "Valve.Steam",
  "wingetIds": ["Optional.MultiPackage"],
  "windowsFeature": "NetFx3"
}
```

Действия твиков: `registry` (исходное значение и тип сохраняются автоматически), `systemParameter` (`animations`, `stickyKeysHotkey`, `filterKeysHotkey`), `command` (команда cmd с `undoCommand`). `minBuild`/`maxBuild` и `editions` ограничивают применимость.

`configs/bloat.json` — каталог встроенных приложений (версия формата 2):

```json
{
  "id": "Microsoft.BingNews", "name": "Новости Bing", "nameEn": "Bing News",
  "about": "Лента новостей Microsoft с рекламой.", "aboutEn": "Microsoft news feed with ads.",
  "impact": "Новости останутся доступны в браузере.", "impactEn": "News stay available in the browser.",
  "tier": "recommended", "category": "ads", "os": ["win10", "win11"], "removal": "appx"
}
```

`tier` — `recommended`, `optional`, `caution` или `system`; записи `system` выбрать нельзя вообще, `caution` требует включить разрешение и обязательно содержит `impact`. `os` ограничивает запись Windows 10 или 11, `removal` — `appx` или `winget` (программы вроде Edge и OneDrive). Файл можно править рядом с exe, встроенная копия используется как запасная; каталог без `version: 2` игнорируется в пользу встроенного.

**Автоматический прогон** — применить профиль из командной строки. Перед изменениями план показывается и подтверждается в окне; `--dry-run` останавливается на плане:

```
WindowsPostInstallClient.exe --profile=office.json          # применить профиль
WindowsPostInstallClient.exe --profile=office.json --dry-run # только показать план
```

План перечисляет приложения, твики и встроенные приложения, которые изменятся, — на незнакомой машине можно сначала посмотреть, а потом применять.

**Профили настройки** по умолчанию лежат в `%LOCALAPPDATA%\WPIC\profiles\`: `{"name": "...", "apps": ["firefox"], "tweaks": ["show-file-extensions"], "bloat": ["Microsoft.BingNews"]}`. Сохранить и загрузить профиль можно кнопкой «Профиль» в шапке; неизвестные идентификаторы при загрузке игнорируются. В том же меню профиль экспортируется в файл конфигурации winget (`configuration.dsc.yaml`), который применяется командой `winget configure` без этого приложения.

## 🔄 Обновление каталога

Каталоги приложений и твиков обновляются без выпуска новой версии. «Настройки» → «Обновить каталог» скачивает `catalog/manifest.json`, и каждый файл принимается только при совпадении SHA-256 и успешном разборе — повреждённая или подменённая загрузка не может заменить каталог. Предыдущий файл сохраняется рядом как `*.bak`, изменения применяются при следующем запуске.

Чтобы опубликовать изменение каталога: поправить `src/WPIC/configs/*.json`, запустить `build\make-catalog.ps1`, закоммитить `catalog\`. CI падает, если `catalog\` разошёлся с `configs\`.

## 🧾 Отчёт о работе

Кнопка «Отчёт» в заголовке журнала пишет самодостаточный HTML в `%LOCALAPPDATA%\WPIC\`: что установлено, обновлено, удалено, применено и какие драйверы поставлены, с результатом каждого действия и сводкой успехов и ошибок. Внешних стилей и скриптов в файле нет, поэтому его можно приложить к акту или отправить заказчику.

## 🩺 Панель состояния → каталог

У проверок, для которых есть готовое решение, появляется кнопка «Установить»: недостающий рантайм .NET отмечается в каталоге и готов к установке. Проверка сообщает о проблеме и предлагает действие в одном месте.

## 🔨 Сборка

Нужны .NET 8 SDK, Windows и Inno Setup 6.3+ (только для установщиков). Full-установщику дополнительно нужен курируемый пак драйверов в `build\payload\DriverPack\` — `run-curate.ps1` собирает его из исходных списков; тестам и сборкам portable/lite он не требуется.

```powershell
dotnet test tests\WPIC.Tests\WPIC.Tests.csproj
.\build\build-release.ps1
```

`build-release.ps1` прогоняет Release-тесты, публикует приложение и создаёт шесть артефактов — exe и zip для `full` / `lite` / `portable`, у каждого `.sha256` — в `build\release\`. Lite-установщик поставляется без пака драйверов. CI гоняет тесты на Windows для каждого push и PR.

## 📁 Данные приложения

| Данные | Путь |
|---|---|
| Журналы | `%LOCALAPPDATA%\WPIC\logs\` |
| Копии реестра / исходные значения твиков | `%LOCALAPPDATA%\WPIC\backup\`, `tweak-originals.json` |
| Кэш драйверов, встроенный 7-Zip | `%LOCALAPPDATA%\WPIC\driver-cache\`, `tools\` |
| Скачанный winget-пак (кэш) | `%LOCALAPPDATA%\WPIC\winget\` |
| Кэш версий каталога | `%LOCALAPPDATA%\WPIC\catalog-versions.json` |
| Журнал удалённых встроенных приложений | `%LOCALAPPDATA%\WPIC\bloat-removed.json` |

## ✅ Проверка

273 тестов xUnit (контракт каталога, парсинг winget, движок твиков, индекс драйверов, локализация) плюс шесть офскрин-харнесов на реальных вкладках: каталог и пакетная установка, категории-раскрывашки твиков, «выбрать все», применение/откат на изолированном ключе реестра, баннер winget, drag & drop пака, чтение индекса из архива, состояния панели прогресса экспорта драйверов, уровни риска удаления встроенных приложений и панель состояния системы. Запуск всех: `pwsh -File build\verification\run-harnesses.ps1`.

## 📜 Лицензия

Код — под лицензией [MIT](LICENSE) — копирование разрешено с указанием авторства. В составе распространяется `7za64.exe` (7-Zip, LGPL). Пакеты winget скачиваются во время работы из официальных источников Microsoft и проверяются по SHA-256. Ответственность за лицензии сторонних драйверов — на пользователе.
