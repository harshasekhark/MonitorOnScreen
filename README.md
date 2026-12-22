# MonitorOnScreen

A small floating widget for Windows 10/11. It is a round icon until you hover over it.

## Run

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\bin\MonitorOnScreen.exe
```

## Install

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1              # install, start now and at every sign-in
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall   # remove
```

It goes to `%LOCALAPPDATA%\Programs\MonitorOnScreen`, with a Start menu entry. No administrator rights needed.

## Use

- **Hover** to expand, move away to collapse.
- **Drag** it anywhere. The position is remembered.
- **⚙** opens settings: transparency, always on top, start with Windows, lock duration.
- **—** minimizes back to the icon.
- **✕** closes the app; reopen it from the Start menu. The tray icon has open, lock, unlock, reset position and exit.

## Volume, brightness and shortcuts

At the top of the panel:

- **Volume** slider and mute button for the default speakers. They follow changes made elsewhere.
- **Brightness** slider for the monitor the widget is on, sent to the monitor over DDC/CI. If the slider is greyed out, turn **DDC/CI** on in the monitor's own menu. Built-in laptop screens are not supported.
- **Shortcut buttons**, each with its keys as the label. Hover for a hint above the button. The first two arrows go to the desktop on the left or right (**Ctrl+Win+Left/Right**). The rest: **Alt+Tab**, **Win+Tab**, snap left and right, show desktop, screen capture, clipboard history, Task Manager, search and emoji.

Clicking the widget does not take focus from your app, so a shortcut acts on the app you were using. Shortcuts are ignored while the child lock is on.

## Icon

The default is the kid logo (drawn by `assets/make-logo.ps1`). In settings, pick another built-in icon or **Upload my own photo** (PNG, JPG, BMP or GIF). The photo is copied to
`%APPDATA%\MonitorOnScreen`. Untick **Show RAM % on the icon** to see only the picture.

## Child lock

Click **Child lock keyboard**. The keyboard is ignored until the time is up (30 minutes by default).
To unlock early, hold the unlock button for 2 seconds, or press **Ctrl+Alt+U**.

Limits:

- The mouse, the power button and **Ctrl+Alt+Del** still work. Windows does not let apps block Ctrl+Alt+Del.
- Windows running as administrator can still receive keys unless MonitorOnScreen also runs as administrator.
- Exiting the app unlocks the keyboard.

## CPU temperature

Windows gives no reliable CPU temperature. To see it, install
[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), run it as
administrator, and turn on **Options > Remote Web Server > Run** (port 8085). MonitorOnScreen reads it from this PC only.

## Test

```powershell
.\bin\MonitorOnScreen.exe --selftest | Out-Host   # sensors, settings, photo handling
.\bin\MonitorOnScreen.exe --uitest   | Out-Host   # window and keyboard lock; locks the keyboard briefly
```
