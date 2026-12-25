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

### Your own shortcuts

**⚙ > Shortcuts** lists every button with a ✕ to remove it. To add one, type an icon (one emoji or symbol), the keys and an optional hint, then press **Add shortcut** (or Enter). **Restore defaults** brings the built-in list back.

Keys are joined with `+`, in any order and case: `Ctrl+Alt+T`, `Win+Shift+Left`, `F5`, `Ctrl+Plus`. Names: Ctrl, Shift, Alt, Win, A to Z, 0 to 9, F1 to F24, Tab, Esc, Enter, Space, Backspace, Delete, Insert, Home, End, PgUp, PgDn, arrows, PrintScreen, VolumeUp, VolumeDown, VolumeMute, PlayPause, NextTrack, PrevTrack and punctuation such as `.` or `,`. Up to 24 shortcuts.

They are saved in `%APPDATA%\MonitorOnScreen\shortcuts.txt`, one per line as `icon | keys | hint`, so you can also edit the file by hand. Lines that cannot be read are skipped.

### Colors

**⚙ > Colors** has ready-made themes, and three colors you can type as hex codes: accent (borders, bars, lock button), background, and buttons and fields. A color applies as soon as the code is complete. Text turns dark or light by itself to stay readable, so light backgrounds work too.

Clicking the widget does not take focus from your app, so a shortcut acts on the app you were using. (The settings pages do take focus, because typing needs it.) Shortcuts are ignored while the child lock is on.

## Light on resources

While only the round icon shows, the app reads memory only, every 4 seconds. Full readings (CPU, GPU, network, disk, biggest process) start when the panel opens and stop when it closes or settings open. A tall panel scrolls instead of running off a short screen.

## Icon

The default is the kid logo (drawn by `assets/make-logo.ps1`). In settings, pick another built-in icon or **Upload my own photo** (PNG, JPG, BMP or GIF). The photo is copied to
`%APPDATA%\MonitorOnScreen`. Untick **Show RAM % on the icon** to see only the picture.

## Child lock

Click **Child lock keyboard**. The keyboard is ignored until the time is up (30 minutes by default).
To unlock early, hold the unlock button for 2 seconds, or press **Ctrl+Alt+U**.

While locked, every key press pops up a small colored picture in a random place on the screen, for a child to enjoy: A is an apple, B a ball, C a cat, and so on through Z, plus pictures for digits and other keys. The pictures ignore the mouse, fade after about two seconds, and are drawn from the emoji font that ships with Windows (the colored layers are read from its COLR and CPAL tables). Choose the size in settings (**Picture size**: Small, Medium, Large, XL, XXL or XXXL; moving the slider shows a sample), or turn them off with **Show a picture for each key pressed while locked**.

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
