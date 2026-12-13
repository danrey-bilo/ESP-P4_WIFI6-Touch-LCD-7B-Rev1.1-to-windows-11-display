#include "screen.h"
#include <string.h>
#include "driver/jpeg_decode.h"
#include "esp_rom_crc.h"
#include "esp_system.h"
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "driver/ledc.h"
#include "esp_lcd_ek79007.h"
#include "esp_lcd_panel_ops.h"
#include "esp_ldo_regulator.h"
#include "esp_heap_caps.h"
#include "miniz.h"

static esp_lcd_panel_handle_t panel;
static jpeg_decoder_handle_t decoder;
static uint16_t *fb[2];
static unsigned front;
static uint32_t last_seq, last_crc;
static bool older_valid;
static SemaphoreHandle_t scanout;

static bool IRAM_ATTR frame_complete(esp_lcd_panel_handle_t lcd, esp_lcd_dpi_panel_event_data_t *evt, void *ctx)
{
    BaseType_t wake = pdFALSE;
    xSemaphoreGiveFromISR(scanout, &wake);
    return wake == pdTRUE;
}

static uint8_t *input;
static uint16_t *pixels;
static size_t output_size;
static tinfl_decompressor *inflater;

void display_brightness(unsigned percent)
{
    if (percent > 100) return;
    ledc_set_duty(LEDC_LOW_SPEED_MODE, LEDC_CHANNEL_0, 1023 * percent / 100);
    ledc_update_duty(LEDC_LOW_SPEED_MODE, LEDC_CHANNEL_0);
}

uint8_t *display_init(void)
{
    const ledc_timer_config_t timer = {
        .speed_mode = LEDC_LOW_SPEED_MODE, .duty_resolution = LEDC_TIMER_10_BIT,
        .timer_num = LEDC_TIMER_1, .freq_hz = 5000, .clk_cfg = LEDC_AUTO_CLK,
    };
    const ledc_channel_config_t light = {
        .gpio_num = 32, .speed_mode = LEDC_LOW_SPEED_MODE,
        .channel = LEDC_CHANNEL_0, .timer_sel = LEDC_TIMER_1, .flags.output_invert = 1,
    };
    ESP_ERROR_CHECK(ledc_timer_config(&timer));
    ESP_ERROR_CHECK(ledc_channel_config(&light));
    esp_ldo_channel_handle_t power;
    const esp_ldo_channel_config_t power_cfg = { .chan_id = 3, .voltage_mv = 2500 };
    ESP_ERROR_CHECK(esp_ldo_acquire_channel(&power_cfg, &power));

    esp_lcd_dsi_bus_handle_t bus;
    esp_lcd_panel_io_handle_t io;
    esp_lcd_dsi_bus_config_t bus_cfg = EK79007_PANEL_BUS_DSI_2CH_CONFIG();
    bus_cfg.lane_bit_rate_mbps = 1000;
    ESP_ERROR_CHECK(esp_lcd_new_dsi_bus(&bus_cfg, &bus));
    const esp_lcd_dbi_io_config_t io_cfg = EK79007_PANEL_IO_DBI_CONFIG();
    ESP_ERROR_CHECK(esp_lcd_new_panel_io_dbi(bus, &io_cfg, &io));
    esp_lcd_dpi_panel_config_t dpi = EK79007_1024_600_PANEL_60HZ_CONFIG(LCD_COLOR_PIXEL_FORMAT_RGB565);
    dpi.num_fbs = 2;
    dpi.flags.use_dma2d = false;
    const ek79007_vendor_config_t vendor = {
        .mipi_config = { .dsi_bus = bus, .dpi_config = &dpi, .lane_num = 2 },
    };
    const esp_lcd_panel_dev_config_t screen = {
        .reset_gpio_num = 33, .bits_per_pixel = 16,
        .rgb_ele_order = LCD_RGB_ELEMENT_ORDER_RGB, .vendor_config = (void *)&vendor,
    };
    ESP_ERROR_CHECK(esp_lcd_new_panel_ek79007(io, &screen, &panel));
    ESP_ERROR_CHECK(esp_lcd_panel_reset(panel));
    ESP_ERROR_CHECK(esp_lcd_panel_init(panel));
    ESP_ERROR_CHECK(esp_lcd_dpi_panel_get_frame_buffer(panel, 2, (void **)&fb[0], (void **)&fb[1]));
    scanout = xSemaphoreCreateBinary();
    assert(scanout);
    const esp_lcd_dpi_panel_event_callbacks_t callbacks = { .on_frame_buf_complete = frame_complete };
    ESP_ERROR_CHECK(esp_lcd_dpi_panel_register_event_callbacks(panel, &callbacks, NULL));

    const jpeg_decode_engine_cfg_t jpeg = { .timeout_ms = 100 };
    ESP_ERROR_CHECK(jpeg_new_decoder_engine(&jpeg, &decoder));
    jpeg_decode_memory_alloc_cfg_t mem = { .buffer_direction = JPEG_DEC_ALLOC_INPUT_BUFFER };
    size_t input_size;
    input = jpeg_alloc_decoder_mem(MAX_PACKET + 128, &mem, &input_size);
    mem.buffer_direction = JPEG_DEC_ALLOC_OUTPUT_BUFFER;
    // 4:2:0 JPEG hardware output is padded to 608 rows; only 600 are displayed.
    pixels = jpeg_alloc_decoder_mem(WIDTH * 608 * 2, &mem, &output_size);
    inflater = heap_caps_malloc(sizeof(*inflater), MALLOC_CAP_INTERNAL | MALLOC_CAP_8BIT);
    ESP_ERROR_CHECK(input && pixels && inflater ? ESP_OK : ESP_ERR_NO_MEM);
    return input;
}

// DPI takes the selected framebuffer on the next DMA completion. Do not write
// to the retiring buffer until the hardware has actually switched away from it.
static int present(void)
{
    if (esp_lcd_panel_draw_bitmap(panel, 0, 0, WIDTH, HEIGHT, fb[front ^ 1]) != ESP_OK) return 7;
    xSemaphoreTake(scanout, 0);
    if (!xSemaphoreTake(scanout, pdMS_TO_TICKS(100))) {
        // A stopped controller has no safe back buffer. Restart before re-use.
        esp_restart();
    }
    front ^= 1;
    return 0;
}

uint32_t display_crc(void)
{
    return esp_rom_crc32_le(0, (uint8_t *)fb[front], MAX_PACKET);
}

static size_t inflate_packet(size_t n, void *dest, size_t capacity)
{
    size_t used = n, out = capacity;
    tinfl_init(inflater);
    tinfl_status rc = tinfl_decompress(inflater, input, &used, dest, dest, &out,
        TINFL_FLAG_PARSE_ZLIB_HEADER | TINFL_FLAG_USING_NON_WRAPPING_OUTPUT_BUF);
    return rc == TINFL_STATUS_DONE && used == n ? out : 0;
}

// A lossless frame references the last two accepted images. Each of the 600
// rows is unchanged in the back buffer, an exact copy from a front row (e.g.
// scrolling), or a 64-bit mask followed by literal 16-pixel RGB565 spans.
static bool reconstruct(size_t size)
{
    const uint8_t *p = (const uint8_t *)pixels;
    const uint8_t *end = p + size;
    uint32_t base;
    if (size < 4 + 2 * HEIGHT || !last_seq) return false;
    memcpy(&base, p, 4);
    if (base != last_seq) return false;
    p += 4;
    for (unsigned y = 0; y < HEIGHT; y++) {
        uint16_t op;
        if (end - p < 2) return false;
        memcpy(&op, p, 2);
        p += 2;
        uint16_t *dst = fb[front ^ 1] + y * WIDTH;
        if (op == 0) {
            if (!older_valid) return false;
        } else if (op <= HEIGHT) {
            memcpy(dst, fb[front] + (op - 1) * WIDTH, 2 * WIDTH);
        } else if (op == UINT16_MAX && end - p >= 8) {
            uint64_t mask;
            memcpy(&mask, p, 8);
            p += 8;
            if (!older_valid && mask != UINT64_MAX) return false;
            while (mask) {
                unsigned bit = __builtin_ctzll(mask);
                unsigned count = mask == UINT64_MAX ? 64 : __builtin_ctzll(~(mask >> bit));
                if (end - p < count * 32) return false;
                memcpy(dst + bit * 16, p, count * 32);
                p += count * 32;
                if (bit + count == 64) break;
                mask &= UINT64_MAX << (bit + count);
            }
        } else return false;
    }
    return p == end;
}

static int native_frame(const packet_t *frame)
{
    if (frame->x || frame->y || frame->w != WIDTH || frame->h != HEIGHT || !frame->seq) return 2;
    if (frame->seq == last_seq && frame->crc == last_crc) return 0; // ACK retry
    int error = 0;
    if (frame->type == KEY_RAW) {
        if (frame->size != MAX_PACKET) return 2;
        memcpy(fb[front ^ 1], input, MAX_PACKET);
    } else if (frame->type == KEY_ZLIB) {
        if (inflate_packet(frame->size, fb[front ^ 1], MAX_PACKET) != MAX_PACKET) error = 5;
    } else {
        size_t used = inflate_packet(frame->size, pixels, output_size);
        if (!reconstruct(used)) error = 11;
    }
    if (!error) error = present();
    // An invalid delta might have touched the back buffer. Keep showing the
    // old frame and require a new key frame before using that buffer again.
    older_valid = !error && frame->type == DELTA;
    last_seq = error ? 0 : frame->seq;
    last_crc = frame->crc;
    return error;
}

int display_draw(const packet_t *frame)
{
    if (frame->type >= KEY_ZLIB && frame->type <= DELTA) return native_frame(frame);
    // Legacy diagnostics and v1 hosts use patch packets.
    last_seq = 0;
    unsigned w = frame->w, h = frame->h;
    if (!w || !h || frame->x + w > WIDTH || frame->y + h > HEIGHT) return 2;
    if (frame->type == JPEG) {
        if ((w & 15) || frame->size < 64 || input[0] != 0xff || input[1] != 0xd8) return 3;
        jpeg_decode_picture_info_t info;
        if (jpeg_decoder_get_info(input, frame->size, &info) != ESP_OK ||
            info.width < 64 || info.height < 32 || (info.width & 15) ||
            info.width > w || info.height > h) return 3;
        if (info.width != w || info.height != h) return 3;
        const jpeg_decode_cfg_t cfg = {
            .output_format = JPEG_DECODE_OUT_FORMAT_RGB565,
            .rgb_order = JPEG_DEC_RGB_ELEMENT_ORDER_BGR,
        };
        uint32_t written = 0;
        if (jpeg_decoder_process(decoder, &cfg, input, frame->size, (uint8_t *)pixels,
                                 output_size, &written) != ESP_OK ||
            written < 2 * info.width * info.height) return 4;
    } else if (frame->type == ZLIB565) {
        size_t in = frame->size, out = 2 * w * h;
        tinfl_init(inflater);
        tinfl_status rc = tinfl_decompress(inflater, input, &in, (uint8_t *)pixels,
            (uint8_t *)pixels, &out, TINFL_FLAG_PARSE_ZLIB_HEADER | TINFL_FLAG_USING_NON_WRAPPING_OUTPUT_BUF);
        if (rc != TINFL_STATUS_DONE || out != 2 * w * h) return 5;
    } else {
        return 6;
    }
    return esp_lcd_panel_draw_bitmap(panel, frame->x, frame->y, frame->x + w,
                                     frame->y + h, pixels) == ESP_OK ? 0 : 7;
}

static void fill(int x, int y, int w, int h, uint16_t color)
{
    for (int j = y; j < y+h; ++j)
        for (int i = x; i < x+w; ++i) pixels[j * WIDTH + i] = color;
}

// A small built-in pixel alphabet keeps the ready screen independent of flash storage.
static const char alphabet[] = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-";
static const uint8_t glyphs[][5] = {
    {0}, {62,81,73,69,62},{0,66,127,64,0},{66,97,81,73,70},{33,65,69,75,49},
    {24,20,18,127,16},{39,69,69,69,57},{60,74,73,73,48},{1,113,9,5,3},
    {54,73,73,73,54},{6,73,73,41,30},{126,9,9,9,126},{127,73,73,73,54},
    {62,65,65,65,34},{127,65,65,34,28},{127,73,73,73,65},{127,9,9,9,1},
    {62,65,73,73,122},{127,8,8,8,127},{0,65,127,65,0},{32,64,65,63,1},
    {127,8,20,34,65},{127,64,64,64,64},{127,2,12,2,127},{127,4,8,16,127},
    {62,65,65,65,62},{127,9,9,9,6},{62,65,81,33,94},{127,9,25,41,70},
    {70,73,73,73,49},{1,1,127,1,1},{63,64,64,64,63},{31,32,64,32,31},
    {63,64,56,64,63},{99,20,8,20,99},{7,8,112,8,7},{97,81,73,69,67},{8,8,8,8,8}
};

static void label(int y, int scale, uint16_t color, const char *text)
{
    int x = (WIDTH - ((int)strlen(text)*6-1)*scale)/2;
    for (; *text; text++, x += 6*scale) {
        const char *at = strchr(alphabet, *text);
        if (!at) continue;
        for (int i = 0; i < 5; i++)
            for (int j = 0; j < 7; j++)
                if (glyphs[at-alphabet][i] & (1 << j))
                    fill(x+i*scale, y+j*scale, scale, scale, color);
    }
}

void display_idle(bool touch_ok)
{
    last_seq = 0;
    const uint16_t bg = 0x08c4, accent = 0x4f78;
    fill(0, 0, WIDTH, HEIGHT, bg);
    fill(448, 142, 128, 80, accent);
    fill(454, 148, 116, 68, bg);
    fill(503, 222, 18, 12, accent);
    fill(479, 234, 66, 5, accent);
    label(278, 7, 0xffff, "P4 DISPLAY");
    label(360, 3, 0x9d58, "WAITING FOR WINDOWS");
    label(526, 2, touch_ok ? accent : 0xfc40,
          touch_ok ? "USB-C    1024 X 600    TOUCH READY" : "USB-C    1024 X 600    TOUCH ERROR");
    memcpy(fb[front ^ 1], pixels, MAX_PACKET);
    ESP_ERROR_CHECK(present());
    display_brightness(32);
}
