; Z180 Studio - runtime for z88dk classic C programs started from the
; Small Computer Monitor (SCM). SCM API via RST 30h: function number in C,
; AF BC DE HL changed, IX IY kept.
;
; SDCC calling convention used by the build: arguments on the stack right to
; left, char = 1 byte, __z88dk_fastcall argument in L / HL, result in L / HL.

        SECTION code_clib

; ---- console hooks of the classic library --------------------------------------

        PUBLIC  fputc_cons_native
        PUBLIC  _fputc_cons_native
        PUBLIC  fgetc_cons
        PUBLIC  _fgetc_cons
        PUBLIC  getk
        PUBLIC  _getk

; fputc_cons_native(char c) - '\n' is sent as CR LF
fputc_cons_native:
_fputc_cons_native:
        ld      hl,2
        add     hl,sp
        ld      a,(hl)
        cp      10
        jr      nz,putc
        ld      a,13
        ld      c,2
        rst     30h
        ld      a,10
putc:   ld      c,2
        rst     30h
        ret

; int fgetc_cons(void) - waits for a key; CR is returned as '\n'
fgetc_cons:
_fgetc_cons:
IF __AZ80__
        call    _scm_getc
        ld      a,l
ELSE
        ld      c,1
        rst     30h
ENDIF
        cp      13
        jr      nz,got
        ld      a,10
got:    ld      l,a
        ld      h,0
        ret

; int getk(void) - key or 0 if none is waiting
getk:
_getk:
IF __AZ80__
        call    _scm_kbhit
        ld      a,l
        or      a
ELSE
        ld      c,3
        rst     30h
ENDIF
        ld      hl,0
        ret     z
        jr      fgetc_cons

; ---- scm.h ---------------------------------------------------------------------

        PUBLIC  _scm_delay
        PUBLIC  _scm_putc
        PUBLIC  _scm_put_raw
        PUBLIC  _scm_getc
        PUBLIC  _scm_kbhit
        PUBLIC  _scm_set_baud
        PUBLIC  _scm_putc_dev
        PUBLIC  _z180_in
        PUBLIC  _z180_out

; void scm_delay(uint16_t ms) __z88dk_fastcall
_scm_delay:
        ex      de,hl
        ld      c,0x0A
        rst     30h
        ret

; void scm_putc(char c) __z88dk_fastcall
_scm_putc:
        ld      a,l
        ld      c,2
        rst     30h
        ret

; void scm_put_raw(uint8_t b) __z88dk_fastcall - any byte to the console. SCM's API 02h makes a new
; line (CR LF) of 05h: that byte goes to the console's output device (API 27h) with API 11h.
_scm_put_raw:
        ld      a,l
        ld      c,2
        cp      5
        jr      z,raw5
        rst     30h
        ret
raw5:   ld      c,0x27
        rst     30h             ; E = output device
        ld      b,5
        jp      putdev

IF __AZ80__
; aZ80: the 6850 ACIA (status 80h, data 81h) holds one byte and SCM polls it without a handshake. At
; 57600 baud the next byte follows 174 us (1280 clocks) later: an answer of the VDP card (ESC[..R) or
; a cursor key (ESC [ A) overruns while a C program still handles the byte before. scm_kbhit therefore
; takes in a whole burst - after each byte it waits about 2 ms for the next - and scm_getc reads it from
; the buffer.

        DEFC    RXSIZE = 32

; uint8_t scm_kbhit(void)
_scm_kbhit:
        ld      a,(rx_i)
        ld      hl,rx_n
        cp      (hl)
        jr      nz,rxyes        ; bytes left in the buffer
        in      a,(0x80)
        rrca
        ld      l,0
        ret     nc              ; nothing has arrived
        ld      hl,rxbuf
        ld      c,0
rxbyte: in      a,(0x81)
        ld      (hl),a
        inc     hl
        inc     c
        ld      a,c
        cp      RXSIZE
        jr      z,rxend
        ld      de,150          ; 150 x 48 clocks at 3.6864 MHz: about 2 ms
rxwait: in      a,(0x80)
        rrca
        jr      c,rxbyte
        dec     de
        ld      a,d
        or      e
        jr      nz,rxwait
rxend:  ld      a,c
        ld      (rx_n),a
        xor     a
        ld      (rx_i),a
rxyes:  ld      l,1
        ret

; char scm_getc(void) - waits for a byte
_scm_getc:
        call    _scm_kbhit
        ld      a,l
        or      a
        jr      z,_scm_getc
        ld      a,(rx_i)
        ld      e,a
        inc     a
        ld      (rx_i),a
        ld      d,0
        ld      hl,rxbuf
        add     hl,de
        ld      l,(hl)
        ret

rx_n:   defb    0               ; bytes in the buffer
rx_i:   defb    0               ; next one to read
rxbuf:  defs    RXSIZE
ELSE
; char scm_getc(void)
_scm_getc:
        ld      c,1
        rst     30h
        ld      l,a
        ret

; uint8_t scm_kbhit(void)
_scm_kbhit:
        ld      c,3
        rst     30h
        ld      l,0
        ret     z
        inc     l
        ret
ENDIF

; void scm_set_baud(uint8_t device, uint8_t rate)
_scm_set_baud:
        ld      hl,2
        add     hl,sp
        ld      a,(hl)          ; device
        inc     hl
        ld      e,(hl)          ; rate code
        ld      c,0x21
        rst     30h
        ret

; void scm_putc_dev(uint8_t device, char c) - waits while the device is busy
_scm_putc_dev:
        ld      hl,2
        add     hl,sp
        ld      e,(hl)          ; device
        inc     hl
        ld      b,(hl)          ; character
putdev: ld      a,b
        push    bc
        push    de
        ld      c,0x11
        rst     30h
        pop     de
        pop     bc
        jr      z,putdev
        ret

; uint8_t z180_in(uint8_t reg) __z88dk_fastcall - internal register at C0h + reg
_z180_in:
        ld      a,l
        add     a,0xC0
        ld      c,a
        ld      b,0
        in      l,(c)
        ret

; void z180_out(uint8_t reg, uint8_t value)
_z180_out:
        ld      hl,2
        add     hl,sp
        ld      a,(hl)          ; reg
        add     a,0xC0
        ld      c,a
        ld      b,0
        inc     hl
        ld      a,(hl)          ; value
        out     (c),a
        ret
