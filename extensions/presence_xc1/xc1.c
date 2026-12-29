/* SPDX-License-Identifier: GPL-3.0-or-later
   Marine Rich Presence - Xenoblade 1, Definitive Edition 2.0.0 (Switch 2 Edition), for the ScarletNX extension ABI.
   One of the game's own objects always points at what is being played, from the first title on, and there one bit says
   which story it is. It is only read, twice and a half a second; nothing of the game's code is touched. */
#if defined(__linux__) && !defined(_GNU_SOURCE)
#define _GNU_SOURCE
#endif
#include "runtime/native_ui.h"
#include "marine.h"
#include "discord.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include "../presence/presence_platform.h"

#define PLAY 0x08c2e8f0ull /* the pointer to that object, in the program's data */
#define LIMIT 0x2000000000ull

static const SnxNativeUiHost *host;
static char client_id[32];
static int64_t session_start; /* when this run began */

static int read_local(u64 at, void *out, size_t bytes) {
    return at >= 0x08000000 && bytes <= LIMIT && at <= LIMIT - bytes && platform_read_guest(host->memory + at, out, bytes);
}
static int verified(u64 pc, const u32 *expected, size_t bytes) {
    u32 check[16];
    return bytes <= sizeof check && pc >= host->code_lo && pc + bytes <= host->code_hi && read_local(pc, check, bytes) &&
           !memcmp(expected, check, bytes);
}
/* the accessor of the story's flags and the test the game itself makes of them */
static int supported(void) {
    static const u32 flags[] = {0xf9400008, 0xf9400108, 0xf9433d08, 0x91030100, 0xd65f03c0};
    static const u32 test[] = {0x39454008};
    return verified(0x863d960, flags, sizeof flags) &&
           verified(0x80efd54, test, sizeof test);
}
static int pointer(u64 at, u64 *value) {
    return !(at & 7) && read_local(at, value, sizeof *value) && *value >= 0x08000000 && *value < LIMIT - 0x1000 && !(*value & 7);
}
static int sample(void) {
    u64 play, w, manager, data;
    unsigned char f = 0;
    if (!read_local(PLAY, &play, sizeof play)) return -1;
    if (!play) return BASE; /* before the first title */
    if (!pointer(play + 8, &w) || !pointer(w, &manager) || !pointer(manager + 0x678, &data) || !read_local(data + 0xc0 + 0x150, &f, 1)) return -1;
    return f >> 3 & 1;
}
static void *worker(void *unused) {
    (void)unused;
    platform_low_priority();
    int active = -1, previous = -1;
    (void)session_start;
    for (;;) {
        int now = sample();
        if (now >= 0 && now == previous && now != active) {
            active = now;
            host->log(active ? "Marine: XC1 / Future Connected" : "Marine: XC1 / main");
        }
        previous = now;
#ifndef MARINE_OFFLINE
        if (active >= 0) discord_update(client_id, XC1, (MarineMode)active, session_start, host->log);
#endif
        platform_sleep(400);
    }
    return NULL;
}
PRESENCE_EXPORT const SnxNativeUiExtension *snx_native_ui_open(const SnxNativeUiHost *api) {
    static const SnxNativeUiExtension extension = {SNX_NATIVE_UI_ABI, sizeof extension, NULL};
    if (!api || api->abi != SNX_NATIVE_UI_ABI || api->size != sizeof *api || api->cpu_size != sizeof(CPU) || !api->memory ||
        !api->dispatch || !api->read_setting || !api->log)
        return NULL;
    char enabled[12] = "";
    api->read_setting("discord_presence", enabled, sizeof enabled);
    const char *profile = getenv("SNX_MARINE_TITLE");
    if (strcmp(enabled, "1") || !profile || strcmp(profile, "xc1")) return &extension;
    host = api;
    if (!supported()) {
        host->log("Marine: XC1 profile mismatch, disabled");
        return &extension;
    }
    host->read_setting("discord_client_id", client_id, sizeof client_id);
    if (!client_id[0]) strcpy(client_id, "1565188165587828832");
    if (strlen(client_id) > 20 || strspn(client_id, "0123456789") != strlen(client_id)) {
        host->log("Marine: invalid Discord application id, disabled");
        return &extension;
    }
    session_start = (int64_t)time(NULL);
    if (!platform_start_worker(worker))
        host->log("Marine: worker unavailable, disabled");
    else
        host->log("Marine: XC1 2.0.0 story reader ready");
    return &extension;
}
