#pragma once

#include <stdbool.h>
#include <stdint.h>

#define WIDTH 1024
#define HEIGHT 600
#define MAX_PACKET (WIDTH * HEIGHT * 2)
#define MAX_CONTACTS 5

enum { PING, JPEG, ZLIB565, BLANK, KEY_ZLIB = 5, KEY_RAW, DELTA };
typedef struct {
    uint32_t magic, seq;
    uint16_t x, y, w, h;
    uint32_t size, type, crc;
} packet_t;
_Static_assert(sizeof(packet_t) == 28, "protocol header alignment");

typedef struct {
    uint8_t id;
    uint16_t x, y;
} contact_t;

uint8_t *display_init(void);
int display_draw(const packet_t *frame);
uint32_t display_crc(void);
void display_idle(bool touch_ok);
void display_brightness(unsigned percent);
uint8_t touch_init(void);
int touch_poll(contact_t *points);
