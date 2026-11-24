// ****************************************************************************
// ***                                                                      ***
// ***   ARDUINO ESP32:   Z 1 8 0   D I S P L A Y   2.0                      ***
// ***                                                                      ***
// ****************************************************************************
//
//  Author:   Dr. Andreas Eppinger
//  Version:  2.0 (2026-11-24) - Z180 Studio graphics frames; 1.0 (2024-08-04) ship demo
//  Target:   ESP32-2432S028R 2.8" Cheap Yellow Display (CYD), board "ESP32 Dev Module"
//  Libs:     TFT_eSPI with the CYD User_Setup (ILI9341_2_DRIVER, HSPI 12/13/14/15/2, BL 21)
//
//  Draws the graphics frames of Z180 programs (Z180 Studio lib/scm/gfx.h, gfx.inc):
//
//      08h  LEN  CMD  parameters...      LEN = 1 + parameter bytes; 16-bit little endian, RGB565
//
//  Input: HWSerial(1) RX 35 / TX 22 at 115200 (from the Z180's serial B or the WiFi bridge) and the
//  USB serial (115200, for tests from the PC). Text between frames is ignored.
//  The renderer matches Z180 Studio's Display card (Z180.Core GfxDisplay).
//
// ----------------------------------------------------------------------------
// LICENSE: GNU General Public License v2 or later, Copyright (C) 2024-2026 Andreas Eppinger
// ----------------------------------------------------------------------------

#include <SPI.h>
#include <TFT_eSPI.h>
#include "GfxFrames.h"

#define VERSION   "2.0"
#define PIN_RX1   35
#define PIN_TX1   22
#define BAUD      115200

HardwareSerial HWSerial(1);
TFT_eSPI tft = TFT_eSPI();
GfxFrames frames(tft);

void setup()
{
    Serial.begin(BAUD);
    HWSerial.begin(BAUD, SERIAL_8N1, PIN_RX1, PIN_TX1);
    tft.init();
    tft.setRotation(1);            // landscape 320 x 240
    tft.fillScreen(TFT_BLACK);
    tft.setTextFont(1);
    tft.setTextColor(TFT_DARKGREY, TFT_BLACK);
    tft.setTextSize(1);
    tft.setCursor(4, 228);
    tft.print("Z180 Display " VERSION " - waiting for frames");
    Serial.println("Z180 Display " VERSION);
}

void loop()
{
    while (HWSerial.available() > 0) frames.feed(0, (uint8_t)HWSerial.read());
    while (Serial.available() > 0) frames.feed(1, (uint8_t)Serial.read());
}
