#if defined(__linux__) && !defined(_GNU_SOURCE)
#define _GNU_SOURCE
#endif
/* SPDX-License-Identifier: GPL-3.0-or-later
   Marine Rich Presence - XC3 3.0.0 for the ScarletNX extension ABI.
   No IO, scanning or allocation in guest calls. Observe the context pointer
   passed to the native mode query, never change guest state or results. */
#include "runtime/native_ui.h"
#include "marine.h"
#include "discord.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include "../presence/presence_platform.h"

#define MODE_PC 0x08e92140u
#define CONTEXT_PC 0x08fb4220u
#define LIMIT 0x2000000000ull

static const SnxNativeUiHost *host;
static GuestFn original_mode, original_context;
static u64 mode_root, context;
static char client_id[32];
static int64_t session_start;

static void remember(u64 *dst, u64 value) {
    if (value && __atomic_load_n(dst, __ATOMIC_RELAXED) != value)
        __atomic_store_n(dst, value, __ATOMIC_RELEASE);
}
static void seen_mode(CPU *RESTRICT c, u64 pc) {
    remember(&mode_root, c->x[0]);
    original_mode(c, pc);
}
static void seen_context(CPU *RESTRICT c, u64 pc) {
    original_context(c, pc);
    remember(&context, c->x[0]);
}

static int read_local(u64 at, void *out, size_t bytes) {
    return at >= 0x08000000 && bytes <= LIMIT && at <= LIMIT - bytes &&
           platform_read_guest(host->memory + at, out, bytes);
}
static int verified(u64 pc, const u32 *expected, size_t bytes) {
    u32 check[16];
    return bytes <= sizeof check && pc >= host->code_lo && pc + bytes <= host->code_hi &&
           read_local(pc, check, bytes) && !memcmp(expected, check, bytes);
}
static int supported(void) {
    static const u32 mode[] = {0xd503237f,0xd10083ff,0xa9017bfd,0x910043fd,0xf90007e0,0x910023e0,
                               0x94048832,0xb940e808,0xa9417bfd,0x53186100,0x910083ff,0xd65f0fff};
    static const u32 get[] = {0xf9400008,0xf9400108,0xf9433d08,0x9102a100,0xd65f03c0};
    static const u32 title[] = {0x940a915a,0xb940e813,0x910063a0};
    static const u32 save[] = {0x7208011f,0x9a890141};
    return verified(MODE_PC, mode, sizeof mode) && verified(CONTEXT_PC, get, sizeof get) &&
           verified(0x8d0fcb8, title, sizeof title) && verified(0x8380c54, save, sizeof save);
}
static int pointer(u64 at, u64 *value) {
    return !(at & 7) && read_local(at, value, sizeof *value) &&
           *value >= 0x08000000 && *value < LIMIT - 0x1000 && !(*value & 7);
}
/* Native is_dlc4 is bit 24. The same field selects both title_dlc4
   and the bf3dlc save namespace. A mounted expansion alone is meaningless. */
static int sample(void) {
    u64 root = __atomic_load_n(&mode_root, __ATOMIC_ACQUIRE);
    u64 ctx = __atomic_load_n(&context, __ATOMIC_ACQUIRE);
    u64 manager, obj;
    if (root) {
        if (!pointer(root, &manager) || !pointer(manager + 0x678, &obj)) return -1;
        ctx = obj + 0xa8;
    }
    u32 flags = 0;
    if (!ctx || ctx >= LIMIT - 0xe8 || (ctx & 7) || !read_local(ctx + 0xe8, &flags, sizeof flags))
        return -1;
    return (flags >> 24) & 1u;
}
static void *worker(void *unused) {
    (void)unused;
    platform_low_priority();
    int active = -1, previous = -1;
    for (;;) {
        int now = sample();
        /* Only the base title starts without either accessor running.
           Two consecutive samples suppress intermediate loading states. */
        if (now < 0 && active < 0 && !__atomic_load_n(&mode_root, __ATOMIC_ACQUIRE) &&
            !__atomic_load_n(&context, __ATOMIC_ACQUIRE)) now = BASE;
        if (now >= 0 && now == previous && now != active) {
            active = now;
            host->log(active ? "Marine: XC3 / Future Redeemed" : "Marine: XC3 / main");
#ifdef MARINE_OFFLINE
            char record[1300];
            if (marine_activity(record, sizeof record, XC3, (MarineMode)active, session_start, 1))
                host->log(record);
#endif
        }
        previous = now;
#ifndef MARINE_OFFLINE
        if (active >= 0)
            discord_update(client_id, XC3, (MarineMode)active, session_start, host->log);
#endif
        platform_sleep(400);
    }
}

PRESENCE_EXPORT const SnxNativeUiExtension *snx_native_ui_open(const SnxNativeUiHost *api) {
    static const SnxNativeUiExtension extension = { SNX_NATIVE_UI_ABI, sizeof extension, NULL };
    if (!api || api->abi != SNX_NATIVE_UI_ABI || api->size != sizeof *api ||
        api->cpu_size != sizeof(CPU) || !api->memory || !api->dispatch || !api->read_setting || !api->log)
        return NULL;
    char enabled[12] = "";
    api->read_setting("discord_presence", enabled, sizeof enabled);
    const char *profile = getenv("SNX_MARINE_TITLE");
    if (strcmp(enabled, "1") || !profile || strcmp(profile, "xc3")) return &extension;
    host = api;
    if (!supported()) {
        host->log("Marine: XC3 profile mismatch, disabled");
        return &extension;
    }
    host->read_setting("discord_client_id", client_id, sizeof client_id);
    if (!client_id[0]) strcpy(client_id, "1565188165587828832");
    if (strlen(client_id) > 20 || strspn(client_id, "0123456789") != strlen(client_id)) {
        host->log("Marine: invalid Discord application id, disabled");
        return &extension;
    }
    GuestFn *mode = host->dispatch + (MODE_PC - host->code_lo) / 4;
    GuestFn *get = host->dispatch + (CONTEXT_PC - host->code_lo) / 4;
    original_mode = *mode;
    original_context = *get;
    if (!original_mode || !original_context) return &extension;
    session_start = (int64_t)time(NULL);
    *mode = seen_mode;
    *get = seen_context;
    if (!platform_start_worker(worker)) {
        *mode = original_mode;
        *get = original_context;
        host->log("Marine: worker unavailable, disabled");
    } else {
        host->log("Marine: XC3 3.0.0 campaign reader ready");
    }
    return &extension;
}
