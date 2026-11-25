; Z180 Studio - graphics on a 320 x 240 display for zmac assembler programs under SCM.
;
; Put  include gfx.inc  after your code. Set the parameters in the variables below, then call
; a routine. Frames: 08h LEN CMD parameters (16-bit little endian, colours RGB565).
; Device: 0 = SCM's current console (where Z180 Studio is connected: serial A over USB, serial B
; over WiFi, the simulator), 1 = serial A, 2 = serial B (WiFi bridge, CYD).
; All routines change AF BC DE HL.
;
;   GfxClear          gfx_c
;   GfxPixel          gfx_x0 gfx_y0 gfx_c
;   GfxLine           gfx_x0 gfx_y0 gfx_x1 gfx_y1 gfx_c
;   GfxRect           gfx_x0 gfx_y0 gfx_x1 (width) gfx_y1 (height) gfx_c
;   GfxFillRect       as GfxRect
;   GfxCircle         gfx_x0 gfx_y0 gfx_x1 (radius) gfx_c
;   GfxFillCircle     as GfxCircle
;   GfxTriangle       gfx_x0 .. gfx_y2 gfx_c
;   GfxFillTriangle   as GfxTriangle
;   GfxText           HL = zero-terminated text; gfx_x0 gfx_y0 gfx_c gfx_bg gfx_size
;                     (gfx_c = gfx_bg: transparent)
;   GfxMouse          A = 1: Z180 Studio sends the next click on its display as console input:
;                     GFX_CLICK, x as 3 hex digits, y as 2; A = 2: button mode, the state of two
;                     buttons as GFX_BUTTONS + 1 (A) + 2 (B); A = 0: off
;   GfxShow           the picture is complete, show it

GFX_BLACK   .EQU 0000h
GFX_WHITE   .EQU 0FFFFh
GFX_RED     .EQU 0F800h
GFX_GREEN   .EQU 07E0h
GFX_BLUE    .EQU 001Fh
GFX_YELLOW  .EQU 0FFE0h
GFX_CYAN    .EQU 07FFh
GFX_MAGENTA .EQU 0F81Fh
GFX_ORANGE  .EQU 0FD20h
GFX_GREY    .EQU 8410h
GFX_CLICK   .EQU 1Dh            ; console input: a click (GfxMouse)
GFX_BUTTONS .EQU 1Ch            ; console input: buttons held, + 1 A + 2 B (GfxMouse, A = 2)

gfx_dev:    .DB  0              ; output device: 0 = console, 1 = serial A, 2 = serial B
gfx_x0:     .DW  0
gfx_y0:     .DW  0
gfx_x1:     .DW  0
gfx_y1:     .DW  0
gfx_x2:     .DW  0
gfx_y2:     .DW  0
gfx_c:      .DW  GFX_WHITE      ; colour
gfx_bg:     .DW  GFX_BLACK      ; text background
gfx_size:   .DB  1              ; text size

gfx_ch:     .DB  0
gfx_dv:     .DB  0

; A -> device (SCM API 11h, repeated while the device is busy; the API changes BC DE HL)
GfxPut:     push bc
            push de
            push hl
            ld   (gfx_ch),a
            ld   a,(gfx_dev)
            or   a
            jr   nz,gfxput1
            ld   a,(gfx_ch)     ; device 0: SCM API 02h, current console (waits until sent)
            cp   05h            ; 05h is SCM's new line: straight to the console's device
            jr   z,gfxput3
            ld   c,02h
            rst  30h
            jr   gfxput2
gfxput1:    ld   a,(gfx_dev)
            ld   e,a
            ld   a,(gfx_ch)
            ld   c,11h
            rst  30h
            jr   z,gfxput1
gfxput2:
            pop  hl
            pop  de
            pop  bc
            ret
gfxput3:    ld   c,27h          ; E = the console's output device
            rst  30h
            ld   a,e
            ld   (gfx_dv),a
gfxput4:    ld   a,(gfx_dv)
            ld   e,a
            ld   a,05h
            ld   c,11h
            rst  30h
            jr   z,gfxput4
            jr   gfxput2

; header: A = command, B = parameter bytes
GfxHead:    push af
            ld   a,08h
            call GfxPut
            ld   a,b
            inc  a
            call GfxPut
            pop  af
            jp   GfxPut

; B words from (HL)
GfxWords:   ld   a,(hl)
            call GfxPut
            inc  hl
            ld   a,(hl)
            call GfxPut
            inc  hl
            djnz GfxWords
            ret

GfxColor:   ld   hl,gfx_c
            ld   b,1
            jr   GfxWords

GfxMouse:   push af
            ld   a,1Bh
            ld   b,1
            call GfxHead
            pop  af
            jp   GfxPut

GfxShow:    ld   a,1Ch
            ld   b,0
            jp   GfxHead

GfxClear:   ld   a,10h
            ld   b,2
            call GfxHead
            jr   GfxColor

GfxPixel:   ld   a,11h
            ld   b,6
            call GfxHead
            ld   hl,gfx_x0
            ld   b,2
            call GfxWords
            jr   GfxColor

GfxLine:    ld   a,12h
            jr   gfx4
GfxRect:    ld   a,13h
            jr   gfx4
GfxFillRect: ld  a,14h
gfx4:       ld   b,10
            call GfxHead
            ld   hl,gfx_x0
            ld   b,4
            call GfxWords
            jr   GfxColor

GfxCircle:  ld   a,15h
            jr   gfx3
GfxFillCircle: ld a,16h
gfx3:       ld   b,8
            call GfxHead
            ld   hl,gfx_x0
            ld   b,3
            call GfxWords
            jr   GfxColor

GfxTriangle: ld  a,17h
            jr   gfx6
GfxFillTriangle: ld a,18h
gfx6:       ld   b,14
            call GfxHead
            ld   hl,gfx_x0
            ld   b,6
            call GfxWords
            jr   GfxColor

GfxText:    push hl
            ld   b,0            ; length of the text
gfxlen1:       ld   a,(hl)
            or   a
            jr   z,gfxgo1
            inc  hl
            inc  b
            jr   gfxlen1
gfxgo1:        ld   a,b
            add  a,9
            ld   b,a
            ld   a,19h
            call GfxHead
            ld   hl,gfx_x0
            ld   b,2
            call GfxWords
            ld   hl,gfx_c
            ld   b,2
            call GfxWords       ; fg, bg
            ld   a,(gfx_size)
            call GfxPut
            pop  hl
gfxchr1:     ld   a,(hl)
            or   a
            ret  z
            call GfxPut
            inc  hl
            jr   gfxchr1
