# How P4 Display works

[Overview](../README.md) · [Automatic disconnect](#disconnect) · [Wire protocol](#protocol) · [Flash layout](#flash) · [Measurements](#measurements) · [Build](#build)

## Frame and touch paths

```mermaid
flowchart LR
    subgraph PC["Windows 11 x64"]
        A["MttVDD output<br/>1024 × 600"] --> B["GDI capture<br/>RGB565 conversion"]
        B --> C["Compression<br/>and CRC"]
        H["Windows touch input"] --> A
        S["P4 Display Monitor"] -->|"Enable or disable"| A
    end
    subgraph Board["Waveshare 7B"]
        D["Frame assembly<br/>in PSRAM"] --> E["EK79007<br/>MIPI-DSI"]
        I["GT911"] --> J["I²C polling"]
    end
    C -->|"USB-C"| D
    D -->|"ACK"| C
    J -->|"Touch coordinates over USB-C"| H
```

An [indirect display driver](https://learn.microsoft.com/en-us/windows-hardware/drivers/display/indirect-display-driver-model-overview) adds a monitor to Windows. The host captures only this monitor's desktop area and sends frames over the USB serial link. A second thread handles touch events and acknowledgments. The link carries no audio and needs no network connection.

## Hardware

| Component | 7B Rev1.1 configuration |
| --- | --- |
| ESP32-P4 | Built for v1.0–v1.99, tested on v1.3 silicon. 32 MiB flash and 32 MiB PSRAM at 200 MHz |
| EK79007 | 1024 × 600 RGB565, two MIPI-DSI lanes at 1 Gbit/s each, 52 MHz pixel clock |
| Panel control | Inverted backlight PWM on GPIO32, reset on GPIO33, LDO3 at 2.5 V for D-PHY |
| GT911 | I²C SDA on GPIO7, SCL on GPIO8. Address `0x5D` or `0x14`. Both axes reversed per the 7B BSP |
| H1 · USB TO UART | USB-C, CH343P bridge, UART0 TX37 / RX38. 4 Mbaud 8N1 for display mode and 1.5 Mbaud for flashing |
| H2 · USB | USB-C on GPIO24/25. Integrated USB Serial/JTAG Full Speed. Preferred display and touch port |
| J1 · USB-A | High Speed USB-OTG lines. Unused by this firmware |

H2 uses the [integrated USB Serial/JTAG controller](https://docs.espressif.com/projects/esp-idf/en/release-v5.5/esp32p4/api-guides/usb-serial-jtag-console.html). A faster host port cannot switch that controller to High Speed. The virtual COM baud setting on H2 does not determine the USB bus speed.

See the [Waveshare board guide](https://docs.waveshare.com/ESP32-P4-WIFI6-Touch-LCD-7B), [schematic](https://files.waveshare.com/wiki/ESP32-P4-WIFI6-Touch-LCD-7B/ESP32-P4-WIFI6-Touch-LCD-7B.pdf) and [7B board support package](https://github.com/waveshareteam/Waveshare-ESP32-components/tree/d7567970be6d6a94077727eb69d580d63a898eab/bsp/esp32_p4_wifi6_touch_lcd_7b).

## Source map

| Files | Responsibilities |
| --- | --- |
| [Program](../windows/Program.cs), [Setup](../windows/Setup.cs), [Tray](../windows/Tray.cs) | Entry points, pairing UI, installation, user session, UAC and tray controls |
| [Driver](../windows/Driver.cs), [Displays](../windows/Displays.cs) | MttVDD package checks, owned Plug and Play instance, monitor placement and desktop layout |
| [DisplayPresence](../windows/DisplayPresence.cs), [AdapterService](../windows/AdapterService.cs), [DeviceNodes](../windows/DeviceNodes.cs) | USB session lifetime, service management and adapter state |
| [UsbPort](../windows/UsbPort.cs), [Link](../windows/Link.cs), [Wire](../windows/Wire.cs) | Discovery, pairing, serial transport, packets, CRC and acknowledgments |
| [DesktopCapture](../windows/DesktopCapture.cs), [FrameCodec](../windows/FrameCodec.cs), [Video](../windows/Video.cs) | Desktop capture, pixel conversion, frame selection and transmission |
| [Touch](../windows/Touch.cs) | Contact validation, desktop coordinates, press, move, release and cancellation |
| [main.c](../firmware/main/main.c), [display.c](../firmware/main/display.c), [touch.c](../firmware/main/touch.c) | Board transport, frame reconstruction, LCD control and GT911 polling |
| [flash.py](../firmware/flash.py), [test_flash.py](../tests/test_flash.py) | Device checks, write planning, backup, rollback and offline tests |

<a id="disconnect"></a>

## Automatic disconnect in 1.2.1

The bundled [Virtual Display Driver 26.12.3](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/26.12.3) [substitutes one monitor for a configured count of zero](https://github.com/VirtualDrivers/Virtual-Display-Driver/blob/26.12.3/Virtual%20Display%20Driver%20%28HDR%29/MttVDD/Driver.cpp#L2724-L2730). Removing the desktop area alone can leave a virtual output in Windows Display settings. Version 1.2.1 also toggles the adapter that Setup registered for P4.

1. Setup uses SetupAPI and NewDev to install a single 1024 × 600 mode at 60 Hz. This refresh rate belongs to the virtual display. Setup records the adapter instance in `HKLM\SOFTWARE\P4Display7B`. It refuses to modify an unrelated MttVDD installation.
2. Setup registers **P4 Display Monitor** (`P4Display7BMonitor`) as an automatic Windows service under LocalSystem. Its executable runs from `%ProgramFiles%\P4Display7B-Driver`. The tray app runs separately in the interactive user's session.
3. After the paired board completes the V3 handshake, the tray app signals a system-wide Windows event. Its name is derived from the transport identity and current COM port. The service has permission to wait on this event. It does not accept a path, device ID or command from the tray app.
4. Every 500 ms during normal operation the service checks for a started USB device with a matching live session. It reads the stored instance and validates its MttVDD hardware ID. It calls [CM_Enable_DevNode](https://learn.microsoft.com/en-us/windows/win32/api/cfgmgr32/nf-cfgmgr32-cm_enable_devnode) only when that adapter is disabled and the session is present.
5. On unplug, the physical device disappears even if the app still holds a serial handle. On exit or link failure the event is released. A 1.5-second grace period covers a tray restart for UAC while the same USB device is still present. Physical removal skips this grace period. When the session ends, the service uses Windows Configuration Manager to [disable the owned adapter](https://learn.microsoft.com/en-us/windows/win32/api/cfgmgr32/nf-cfgmgr32-cm_disable_devnode) with persistence across restarts. Windows removes the virtual output while retaining the driver. The service reads the actual state on the next poll and retries failed transitions.
6. On reconnect the tray app keeps the firmware alive while Windows enumerates the adapter. The app attempts to restore the previous position if it still fits next to another screen. A two-screen setup can use [SetDisplayConfig](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setdisplayconfig) to recover the extended topology.

The polling interval is separate from the time Windows needs to apply a display change. A disabled device in Device Manager is expected while disconnected. Removing P4 Display through Installed apps also removes the monitor service. The service handles adapter state only. It never captures the desktop or injects touch.

## Pairing and input

- Setup lists active USB Serial/JTAG (`303A:1001`) and CH343 (`1A86:55D3`) interfaces. It opens only the selected port and waits for a valid 1024 × 600 firmware announcement before sending its first request. For H2 the USB container identity must match the chip ID.
- The paired ID is stored in `%LOCALAPPDATA%\P4Display7B\board.json`. Selecting H1 explicitly also stores the bridge serial. H2 takes priority on subsequent connections. Reusing the same COM number does not grant another board access.
- The host validates the monitor's Plug and Play parent, name, bounds, primary flag and isolation. [InjectTouchInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-injecttouchinput) receives panel coordinates offset by the P4 desktop origin. The host checks contact IDs and ranges 0–1023 and 0–599. Negative desktop origins are supported. Layout changes cancel the input target and stale contacts time out.
- The tray menu can request UAC elevation for the current session. Canceling the prompt preserves the original process. Sign-in startup remains unelevated.

Connect only a trusted board. CRC detects transmission errors and the device ID supports pairing. The local protocol provides no cryptographic authentication or encryption.

<a id="protocol"></a>

## P4D1 wire protocol

### Host to board

A 28-byte header precedes the payload. All integer fields are little-endian.

| Offset | Bytes | Field |
| ---: | ---: | --- |
| 0 | 4 | ASCII `P4D1` |
| 4 | 4 | Sequence number. Zero is reserved |
| 8 | 8 | Four `uint16` values in the order `x, y, width, height` |
| 16 | 4 | Payload length, up to 1,228,800 bytes |
| 20 | 4 | Message type |
| 24 | 4 | CRC32 over the first 24 header bytes followed by the payload |

| Type | Meaning |
| ---: | --- |
| 0 | Ping. `x=3` requests the V3 capability. `x=4` checks the visible buffer CRC32 with its low and high halves in the width and height fields |
| 3 | End the session and show the idle screen |
| 5 / 6 | Full RGB565 keyframe with zlib compression / raw pixels |
| 7 | A zlib-compressed description of a complete frame relative to the two buffers |

The firmware retains types 1 and 2 for older diagnostics. Desktop streaming uses types 5–7. If the board cannot reconstruct a frame it returns error 11 and the host sends a new keyframe.

### Board to host

Each ASCII line ends with a space, eight hexadecimal CRC32 digits and LF. The CRC covers the text preceding the final space.

```text
P4D1 R <id> 1024 600 <touch> <crc>
P4D1 A <seq> <status> <touch> <id> [V3] <crc>
P4D1 T <count> [<finger> <x> <y>]... <crc>
```

**R** announces readiness every 500 ms while idle. **A** acknowledges a sequence number, with status 0 indicating success. **T** contains up to five contacts. The `touch` field is the decimal GT911 address (93 or 20) or 0 when touch is unavailable. The board returns to idle after about three seconds without commands.

### How complete frames reach the panel

The host captures a 32-bit DIB with GDI, draws the cursor if it lies on P4 and converts pixels to RGB565. A raw frame takes 1,228,800 bytes. Sending 30 raw frames each second would require 36.864 MB/s before overhead. The encoder skips identical frames and encodes changes against the last two acknowledged buffers.

- An uncompressed type 7 payload begins with a `uint32` reference frame number and contains 600 row commands.
- A `uint16` tag of 0 keeps the existing hidden row when valid. Tags 1–600 copy visible row `tag − 1`. A hash identifies candidate rows and a pixel comparison confirms the match.
- Tag `0xFFFF` introduces a 64-bit mask. Each set bit selects a group of 16 pixels. New RGB565 values follow in ascending group order.
- The board validates and reconstructs the picture in the hidden buffer. The LCD switches through `esp_lcd_panel_draw_bitmap` and the acknowledgment follows `on_frame_buf_complete`. A decoding error leaves the previous frame visible.
- One frame can be in flight while the PC captures the next image. The host discards prefetched images older than 27 ms. The packet builder reads compressed bytes directly from the encoder buffer.
- A separate task polls GT911 with a 5 ms pause between iterations. A dedicated PC reader thread handles touch without waiting for video acknowledgment. The polling interval alone does not measure end-to-end latency.

<a id="flash"></a>

## Flash layout

The [partition table](../firmware/partitions.csv) preserves the recognized factory layout. A blank chip also needs the supplied bootloader. A board with a recognized factory installation keeps its existing bootloader.

| Address | Region size | Contents |
| --- | ---: | --- |
| `0x002000` | 24 KiB | ESP-IDF bootloader area |
| `0x008000` | 4 KiB | Partition table sector |
| `0x009000` | 24 KiB | NVS |
| `0x00F000` | 4 KiB | PHY initialization |
| `0x010000` | 8 MiB | Original application |
| `0x810000` | 7 MiB | SPIFFS |
| `0xF10000` | 1 MiB | `p4screen` application |

The installer writes and verifies the application first, then the bootloader if needed, and finally the partition table. Updates reuse the active slot. Keep power stable throughout the write. `FACTORY_LAYOUT` is the SHA-256 of one factory partition table sector. The installer leaves eFuses and ESP32-C6 firmware untouched.

<a id="measurements"></a>

## Performance measurements

The 1.1.x prototype ran `--render-test` on physical ESP32-P4 v1.3 silicon over H2. After desktop capture, the benchmark draws a known scene and uses the normal encoding, transmission and scanout path. Touch is disabled during this test. Timings run from capture start to acknowledgment. Prefetching can overlap the preceding frame's transmission.

| Scene | Samples | FPS | Mean | 95th percentile |
| --- | ---: | ---: | ---: | ---: |
| Small moving element | 170 in 3.8 s | 44.7 | 24.1 ms | 33.2 ms |
| Full-screen chart | 99 in 4.8 s | 20.6 | 62.3 ms | 70.4 ms |
| Vertical text scrolling | 215 in 5.0 s | 43.0 | 29.6 ms | 38.9 ms |

Separate tests on H1 and H2 checked the visible CRC32 of 33 frames, including the corners and bottom row. An incomplete frame was rejected without changing the visible image. Hardware checks included two touch targets and switching tabs in Task Manager at matching privilege levels. Finger-to-photon latency was not measured.

The 1.2.1 release checks cover compilation, offline firmware tests, the Windows diagnostic suite and simulated USB session transitions. The physical unplug and reconnect procedure below remains a separate hardware check.

<a id="build"></a>

## Build from source

Use Windows 11 x64, PowerShell 7.2+, the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), Python 3.12 and [ESP-IDF 5.5.5 for esp32p4](https://github.com/espressif/esp-idf/releases/tag/v5.5.5) with its tools installed. The initial dependency restore requires internet access. Run from the repository root in PowerShell 7. Adjust the ESP-IDF path for your machine. The path in `$env:TEMP` must contain no spaces.

```powershell
$env:IDF_PATH = 'C:\Espressif\frameworks\esp-idf-v5.5.5'
.\Build-Release.ps1
```

The build runs Python tests, verifies the driver archive and signatures, publishes the app and service, runs Windows diagnostics and builds the firmware in a fresh temporary directory. Windows and firmware versions must match. Find the EXE, ZIP and `SHA256SUMS.txt` under `dist\release`. Building the project leaves the installed driver, service and board untouched.

<details>
<summary>Build and check individual components</summary>

```powershell
python -m unittest discover -s tests -v
dotnet restore .\windows\P4Display.csproj --locked-mode
dotnet format .\windows\P4Display.csproj whitespace --no-restore --verify-no-changes
.\Build-Windows.ps1
.\Build-Firmware.ps1 -IdfPath $env:IDF_PATH
```

[Windows diagnostics](../windows/Diagnostics.cs) check the driver settings, setup form, USB pairing, CRC, screen bounds, touch states, one keyframe and 32 deltas. They also exercise session events for startup, USB removal, a reused port, process exit and reconnect, and check the adapter decisions without modifying PnP state. Read `tmp\check-pc.log` for the results.

The standalone firmware script produces three binaries in `dist\release\firmware`. Run `Build-Release.ps1` for the distributable package with the installer.

</details>

<details>
<summary>Hardware acceptance checks</summary>

1. Install the release with the board attached. Check that the **P4 Display Monitor** service runs and P4 appears as a single extended screen.
2. Unplug the cable while moving a window on P4. Check that Windows removes the P4 screen and leaves the primary monitor active. Repeat with a static image.
3. Reconnect H2. Confirm that the paired P4 returns and touch remains confined to it. Exit the tray app and check that the output disappears even with USB attached.
4. Sign in with P4 unplugged. Check that Windows has no extra P4 desktop. Start the tray app if necessary and reconnect the board.
5. For frame and touch tests, exit the tray app, free the serial port and connect a single flashed board. The last two tests require the installed driver and service.

```powershell
.\Build-Windows.ps1 -TestPanel
Start-Process -FilePath '.\dist\P4Display-Setup.exe' -WindowStyle Hidden -ArgumentList '--render-test','tmp\render.log' -Wait
Start-Process -FilePath '.\dist\P4Display-Setup.exe' -ArgumentList '--touch-test','tmp\touch.log' -Wait
```

The panel test checks visible framebuffer CRCs. The rendering test takes about 18 seconds. For the input test, tap buttons 1 and 2 along the bottom of the screen. Check each test log, then launch P4 Display from Start. Keep backups, pairing files and raw logs private.

</details>

[Windows setup](../README.md#windows) · [Flash and restore](FLASH.md) · [Third-party notices](../THIRD_PARTY.md)
