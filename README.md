<p align="center">
  <img src="docs/assets/hero.svg" width="100%" alt="P4 Display — a USB-C touchscreen for Windows 11 on Waveshare 7B Rev1.1">
</p>

<p align="center">
  <a href="https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/releases/latest"><strong>Download v1.2.1</strong></a>　·　
  <a href="docs/FLASH.md">Flash the board</a>　·　
  <a href="#windows">Windows setup</a>　·　
  <a href="#help">Troubleshooting</a>　·　
  <a href="docs/TECHNICAL.md">How it works</a>
</p>

**P4 Display** turns the seven-inch Waveshare 7B into a second touchscreen for Windows 11. Move a dashboard, music player or Task Manager onto the panel and control it there. Touch input stays inside the P4 desktop.

One USB-C cable carries the picture to the board and up to five touch contacts back to Windows. The desktop runs locally without Wi-Fi or an online account.

> [!TIP]
> **New in 1.2.1 — unplug the board to remove its screen.** Windows drops the virtual monitor when you disconnect P4 or exit the app. With the tray app running, reconnect the paired board to bring the screen back. If you already have 1.2.0 firmware, just [update the Windows app](#windows).

## Downloads

| Release asset | What you get |
| --- | --- |
| [**Windows 11 x64 installer** · EXE](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/releases/download/v1.2.1/P4Display-Setup.exe) | Tray app, P4 Display Monitor service and Virtual Display Driver 26.12.3 |
| [**7B firmware** · ZIP](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/releases/download/v1.2.1/P4Display-Firmware-7B-v1.2.1.zip) | Three binary images, a Python installer, backup and restore support, and a flashing guide |
| [**SHA256SUMS.txt**](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/releases/download/v1.2.1/SHA256SUMS.txt) | SHA-256 checksums for both downloads |

<details>
<summary>Verify the downloads in PowerShell</summary>

Open PowerShell in your download folder. Compare each `Hash` with the line for the same filename in `SHA256SUMS.txt`.

```powershell
Get-FileHash .\P4Display-Setup.exe, .\P4Display-Firmware-7B-v1.2.1.zip -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

The P4 Display installer and monitor service are unsigned. The bundled driver catalog and DLL are signed by SignPath Foundation. The build checks the archive hash, both signatures and the signing certificate. Keep Windows driver signature enforcement enabled.

</details>

## Compatibility

> [!IMPORTANT]
> Check all three markings on the back of your board. Look for **ESP32-P4-WIFI6-Touch-LCD-7B**, **1024×600 Pixels** and **Rev1.1**. Similar boards can use different panels, pin assignments and flash layouts.

| Component | Requirement |
| --- | --- |
| Chip | Early ESP32-P4 **v1.x** silicon. Hardware tests used v1.3. Silicon v3.x needs a different build |
| Board | 32 MiB flash, 32 MiB PSRAM, EK79007 LCD and GT911 touch controller |
| Flash layout | Recognized factory layout with a free slot, an existing P4 Display installation or completely blank flash |
| Computer | Windows 11 x64, a primary monitor and [.NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) installed system-wide. Setup requires administrator approval |
| Flashing only | [Python 3.12](https://www.python.org/downloads/windows/), `esptool 5.7.0` and a USB-C data cable |

## Two ports, one cable

| Step | Board label | Use |
| :---: | --- | --- |
| **1** | **USB TO UART** · H1 | Flash or restore through the CH343 bridge. Find its COM number in Device Manager |
| **2** | **USB** · H2 | Run the display. Move the same cable here after flashing. Windows will usually assign a different COM number |
| — | **USB-A** · J1 | Leave the large rectangular connector empty |

### 1. Flash the board

Follow the [flashing and recovery guide](docs/FLASH.md). Extract the firmware ZIP, connect **USB TO UART** and run `flash.py install` with the port number for your board. Before asking you to type **INSTALL**, the tool reads the entire flash, verifies it against the device and checks the layout.

Keep a private copy of the `backups` folder. You will need it to restore the previous firmware. When the board restarts and shows **WAITING FOR WINDOWS**, move the cable to **USB**.

<a id="windows"></a>

### 2. Install or update the Windows app

1. Install **.NET Desktop Runtime 10 x64** for all users. Select **Desktop Runtime** on the Microsoft download page.
2. If you are updating, exit the existing P4 Display app from its tray menu. Connect the flashed board to **USB**.
3. Run [P4Display-Setup.exe](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/releases/download/v1.2.1/P4Display-Setup.exe). Select the **USB / ESP32-P4** port. If you plugged in the board after opening Setup, click **Refresh**.
4. Choose whether to start the app at sign-in. Click **Install** and approve the Windows prompt for the driver and monitor service. Restart if Windows asks you to.
5. Open **Settings → System → Display**. Select **Extend these displays** and set P4 to **1024 × 600** in landscape orientation. Keep your existing monitor primary. Drag the P4 rectangle to the side where the panel sits.
6. Move Notepad to P4 and tap its menu. To move the active window between screens, press <kbd>Win</kbd> + <kbd>Shift</kbd> + <kbd>←</kbd> or <kbd>→</kbd>.

Setup verifies the firmware response and saves the pairing on this PC. A new COM number does not break the pairing. To pair a different board, run Setup again.

### 3. Check automatic disconnect

With both screens active, unplug the USB-C cable. The P4 screen should disappear from **Settings → System → Display**. The driver stays installed and its adapter may appear disabled in Device Manager. Reconnect the same board with the tray app running. Windows should extend the desktop again after the board answers.

The **P4 Display Monitor** service starts with Windows and controls only the virtual adapter created by Setup. The tray app handles video and touch. If **Start at sign-in** is off, launch **P4 Display 7B** from Start when you want to use the screen.

### 4. Use touch and elevated windows

Right-click the monitor icon in the system tray. **P4 touch input** enables up to five contacts. The app suspends touch when P4 is primary, mirrored, overlapping another screen or disconnected.

For **Task Manager** or another elevated app, choose **Control elevated windows…** and approve UAC on your main monitor. This runs the tray app as administrator until you exit. Sign-in startup keeps standard privileges. The panel cannot control the protected UAC desktop.

The tray menu also includes **Display settings**, **Start at sign-in**, **Open log** and **Disconnect and exit**.

## Picture quality and performance

The board assembles each new 1024 × 600 frame in a hidden buffer before switching the LCD to it. Text appears at native resolution without a blurry preview. Compression is lossless after conversion to the panel's RGB565 color format.

| USB · H2 test scene | Acknowledged frames per second |
| --- | ---: |
| Moving full-screen chart | **20.6** |
| Vertical text scrolling | **43.0** |
| Small moving element | **44.7** |

These [synthetic measurements](docs/TECHNICAL.md#measurements) came from the 1.1.x prototype on physical v1.3 silicon. Throughput depends on how much the picture changes. Photos and video often compress poorly, so a steady 30 fps is not guaranteed. The tray counter measures new frames acknowledged by the board. **Idle** means the current picture needs no update.

<a id="help"></a>

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| No port appears | Use a data cable. Flash through H1 with CH343 and run through H2 with USB Serial/JTAG. Close serial consoles and click **Refresh** |
| The panel stays on **WAITING FOR WINDOWS** | Start the tray app and check its status. If it is paired with another board, run Setup again and select the correct port |
| The virtual screen stays after unplugging | Check that version 1.2.1 is installed. Open `services.msc` and check **P4 Display Monitor**. If it is missing or stopped, reconnect the board and run Setup again. You can disconnect just P4 in Display settings in the meantime |
| No screen after reconnecting | Check the tray app and the service. Wait for the firmware handshake. Check **Extend these displays** and the 1024 × 600 mode |
| Windows cannot enable P4, code −1 | Check that P4 has its own area of the desktop and that it does not overlap another display |
| Another Virtual Display Driver installation was found | Setup preserves the existing configuration. Identify the application using it before making changes |
| A touch circle appears but the window ignores taps | Check **P4 touch input** and try Notepad. For elevated windows, use **Control elevated windows…** in the tray menu |
| The panel shows **TOUCH ERROR** | Disconnect power, reconnect and check the board model and revision. Touch input requires a working GT911 |
| Need a diagnostic log | Click **Open log**. Remove personal paths and device IDs before sharing an excerpt in [Issues](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/issues) |

## Remove or restore

- **Remove the Windows software.** Open **Settings → Apps → Installed apps → P4 Display for Waveshare 7B → Uninstall**. This removes the tray app, startup entry, monitor service and its virtual adapter. The board keeps its firmware.
- **Restore the previous firmware.** Connect **USB TO UART** and follow the [restore instructions](docs/FLASH.md#restore) with your own `backups` folder.

## Development

[Hardware and protocol](docs/TECHNICAL.md) · [Build from source](docs/TECHNICAL.md#build) · [Flash tests](tests/test_flash.py) · [Release history](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/releases)

The C# WinForms app and monitor service live in `windows/`. The ESP-IDF firmware is in `firmware/main/`. Run `Build-Release.ps1` to produce the EXE, firmware ZIP and checksums. Board IDs, flash backups, logs and pairing files stay local.

## License

Copyright © 2026 **danrey-bilo** · [PolyForm Noncommercial 1.0.0](LICENSE)

You may use, modify and share the original code, documentation and artwork for noncommercial purposes under the [license terms](LICENSE). Commercial use, including selling devices with this firmware or distributing the software for payment, requires separate permission from the copyright holder. [Third-party components](THIRD_PARTY.md) retain their own licenses.
