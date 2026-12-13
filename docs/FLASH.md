# Flash and restore a Waveshare 7B

[Download v1.2.1](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/releases/tag/v1.2.1) · [Windows setup](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display#windows) · [Flash layout](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/blob/main/docs/TECHNICAL.md#flash)

> [!IMPORTANT]
> Check the markings on the back of your board. This package targets **ESP32-P4-WIFI6-Touch-LCD-7B**, **Rev1.1**, **1024 × 600**, with **ESP32-P4 v1.x** silicon, 32 MiB flash and 32 MiB PSRAM. Rev1.1 is the PCB revision. The installer checks the chip revision separately. Only confirm a write on this exact board model.

**Already running P4 Display 1.2.0?** The automatic monitor disconnect feature is part of the Windows package. You can [update the Windows app](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display#windows) without reflashing the board.

## 1. Prepare the firmware package

Download **P4Display-Firmware-7B-v1.2.1.zip** from the release assets. The GitHub `Source code` archives do not include the compiled images. Extract the firmware ZIP to a writable local folder such as `C:\P4\Firmware`. Allow at least 150 MB of free space for reading, verifying and backing up the flash.

Install [Python 3.12 x64 for Windows](https://www.python.org/downloads/windows/) with the Python Launcher. Open PowerShell in the extracted folder containing `flash.py` and the three `.bin` files. Run these commands in order.

```powershell
py -3.12 -m venv .venv
.\.venv\Scripts\python.exe -m pip install esptool==5.7.0
.\.venv\Scripts\python.exe .\flash.py check
```

The `check` command verifies the image hashes, application header and partition table offline. If it fails, download the ZIP again and compare its hash with `SHA256SUMS.txt` on the release page.

## 2. Find the programming port

1. If P4 Display is running, choose **Disconnect and exit** in the system tray. Close serial consoles and other programs that use the board.
2. Connect one USB-C data cable to **USB TO UART** (H1). Leave the other USB-C port and the large USB-A port empty.
3. Open **Device Manager → Ports (COM & LPT)**. Look for the new **USB-Enhanced-SERIAL CH343** entry. If it is missing, check the cable and the [CH343 driver from WCH](https://www.wch-ic.com/downloads/CH343SER_EXE.html).
4. Note the port number. Replace `COM4` in the examples with the port shown for your board.

## 3. Back up the board and install

```powershell
.\.venv\Scripts\python.exe .\flash.py install --port COM4
```

The installer checks the CH343 bridge, chip model, revision, flash size and security settings. It reads all 32 MiB, verifies the read against the board, checks the layout and saves the original image as `backups\<board-id>\original.bin` with `original.sha256`. This can take several minutes. The screen may go dark during the read.

**Before you confirm the write**, copy the entire `backups` folder to a safe location. The dump may contain private data. Never upload or share it. The installer verifies any existing backup and keeps the first copy intact.

| Detected state | Planned writes |
| --- | --- |
| Recognized factory layout with an empty slot | Application at `0xF10000`, then the table at `0x8000` |
| P4 Display already installed with this layout | Only the application slot, if its contents changed |
| Completely blank flash, all bytes `FF` | Application, bootloader at `0x2000`, then the table |
| Unknown layout, occupied slot, unsupported chip, Secure Boot or flash encryption enabled | The installer stops before writing |

Review the proposed regions. Type **INSTALL** in uppercase and press Enter to proceed. Press Enter without typing anything to cancel. Keep the cable connected until you see `Verified. Board restarted.` or `Already up to date.`. The installer verifies each region before writing the next one.

When the screen shows **WAITING FOR WINDOWS**, move the cable to **USB** (H2) and follow [Windows setup](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display#windows).

> [!WARNING]
> Do not flash `p4screen.bin` at `0x0` or merge the images with padding between them. The gaps contain factory data. A full-chip erase destroys that data.

<a id="restore"></a>

## Update or restore

**Update.** Extract the new release into a separate folder. Copy your original `backups` folder into it before running the installer. Repeat steps 1–3. Without your first backup, the installer can only save the current state of the board.

**Restore.** Use the firmware folder that contains your verified backup. Reconnect **USB TO UART** and substitute your current COM port.

```powershell
.\.venv\Scripts\python.exe .\flash.py restore --port COM4
```

The installer checks the board ID, backup SHA-256, current partition layout and all regions outside the installation. Review the proposed writes, then type **RESTORE**. This returns the board to its state at the time of the first backup. If it was blank, it will be blank again.

**If a check fails.** After a refusal before writing, press RESET to leave the bootloader. If power failed during a write, keep the backup, restore stable power and reconnect through H1. Automatic recovery stops on `Unknown partition layout`, `Other flash contents changed` or `Backup checksum mismatch`. Keep the original hashes intact and use only your own backup. When [reporting a problem](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/issues), include the error text with identifying information removed.

[esptool documentation](https://docs.espressif.com/projects/esptool/en/latest/esp32p4/esptool/basic-commands.html) · [Board schematic](https://files.waveshare.com/wiki/ESP32-P4-WIFI6-Touch-LCD-7B/ESP32-P4-WIFI6-Touch-LCD-7B.pdf)
