/* Z180 Studio example: running light on the SC126 LEDs and on PIO port A,
   ASCI0 control register read from C. Started from SCM with  g 8000 */
#include <stdio.h>
#include "scm.h"

static void show(uint8_t pattern)
{
    LEDS = pattern;
    PIO_A_DATA = pattern;
    scm_delay(50);
}

int main(void)
{
    uint8_t bit;
    uint8_t round;

    PIO_A_CTRL = 0x0F;              /* port A: mode 0 (output) */
    printf("CNTLA0 = %02X\n", z180_in(0x00));

    for (round = 0; round < 2; round++) {
        for (bit = 1; bit != 0; bit <<= 1)
            show(bit);
    }
    LEDS = 0;
    return 0;
}
