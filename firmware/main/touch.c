#include "screen.h"
#include "driver/i2c_master.h"
#include "esp_log.h"

static i2c_master_dev_handle_t touch;
static uint16_t span_x = WIDTH, span_y = HEIGHT;

static bool read_bytes(uint16_t reg, uint8_t *dst, size_t count)
{
    const uint8_t addr[] = {reg >> 8, reg & 255};
    return i2c_master_transmit_receive(touch, addr, 2, dst, count, 35) == ESP_OK;
}

static uint16_t le16(const uint8_t *p)
{
    return p[0] | (p[1] << 8);
}

uint8_t touch_init(void)
{
    const i2c_master_bus_config_t cfg = {
        .i2c_port = 0, .sda_io_num = 7, .scl_io_num = 8,
        .clk_source = I2C_CLK_SRC_DEFAULT, .glitch_ignore_cnt = 7, .flags.enable_internal_pullup = true,
    };
    i2c_master_bus_handle_t bus;
    ESP_ERROR_CHECK(i2c_new_master_bus(&cfg, &bus));
    const uint8_t addresses[] = {0x5d, 0x14};
    for (int i = 0; i < 2; i++) {
        const uint8_t addr = addresses[i];
        if (i2c_master_probe(bus, addr, 60) != ESP_OK) continue;
        const i2c_device_config_t dev = {
            .dev_addr_length = I2C_ADDR_BIT_LEN_7, .device_address = addr, .scl_speed_hz = 400000,
        };
        ESP_ERROR_CHECK(i2c_master_bus_add_device(bus, &dev, &touch));
        uint8_t id[5] = {0}, limits[4];
        if (read_bytes(0x8140, id, 4) && read_bytes(0x8048, limits, 4)) {
            if (le16(limits) >= 100 && le16(limits + 2) >= 100) {
                span_x = le16(limits);
                span_y = le16(limits + 2);
            }
            ESP_LOGI("touch", "GT%s @0x%02x %ux%u", (char *)id, addr, span_x, span_y);
            return addr;
        }
        i2c_master_bus_rm_device(touch);
        touch = NULL;
    }
    return 0;
}

// -1 is no new sample. A zero count with the ready bit set is a real release.
int touch_poll(contact_t *points)
{
    uint8_t status;
    if (!touch || !read_bytes(0x814e, &status, 1) || !(status & 0x80)) return -1;
    int count = status & 15;
    uint8_t data[MAX_CONTACTS * 8];
    if (count > MAX_CONTACTS || (count && !read_bytes(0x814f, data, count * 8))) count = 0;
    const uint8_t clear[] = {0x81, 0x4e, 0};
    if (i2c_master_transmit(touch, clear, sizeof(clear), 35) != ESP_OK) return 0;
    unsigned seen = 0;
    for (int i = 0; i < count; i++) {
        const uint8_t *p = data + 8*i;
        const int id = p[0] & 15;
        unsigned x = le16(p+1), y = le16(p+3);
        if (x > span_x || y > span_y || (seen & (1u << id))) return 0;
        seen |= 1u << id;
        // The 7B BSP mirrors both axes. Preserve the active area even on older GT911 configs.
        if (x == span_x) x--;
        if (y == span_y) y--;
        points[i] = (contact_t){id, WIDTH - 1 - x * WIDTH / span_x, HEIGHT - 1 - y * HEIGHT / span_y};
    }
    return count;
}
