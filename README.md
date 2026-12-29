# Bluetti Widget

A small Windows 11 widget that shows the charge of a Bluetti power station on the taskbar, next to the clock.
It talks to the station directly over Bluetooth LE: no cloud, no account, no phone.

![On the taskbar](docs/taskbar.png)

![Panel](docs/panel.png)

![Notification](docs/notification.png)

*The pictures show simulated data. The interface is in English and Ukrainian: it follows the language of Windows, and the right-click menu switches it.*

## Quick start

1. Download **BluettiWidget.exe** from the [latest release](https://github.com/theOleksiyHoncharov/bluetti-widget/releases/latest) and put it where you want to keep it. Nothing else to install.
2. Switch the station on and close the Bluetti app on your phone.
3. Run the file. The widget finds the station by itself and connects. If several are nearby, it asks which one is yours.

The first start takes several seconds longer, because the file unpacks itself. The file is not signed, so Windows may show "Windows protected your PC": *More info*, then *Run anyway*. The release notes give its SHA-256, and it is built by [this workflow](.github/workflows/release.yml) from the code here.

**Nothing found?** The panel tells what to check. Most often it is the phone app holding the connection, or a desktop PC without its Wi-Fi/Bluetooth antennas screwed in.

## What it does

- Charge, input and output power, refreshed about every 5 seconds.
- AC and DC output switches. Switching off always asks first.
- Windows notifications and a list of events for power cuts, low or high mains voltage, and faults of the station. The panel shows a new event once; after you have seen it, it stays only in the event log, which opens with its own button.
- Reconnects by itself after a lost signal. After a manual disconnect it stays away until you press connect, also after a restart.
- Can start with Windows (right-click menu).

## Events: what the station says and what the widget works out

- **Reported by the station:** warning and fault codes, such as grid voltage high or low, inverter overload, battery voltage low.
- **Worked out by the widget** from the readings: no mains power, mains power is back, the station does not take mains power although there is voltage, AC outlets switched off by something other than the widget.

Codes and mains voltage are read only from stations with the newer protocol. The code table comes from voltkeeper, where its place was confirmed on an AC2A; on the AC70 it was read with no fault present, so no real alarm has been seen yet. The widget learns of events only while it is connected; after a break in the connection it compares the readings and says so.

## Models

Tried on a real **AC70** only: reading, mains voltage, and switching the DC output. AC switching was tried only on a simulated station.

Register maps for other models come from [bluetti-bt-lib](https://github.com/Patrick762/bluetti-bt-lib) and were not checked here:
AC2P, AC60, AC60P, AC180, AC180P, AC200L, AC200M, AC200PL, AC300, AC500, EB3A, EL10, EL30V2, EL100V2, EP500, EP500P and Handsfree 2 with switches;
AC2A, AC50B, AC70P, AC180T, AP300, EP600, EP760, EP800, EP2000, Handsfree 1, PR30V2 and PR100V2 for reading only.

**Switching an output off cuts the power at once to everything plugged into it, which may include this PC. Use at your own risk.**

## Build it yourself

The widget needs 64-bit Windows 10 2004 or later (made and tried on Windows 11) and a Bluetooth LE adapter. Building needs the .NET SDK 11.

```powershell
dotnet publish src\BluettiWidget.csproj -c Release -o app
app\BluettiWidget.exe
```

- `app\BluettiWidget.exe --demo` runs on simulated data, without Bluetooth.
- `--demo --outage` also plays a power cut. `--en` and `--uk` choose the language.
- `app\BluettiWidget.exe --selftest report.txt` checks the protocol against a simulated station.

Settings, events and the log are kept in `%LOCALAPPDATA%\BluettiWidget`, or next to the program if `settings.json` is already there. The settings hold the Bluetooth address and serial number of your station, so do not share them.

## Українською

Віджет для Windows 11 показує заряд станції Bluetti біля годинника і вмикає та вимикає виходи AC і DC. Працює напряму через Bluetooth, без хмари й телефону.
Швидкий старт: завантаж BluettiWidget.exe з [останнього випуску](https://github.com/theOleksiyHoncharov/bluetti-widget/releases/latest), увімкни станцію, закрий додаток Bluetti на телефоні й запусти файл. Станцію віджет знайде сам.
Показує сповіщення про перебої та напругу мережі.
Лівий клік відкриває панель, правий клік відкриває меню. На справжній станції перевірено лише AC70: читання даних і перемикання портів DC.

## Licence

[GPL-3.0](LICENSE) or later. The protocol is based on MIT-licensed work, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

This project is not affiliated with or endorsed by Bluetti.
