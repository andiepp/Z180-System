/* Z180 Studio example for the aZ80: running light on the LEDs of the Digital I/O card
   (port 00h); a pressed button stops the light and shows the buttons.
   Started from SCM with  g 8000 ; any key ends it. */
#include <stdio.h>
#include "scm.h"

int main(void)
{
    uint8_t pattern = 1;
    uint8_t buttons;

    printf("Running light on the DIO LEDs - press a key to stop\n");
    while (!scm_kbhit()) {
        buttons = BUTTONS;
        if (buttons) {
            LEDS = buttons;
        } else {
            LEDS = pattern;
            pattern = (pattern << 1) | (pattern >> 7);
        }
        scm_delay(40);              /* 80 ms on the aZ80 (SCM delays count double, see scm.h) */
    }
    scm_getc();
    LEDS = 0;
    printf("Stopped\n");
    return 0;
}
