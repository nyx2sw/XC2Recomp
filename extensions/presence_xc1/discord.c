/* SPDX-License-Identifier: GPL-3.0-or-later
   Adapted from ScarletNX / XC2 Rich Presence 2.0, Copyright 2026 the ScarletNX contributors.
   One low priority worker owns this channel. No network, credentials or game thread IO. */
#if defined(__linux__) && !defined(_GNU_SOURCE)
#define _GNU_SOURCE
#endif
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include "../presence/presence_platform.h"
#include <stdio.h>
#include <string.h>
#include "discord.h"

enum { HANDSHAKE, FRAME, CLOSE_FRAME, PING, PONG };
enum { MAX_BODY = 16384, GAP = 4100 };
static DiscordSocket pipe_handle = DISCORD_INVALID;
static uint64_t retry, deadline, last_send;
static unsigned nonce;
static int ready, compatible;
static char last[1024];

void discord_disconnect(void) {
    if (pipe_handle != DISCORD_INVALID) platform_disconnect(pipe_handle);
    pipe_handle = DISCORD_INVALID;
    last[0] = '\0';
    ready = 0;
    deadline = 0;
    retry = platform_ticks() + 15000;
}

static int send_frame(unsigned op, const char *body, size_t n) {
    char data[MAX_BODY+8];
    if (n > MAX_BODY) return 0;
    unsigned head[] = { op, (unsigned)n };
    memcpy(data, head, sizeof head);
    memcpy(data + 8, body, n);
    return platform_write(pipe_handle, data, (unsigned)(n+8));
}

static int connect_discord(const char *id) {
    char buf[100];
    pipe_handle = platform_connect();
    if (pipe_handle == DISCORD_INVALID) return 0;
    int n = snprintf(buf, sizeof buf, "{\"v\":1,\"client_id\":\"%s\"}", id);
    deadline = platform_ticks()+10000;
    return n>0 && (size_t)n<sizeof buf && send_frame(HANDSHAKE,buf,(size_t)n);
}

static int drain(void (*log)(const char *)) {
    for (int i=0; i<12; ++i) {
        unsigned head[2];
        char buf[MAX_BODY+1];
        int waiting = platform_waiting(pipe_handle);
        if (waiting<0) return 0;
        if (!waiting) break;
        if (!platform_read(pipe_handle,head,8)) return 0;
        unsigned op=head[0], n=head[1];
        if (n>MAX_BODY || (n && !platform_read(pipe_handle,buf,n))) return 0;
        buf[n]=0;
        if (op==PING) {
            if (!send_frame(PONG,buf,n)) return 0;
            continue;
        }
        if (op==PONG) continue;
        if (op!=FRAME) return 0;
        if (!ready) {
            if (!strstr(buf,"\"READY\"")) return 0;
            ready=1;
            deadline=0;
            log("Marine: Discord ready");
        } else if (strstr(buf,"\"SET_ACTIVITY\"")) {
            deadline=0;
            if (strstr(buf,"\"ERROR\"")) {
                if (compatible) {
                    log("Marine: Discord rejected the activity, retry later");
                    return 0;
                }
                compatible=1;
                last[0]=0;
                log("Marine: retry with the campaign in details only");
            } else log("Marine: activity acknowledged");
        }
    }
    return !deadline || platform_ticks()<deadline;
}

void discord_update(const char *id, MarineGame game, MarineMode mode, int64_t start,
                    void (*log)(const char *)) {
    if (pipe_handle==DISCORD_INVALID) {
        if (platform_ticks()<retry) return;
        if (!connect_discord(id)) discord_disconnect();
        return;
    }
    if (!drain(log)) {
        discord_disconnect();
        return;
    }
    if (!ready || deadline || (last_send && platform_ticks()-last_send<GAP)) return;
    char card[sizeof last], frame[1280];
    if (!marine_activity(card,sizeof card,game,mode,start,!compatible) || !strcmp(card,last)) return;
    int n=snprintf(frame,sizeof frame,"{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":%lu,"
                   "\"activity\":%s},\"nonce\":\"%u\"}",platform_pid(),card,++nonce);
    if (n<=0 || (size_t)n>=sizeof frame || !send_frame(FRAME,frame,(size_t)n)) {
        discord_disconnect();
        return;
    }
    strcpy(last,card);
    last_send=platform_ticks();
    deadline=last_send+12000;
}
