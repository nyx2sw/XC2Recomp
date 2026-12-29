/* SPDX-License-Identifier: GPL-3.0-or-later */
#include "marine.h"
#include <stdio.h>
#include "artwork.h"

static const MarineCard cards[MARINE_GAMES][MARINE_MODES] = {
    [XC1] = {
        {"Xenoblade Chronicles: Definitive Edition", "História principal", ART_XC1, "Xenoblade Chronicles: Definitive Edition"},
        {"Xenoblade Chronicles: Future Connected", "Futuro Conectado · História extra", ART_FC, "Future Connected"}
    },
    [XC2] = {
        {"Xenoblade Chronicles 2", "História principal", ART_XC2, "Xenoblade Chronicles 2"},
        {"Xenoblade Chronicles 2: Torna – The Golden Country", "DLC · Torna – The Golden Country", ART_TORNA, "Torna – The Golden Country"}
    },
    [XC3] = {
        {"Xenoblade Chronicles 3", "História principal", ART_XC3, "Xenoblade Chronicles 3"},
        {"Xenoblade Chronicles 3: Future Redeemed", "DLC · Futuro Redimido", ART_FR, "Future Redeemed · Futuro Redimido"}
    }
};

const MarineCard *marine_card(MarineGame game, MarineMode mode) {
    return (unsigned)game < MARINE_GAMES && (unsigned)mode < MARINE_MODES ? &cards[game][mode] : NULL;
}

int marine_activity(char *out, size_t size, MarineGame game, MarineMode mode,
                    int64_t start, int custom_name) {
    const MarineCard *c = marine_card(game, mode);
    const MarineCard *base = marine_card(game, BASE);
    if (!c || !out || size == 0 || start <= 0) return 0;
    /* Closed catalog. No user-controlled text, account data, save contents
       or paths can become part of the JSON. Older clients can reject name. */
    int n = snprintf(out, size,
        "{\"type\":0,%s%s%s\"details\":\"%s · %s\","
        "\"timestamps\":{\"start\":%lld},\"assets\":{\"large_image\":\"%s\","
        "\"large_text\":\"%s\"}}",
        custom_name ? "\"name\":\"" : "", custom_name ? c->name : "", custom_name ? "\"," : "",
        base->name, c->details, (long long)start, c->art, c->tooltip);
    return n > 0 && (size_t)n < size;
}
