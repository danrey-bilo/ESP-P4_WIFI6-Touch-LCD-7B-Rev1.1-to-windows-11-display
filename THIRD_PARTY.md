# Third-party software

Copyright © 2026 danrey-bilo. The [PolyForm Noncommercial License 1.0.0](LICENSE) covers the original P4 Display code, documentation and artwork. The components below retain their respective licenses. This is an independent project. Product names and trademarks belong to their owners.

## Firmware

| Component | Purpose | License |
| --- | --- | --- |
| [ESP-IDF 5.5.5](https://github.com/espressif/esp-idf/tree/v5.5.5) | Bootloader, device drivers, system libraries and the ROM miniz interface | [Apache 2.0](licenses/Apache-2.0.txt) and individual SDK component licenses |
| [esp_lcd_ek79007 2.0.2~1](https://components.espressif.com/components/espressif/esp_lcd_ek79007) | LCD controller | [Apache 2.0](licenses/Apache-2.0.txt) |
| [FreeRTOS](https://github.com/espressif/esp-idf/tree/v5.5.5/components/freertos) | ESP-IDF scheduler | [MIT](licenses/FreeRTOS.txt) |
| [Newlib](https://sourceware.org/newlib/) | C standard library | [Notices and licenses](licenses/Newlib.txt) |

ESP-IDF and EK79007 driver © Espressif Systems (Shanghai) CO LTD and contributors. FreeRTOS Kernel V10.5.1 Copyright (C) 2021 Amazon.com, Inc. or its affiliates. All Rights Reserved. FreeRTOS SMP modifications © 2023–2025 Espressif Systems (Shanghai) CO LTD.

The installer invokes [esptool](https://github.com/espressif/esptool) as a separate command-line program. Install it separately using the instructions in `FLASH.md`. The firmware archive includes the Python installer and binary images. It does not redistribute the build toolchain or esptool.

## Windows

- [Virtual Display Driver 26.12.3](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/26.12.3) © 2024 Virtual Display. [MIT license](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/blob/main/windows/driver/LICENSE.txt). Setup embeds the original x64 archive. During installation it configures `vdd_settings.xml` for a single 1024 × 600 output and preserves the original driver binaries.
- [.NET, System.IO.Ports and System.ServiceProcess.ServiceController](https://github.com/dotnet/runtime) © .NET Foundation and Contributors. [MIT license](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/blob/main/licenses/dotnet-MIT.txt) and [third-party notices](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/blob/main/licenses/dotnet-notices.txt). The Windows app and monitor service require a separate installation of .NET Desktop Runtime 10 x64.

Setup copies the application, driver and Windows library licenses to `%LOCALAPPDATA%\P4Display7B`. Firmware licenses travel with the firmware ZIP.
