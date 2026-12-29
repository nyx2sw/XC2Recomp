/* SPDX-License-Identifier: GPL-3.0-or-later */
#include "marine.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>

int main(void) {
    char card[1024];
    assert(!marine_card(MARINE_GAMES,BASE));
    assert(!marine_card(XC1,MARINE_MODES));
    assert(!marine_activity(card,10,XC3,BASE,100,1));
    for (unsigned game=0; game<MARINE_GAMES; ++game) {
        const MarineCard *base=marine_card(game,BASE), *dlc=marine_card(game,EXPANSION);
        assert(strcmp(base->art,dlc->art) && strcmp(base->name,dlc->name));
        for (int compact=0;compact<2;compact++) {
            for (int i=0;i<3;i++) {
                assert(marine_activity(card,sizeof card,game,i%2,1700000000,!compact));
                puts(card);
            }
        }
    }
    return 0;
}
