# LayoutSpeaker

A lightweight, zero-dependency menu bar / system tray utility for **macOS** and **Windows** that speaks your active keyboard layout aloud on the first keystroke, then stays silent for a configurable timeout.

Лёгкая утилита в строке меню (**macOS**) и системном трее (**Windows**) без сторонних зависимостей: при первом нажатии клавиши голосом озвучивает текущую раскладку клавиатуры, а затем замолкает по настраиваемому таймеру.

---

## Features / Возможности

- **Universal language support / Любые языки системы:** works automatically with any keyboard layouts installed in macOS or Windows (`EN`, `RU`, `DE`, `FR`, `UK`, `ES`, `JA`, etc.) — no hardcoded languages.
- **Configurable silence timer / Настраиваемый таймер молчания:** quick presets (`3, 5, 10, 15, 30, 60, 120s`) + custom value.
- **Two timer modes / Два режима таймера:**
  - *From last key* (*От последнего нажатия*) — stays silent while you keep typing; speaks again after a pause of `N` seconds.
  - *From first key* (*От первого нажатия*) — speaks once and stays silent for exactly `N` seconds.
- **Three voice language modes / Три режима языка озвучки:**
  - *Layout's own language (auto)* — speaks `"English"` in English, `"Русский"` in Russian, `"Deutsch"` in German, etc., with automatic fallback if a voice is not installed.
  - *System language* — speaks all layout names in your OS UI language.
  - *Always English* — always speaks layout names in English.
- **Optional immediate announce on layout switch** (*Озвучивать сразу при смене раскладки*).
- **Speech speed control** (*Normal / Fast / Very Fast*), **Pause/Resume**, and automatic **RU / EN** menu localization.

---

## Download / Скачать

Check the [Releases](../../releases) page for pre-built binaries:
- **macOS (Apple Silicon + Intel):** `LayoutSpeaker-macOS-universal.zip`
- **Windows 10/11:** `LayoutSpeaker-Windows.exe`

### First launch notes / Первый запуск
- **macOS:** Because the app is not notarized with a paid Apple Developer certificate, unzip `LayoutSpeaker.app` into `/Applications` and run once in Terminal:
  ```bash
  xattr -cr /Applications/LayoutSpeaker.app
  ```
  Then grant permission in **System Settings → Privacy & Security → Accessibility** (*Системные настройки → Конфиденциальность и безопасность → Универсальный доступ*).
- **Windows:** If SmartScreen shows a warning on first run, click **More info → Run anyway** (*Подробнее → Выполнить в любом случае*).

---

## Build from Source / Сборка из исходников

### macOS
Requires Xcode Command Line Tools (`swiftc`).

```bash
cd macos
chmod +x build_macos.sh
./build_macos.sh              # native build for your Mac
# or:
./build_macos.sh --universal  # universal binary (Apple Silicon + Intel)
open LayoutSpeaker.app
```

### Windows 10 / 11
No SDK or Visual Studio required — uses the built-in .NET Framework `csc.exe`.

1. Open the `windows` folder.
2. Double-click `build_windows.bat`.
3. `LayoutSpeaker.exe` (~30 KB) will be compiled and launched automatically.

---

## License

MIT License — see [LICENSE](LICENSE).
