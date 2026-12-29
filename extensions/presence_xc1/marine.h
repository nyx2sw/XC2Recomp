/* SPDX-License-Identifier: GPL-3.0-or-later */
#ifndef MARINE_PRESENCE_H
#define MARINE_PRESENCE_H
#include <stdint.h>
#include <stddef.h>

typedef enum { XC1, XC2, XC3, MARINE_GAMES } MarineGame;
typedef enum { BASE, EXPANSION, MARINE_MODES } MarineMode;
typedef struct {
    const char *name, *details, *art, *tooltip;
} MarineCard;

/* Non-game-specific code receives only verified campaign information. */
const MarineCard *marine_card(MarineGame game, MarineMode mode);
int marine_activity(char *out, size_t size, MarineGame game, MarineMode mode,
                    int64_t start, int custom_name);
#endif
