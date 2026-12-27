/* SPDX-License-Identifier: GPL-3.0-or-later */
#ifndef MARINE_DISCORD_H
#define MARINE_DISCORD_H
#include "marine.h"
void discord_update(const char *client_id, MarineGame game, MarineMode mode, int64_t start,
                    void (*log)(const char *));
void discord_disconnect(void);
#endif
