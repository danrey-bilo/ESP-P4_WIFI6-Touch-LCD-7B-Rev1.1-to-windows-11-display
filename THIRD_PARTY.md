# Компоненты и лицензии

© 2026 danrey-bilo. Условия [PolyForm Noncommercial 1.0.0](LICENSE) относятся к оригинальному коду, документации и графике P4 Display. Сторонние компоненты сохраняют свои лицензии. Проект независимый. Названия плат, компонентов и систем принадлежат их владельцам.

## Прошивка

| Компонент | Назначение | Условия |
| --- | --- | --- |
| [ESP-IDF 5.5.5](https://github.com/espressif/esp-idf/tree/v5.5.5) | Загрузчик, драйверы, системные библиотеки, интерфейс miniz в ROM | [Apache 2.0](licenses/Apache-2.0.txt) и лицензии отдельных компонентов SDK |
| [esp_lcd_ek79007 2.0.2~1](https://components.espressif.com/components/espressif/esp_lcd_ek79007) | Контроллер LCD | [Apache 2.0](licenses/Apache-2.0.txt) |
| [FreeRTOS](https://github.com/espressif/esp-idf/tree/v5.5.5/components/freertos) | Планировщик ESP-IDF | [MIT](licenses/FreeRTOS.txt) |
| [Newlib](https://sourceware.org/newlib/) | Стандартная библиотека C | [Уведомления и лицензии](licenses/Newlib.txt) |

ESP-IDF and EK79007 driver © Espressif Systems (Shanghai) CO LTD and contributors. FreeRTOS Kernel V10.5.1 Copyright (C) 2021 Amazon.com, Inc. or its affiliates. All Rights Reserved. FreeRTOS SMP modifications © 2023–2025 Espressif Systems (Shanghai) CO LTD.

[esptool](https://github.com/espressif/esptool) устанавливается отдельно и запускается как внешняя программа. В архиве прошивки есть сценарий вызова и образы для микроконтроллера. Внешние инструменты сборки и прошивки в комплект не входят.

## Windows

- [Virtual Display Driver 26.12.3](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/26.12.3) © 2024 Virtual Display. [MIT](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/blob/main/windows/driver/LICENSE.txt). В установщик включён исходный архив x64. При установке изменяется конфигурация `vdd_settings.xml` для одного экрана 1024 × 600. Двоичные файлы драйвера сохраняются без изменений.
- [.NET и System.IO.Ports](https://github.com/dotnet/runtime) © .NET Foundation and Contributors. [MIT](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/blob/main/licenses/dotnet-MIT.txt) и [уведомления](https://github.com/danrey-bilo/ESP-P4_WIFI6-Touch-LCD-7B-Rev1.1-to-windows-11-display/blob/main/licenses/dotnet-notices.txt). Для запуска отдельно требуется .NET Desktop Runtime 10 x64.

После установки лицензии программы, драйвера и библиотек Windows доступны в `%LOCALAPPDATA%\P4Display7B`. Лицензии прошивки поставляются в её ZIP-архиве.
