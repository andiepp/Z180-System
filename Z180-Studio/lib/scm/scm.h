/*
 * Z180 Studio - C runtime for programs started from the Small Computer Monitor (SCM)
 * on the SC126 Z180 system or the aZ80 Z80 system.
 *
 * Build: z88dk classic library, SDCC compiler, plain Z80 code, loaded at 8000h,
 * returns to SCM when main() returns. printf/getchar use the SCM console.
 */
#ifndef SCM_H
#define SCM_H

#include <stdint.h>

/* ---- SCM API (RST 30h) ---------------------------------------------------- */

/* Waits ms milliseconds (SCM API 0Ah). Exact on the SC126 (18.432 MHz). On the aZ80 the
   SCM 1.0 R1 ROM counts for 7.3728 MHz (RC2014) while the CPU runs at 3.6864 MHz: the delay
   is twice as long (measured: 500 -> 998 ms), so pass half the time there. */
extern void scm_delay(uint16_t ms) __z88dk_fastcall;

/* Console character output / input (SCM API 02h / 01h) and input status (03h). */
extern void scm_putc(char c) __z88dk_fastcall;
extern char scm_getc(void);
extern uint8_t scm_kbhit(void);

/* Any byte to the console, for binary data: scm_putc(5) is SCM's new line (CR LF). */
extern void scm_put_raw(uint8_t b) __z88dk_fastcall;

/* Sets the baud rate of a serial device (SCM API 21h): device 1 = A, 2 = B;
   rate code: 1 = 230400, 2 = 115200, 3 = 57600, ... (see the SCM user guide). */
extern void scm_set_baud(uint8_t device, uint8_t rate);

/* Character to a given device (SCM API 11h). */
extern void scm_putc_dev(uint8_t device, char c);

/* ---- I/O ports ------------------------------------------------------------ */

/* External ports: read/write with IN/OUT. Example:  LEDS = 0x55;
   Z180 Studio defines __AZ80__ or __SC126__ for the selected system. */
#ifdef __AZ80__

#define SCM_SYSTEM "aZ80 (Z80)"    /* name of the system, e.g. for printf       */

__sfr __at 0x00 LEDS;          /* aZ80 Digital I/O card: 8 LEDs (write)      */
__sfr __at 0x00 BUTTONS;       /* aZ80 Digital I/O card: buttons/joystick    */
                               /* (read, 1 = pressed)                        */

#else

#define SCM_SYSTEM "Z180"

__sfr __at 0x0D LEDS;          /* SC126 diagnostic LEDs                     */
__sfr __at 0x68 PIO_A_DATA;    /* SC717 Z80 PIO                             */
__sfr __at 0x69 PIO_B_DATA;
__sfr __at 0x6A PIO_A_CTRL;
__sfr __at 0x6B PIO_B_CTRL;
__sfr __at 0x88 CTC_0;         /* SC718 Z80 CTC (clock = 18.432 MHz)        */
__sfr __at 0x89 CTC_1;
__sfr __at 0x8A CTC_2;
__sfr __at 0x8B CTC_3;

/* Z180 internal registers (base C0h under SCM) need A15..A8 = 0. */
#define Z180_BASE 0xC0
extern uint8_t z180_in(uint8_t reg) __z88dk_fastcall;   /* reg = offset 00h..3Fh */
extern void z180_out(uint8_t reg, uint8_t value);

#endif

#endif
