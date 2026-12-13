idf_component_register(SRCS "main.c" "display.c" "touch.c"
    PRIV_REQUIRES esp_driver_i2c esp_driver_ledc esp_driver_uart esp_driver_usb_serial_jtag
                  esp_driver_jpeg esp_lcd esp_timer esp_psram esp_hw_support)
