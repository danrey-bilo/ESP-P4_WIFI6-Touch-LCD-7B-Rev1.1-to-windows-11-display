#include "screen.h"
#include <stdio.h>
#include <inttypes.h>
#include <stdatomic.h>
#include <string.h>
#include "driver/uart.h"
#include "driver/usb_serial_jtag.h"
#include "esp_rom_crc.h"
#include "esp_mac.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "freertos/semphr.h"

enum { OFFLINE, UART_LINK, USB_LINK, LINK_COUNT };
#define MAGIC 0x31443450u
#define BAUD 4000000
#define UART UART_NUM_0
static SemaphoreHandle_t tx_lock;
static atomic_int active;
static uint8_t gt_addr;
static char identity[13];
static uint8_t *payload;

static int receive(int link, void *data, int count, int wait_ms)
{
    if (link == USB_LINK) return usb_serial_jtag_read_bytes(data, count, pdMS_TO_TICKS(wait_ms));
    return uart_read_bytes(UART, data, count, pdMS_TO_TICKS(wait_ms));
}

static bool receive_all(int link, void *data, int count)
{
    uint8_t *next = data;
    int64_t deadline = esp_timer_get_time() + 500000 + (int64_t)count * 6;
    while (count > 0) {
        int n = receive(link, next, count > 4096 ? 4096 : count, 180);
        if (n <= 0 || esp_timer_get_time() > deadline) return false;
        next += n;
        count -= n;
    }
    return true;
}

static void send_line(int link, const char *line)
{
    char out[160];
    uint32_t crc = esp_rom_crc32_le(0, (const uint8_t *)line, strlen(line));
    int n = snprintf(out, sizeof(out), "%s %08" PRIx32 "\n", line, crc);
    if (n <= 0 || n >= (int)sizeof(out)) return;
    xSemaphoreTake(tx_lock, portMAX_DELAY);
    if (link == USB_LINK) {
        usb_serial_jtag_write_bytes(out, n, pdMS_TO_TICKS(10));
    } else {
        uart_write_bytes(UART, out, n);
    }
    xSemaphoreGive(tx_lock);
}

static void touch_task(void *arg)
{
    contact_t points[MAX_CONTACTS];
    int last = 0;
    int64_t last_sample = 0, sent = 0;
    for (;;) {
        vTaskDelay(pdMS_TO_TICKS(5));
        int count = touch_poll(points);
        int64_t now = esp_timer_get_time();
        if (count < 0) {
            if (!last || now - last_sample < 150000) continue;
            count = 0;
        }
        last_sample = now;
        int link = atomic_load(&active);
        if (link && (count || last || now - sent >= 120000)) {
            char line[128];
            int pos = snprintf(line, sizeof(line), "P4D1 T %d", count);
            for (int i = 0; i < count; i++) {
                pos += snprintf(line + pos, sizeof(line) - pos, " %d %d %d",
                                points[i].id, points[i].x, points[i].y);
            }
            send_line(link, line);
            sent = now;
        }
        last = count;
    }
}

static void start_links(void)
{
    tx_lock = xSemaphoreCreateMutex();
    assert(tx_lock);
    usb_serial_jtag_driver_config_t usb = { .rx_buffer_size = 32768, .tx_buffer_size = 2048 };
    ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&usb));
    const uart_config_t cfg = {
        .baud_rate = BAUD, .data_bits = UART_DATA_8_BITS, .parity = UART_PARITY_DISABLE,
        .stop_bits = UART_STOP_BITS_1, .flow_ctrl = UART_HW_FLOWCTRL_DISABLE,
        .source_clk = UART_SCLK_DEFAULT,
    };
    fflush(stdout);
    uart_wait_tx_idle_polling(UART);
    ESP_ERROR_CHECK(uart_param_config(UART, &cfg));
    ESP_ERROR_CHECK(uart_set_pin(UART, 37, 38, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE));
    ESP_ERROR_CHECK(uart_driver_install(UART, 65536, 0, 0, NULL, 0));
    ESP_ERROR_CHECK(uart_set_rx_full_threshold(UART, 48));
}

static int process_packet(int link, packet_t *frame)
{
    if (frame->size > MAX_PACKET) return 8;
    if (!receive_all(link, payload, frame->size)) return 9;
    uint32_t crc = esp_rom_crc32_le(0, (const uint8_t *)frame, offsetof(packet_t, crc));
    if (esp_rom_crc32_le(crc, payload, frame->size) != frame->crc) return 1;
    if (frame->type == PING && !frame->size) {
        if (frame->x == 4 && display_crc() != ((uint32_t)frame->h << 16 | frame->w)) return 12;
        return 0;
    }
    if (frame->type == BLANK && !frame->size) return 0;
    return display_draw(frame);
}

void app_main(void)
{
    uint8_t mac[6];
    ESP_ERROR_CHECK(esp_read_mac(mac, ESP_MAC_BASE));
    for (int i = 0; i < 6; i++) snprintf(identity + 2*i, 3, "%02x", mac[i]);
    payload = display_init();
    gt_addr = touch_init();
    display_idle(gt_addr != 0);
    esp_log_level_set("*", ESP_LOG_ERROR);
    start_links();
    if (gt_addr) xTaskCreatePinnedToCore(touch_task, "touch", 4096, NULL, 8, NULL, 1);

    uint32_t window[LINK_COUNT] = {0};
    int64_t last_rx = 0, announced = 0;
    bool streaming = false;
    char line[96];
    for (;;) {
        int64_t now = esp_timer_get_time();
        int current = atomic_load(&active);
        if (current && now - last_rx > 3000000) {
            atomic_store(&active, OFFLINE);
            current = OFFLINE;
            if (streaming) display_idle(gt_addr != 0);
            streaming = false;
        }
        if (!current && now - announced > 500000) {
            snprintf(line, sizeof(line), "P4D1 R %s %u %u %u", identity, WIDTH, HEIGHT, gt_addr);
            send_line(UART_LINK, line);
            if (usb_serial_jtag_is_connected()) send_line(USB_LINK, line);
            announced = now;
        }
        for (int link = UART_LINK; link <= USB_LINK; link++) {
            if (current && link != current) continue;
            uint8_t b;
            if (receive(link, &b, 1, current ? 20 : 2) != 1) continue;
            window[link] = (window[link] >> 8) | ((uint32_t)b << 24);
            if (window[link] != MAGIC) continue;
            window[link] = 0;
            packet_t frame = {.magic = MAGIC};
            if (!receive_all(link, &frame.seq, sizeof(frame)-4)) continue;
            int err = process_packet(link, &frame);
            if (!err) {
                if (frame.type == BLANK) {
                    atomic_store(&active, OFFLINE);
                    if (streaming) display_idle(gt_addr != 0);
                    streaming = false;
                } else {
                    atomic_store(&active, link);
                    if (frame.type != PING && !streaming) {
                        display_brightness(65);
                        streaming = true;
                    }
                    last_rx = esp_timer_get_time();
                }
            }
            const char *caps = (frame.type == PING && frame.x == 3) ? " V3" : "";
            snprintf(line, sizeof(line), "P4D1 A %" PRIu32 " %d %u %s%s", frame.seq, err, gt_addr, identity, caps);
            send_line(link, line);
            break;
        }
    }
}
