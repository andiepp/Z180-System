// ****************************************************************************
// ***                                                                      ***
// ***   ESP32-C3:   Z 1 8 0   W I F I   B R I D G E   1.2                   ***
// ***                                                                      ***
// ****************************************************************************
//
//  Author:   Dr. Andreas Eppinger
//  Version:  1.2 (2026-11-25) - bridge on serial A (SCM's console after a reset): one transistor
//            1.1 (2026-11-25) - reset over WiFi (two transistors, see below)
//            1.0 (2026-11-24) - replaces SerialToWiFiHHB (2025, UDP to the HHB access point)
//  Target:   ESP32-C3 Super Mini (XIAO-style), board "ESP32C3 Dev Module", USB CDC on boot
//
//  Connects a serial port of the SC126 to the home WiFi. Serial A is the better place: SCM starts
//  with its console there after every reset. On serial B SCM must be moved with CONSOLE 2.
//    - TCP port 2323: one client (Z180 Studio) - bytes pass unchanged to and from the serial port
//    - mDNS name z180.local
//    - serial port: HWSerial(1) RX GPIO 9, TX GPIO 10, 115200 8N1 (as SerialToWiFiHHB)
//    - USB serial 115200: status ("?"), pin check ("p"), the IP address after connecting
//    - TCP port 2324: control, one command line -> one answer line:
//        ?        Z180 WiFi bridge 1.2 reset=0|1     (1 = the reset wiring passed TEST)
//        RESET    OK A: reset, SCM's banner and prompt seen here (they also go to the TCP client)
//                 OK B: no banner here, CONSOLE 2 typed on serial A, SCM's prompt seen here
//                 ERR text
//        TEST     RESET; on serial B twice (the second one proves the reset line); OK is remembered
//        UNWIRED  forget it (reset=0)
//  Wiring of the reset (transistors: NPN such as BC547, emitter to GND, 10k base to GND):
//    GPIO 3 -- 10k -- base, collector to P8 /RESET
//    only for a bridge on serial B, to type CONSOLE 2 on serial A:
//    GPIO 4 -- 4k7 -- base, collector to RXA (RCBus pin RX); the UART output is inverted
// Graphics frames of programs on device 2 reach Z180 Studio the same way.
//
//  WiFi: secrets.h (copy secrets.example.h, never commit it): the regular network, the AUX one
//  when the regular one does not connect within 12 s (alternating until one works).
//
// ----------------------------------------------------------------------------
// LICENSE: GNU General Public License v2 or later, Copyright (C) 2025-2026 Andreas Eppinger
// ----------------------------------------------------------------------------

#include <WiFi.h>
#include <ESPmDNS.h>
#include <Preferences.h>
#include "driver/gpio.h"

#if __has_include("secrets.h")
#include "secrets.h"
#else
#error "Copy secrets.example.h to secrets.h and enter the WiFi name and password"
#endif

#define VERSION     "1.2"
#define HOSTNAME    "z180"
#define TCP_PORT    2323
#define CTL_PORT    2324
#define PIN_RX      9
#define PIN_TX      10
#define PIN_RESET   3       // high = transistor pulls /RESET low
#define PIN_TXA     4       // inverted UART: idle low = transistor off
#define BAUD        115200

HardwareSerial SerialB(1);
WiFiServer server(TCP_PORT);
WiFiClient client;

// control port (reset)
WiFiServer ctlServer(CTL_PORT);
WiFiClient ctl;
static String ctlLine;
static uint32_t ctlStart = 0;
static Preferences prefs;
static bool wired = false;          // the reset wiring passed TEST

static uint32_t bytesToZ180 = 0, bytesFromZ180 = 0, clients = 0;
static bool wifiShown = false;

// the regular network first; the AUX network when the regular one does not connect
#define CONNECT_TIMEOUT_MS 12000
static const char *const ssids[] = { WIFI_SSID, WIFI_SSID_AUX };
static const char *const passwords[] = { WIFI_PASSWORD, WIFI_PASSWORD_AUX };
static int network = 0;
static uint32_t connectStart = 0;

static void connectTo(int n)
{
    network = n;
    connectStart = millis();
    WiFi.disconnect();
    WiFi.begin(ssids[n], passwords[n]);
    Serial.printf("connecting to %s%s\n", ssids[n], n == 1 ? " (AUX)" : "");
}

static void status()
{
    Serial.printf("Z180 WiFi bridge %s\n", VERSION);
    if (WiFi.status() == WL_CONNECTED)
        Serial.printf("WiFi %s, IP %s, %s.local, RSSI %d dBm, TCP port %d\n",
                      WiFi.SSID().c_str(), WiFi.localIP().toString().c_str(), HOSTNAME, WiFi.RSSI(), TCP_PORT);
    else
        Serial.printf("WiFi not connected (status %d)\n", WiFi.status());
    Serial.printf("client %s, %u clients so far, %u bytes to the Z180, %u bytes from the Z180\n",
                  client && client.connected() ? client.remoteIP().toString().c_str() : "none",
                  clients, bytesToZ180, bytesFromZ180);
    Serial.printf("reset wiring: %s, control port %d\n", wired ? "tested" : "not tested (send TEST)", CTL_PORT);
}

// ---- reset ---------------------------------------------------------------------------------

static String heard;                // received during a reset

/// Collects the serial port for ms milliseconds; with prompt = true ends early when SCM's "*" is the
/// last character and, with banner = true, SCM's banner came before it.
static int listenB(uint32_t ms, bool prompt, bool banner, bool &seen)
{
    int count = 0;
    char last = 0;
    uint32_t start = millis();
    seen = false;
    while (millis() - start < ms)
    {
        while (SerialB.available() > 0)
        {
            char c = SerialB.read();
            count++;
            bytesFromZ180++;
            if (heard.length() < 600) heard += c;
            if (c != ' ' && c != '\r' && c != '\n') last = c;
        }
        if (prompt && last == '*' && (!banner || heard.indexOf("Small Computer Monitor") >= 0))
        {
            delay(30);                       // nothing more may follow the prompt
            if (SerialB.available() == 0) { seen = true; return count; }
        }
        delay(1);
    }
    return count;
}

/// Pulses /RESET. 'A': SCM's banner and prompt came here (the bridge is on serial A). 'B': CONSOLE 2
/// typed on serial A brought SCM's prompt here. 0: error text in why.
static char resetZ180(const char *&why)
{
    bool seen;
    heard = "";
    digitalWrite(PIN_RESET, HIGH);
    delay(100);
    while (SerialB.available() > 0) SerialB.read();   // what a program was sending until now
    digitalWrite(PIN_RESET, LOW);

    // DS1233 hold + SCM's start: the banner comes on serial A about 1 s after the release
    int count = listenB(2500, true, true, seen);
    if (seen)
    {
        int at = heard.indexOf("Small Computer Monitor");
        while (at > 0 && (heard[at - 1] == '\r' || heard[at - 1] == '\n')) at--;
        while (client && client.available() > 0) client.read();   // typed during the reset
        if (client && client.connected()) client.print(heard.substring(at));
        return 'A';
    }
    if (count > 8)
    {
        why = "data but no SCM banner after the reset (/RESET not pulled low, or jumper P3 fitted)";
        return 0;
    }
    for (int i = 0; i < 4; i++)
    {
        Serial0.print("\rCONSOLE 2\r");
        Serial0.flush();
        listenB(700, true, false, seen);
        if (seen)
        {
            while (client && client.available() > 0) client.read();
            return 'B';
        }
    }
    why = "no SCM banner or prompt after the reset (reset wire, serial wiring, jumper P3 fitted)";
    return 0;
}

static void control(String line)
{
    line.trim();
    line.toUpperCase();
    if (line == "?")
    {
        ctl.printf("Z180 WiFi bridge %s reset=%d\r\n", VERSION, wired ? 1 : 0);
        return;
    }
    if (line == "UNWIRED")
    {
        wired = false;
        prefs.putBool("wired", false);
        ctl.print("OK\r\n");
        return;
    }
    if (line == "RESET" || line == "TEST")
    {
        if (line == "RESET" && !wired) { ctl.print("ERR the reset wiring has not been tested (TEST)\r\n"); return; }
        const char *why = "";
        char port = resetZ180(why);
        // serial A: SCM's banner is the proof. Serial B: after the first round SCM ignores serial A,
        // so only a real reset gives the second prompt
        if (port == 'B' && line == "TEST")
        {
            port = resetZ180(why);
            if (!port) why = "CONSOLE 2 works, but /RESET does not (GPIO 3, P8)";
        }
        if (port && line == "TEST")
        {
            wired = true;
            prefs.putBool("wired", true);
        }
        if (port) Serial.printf("%s: ok, serial %c\n", line.c_str(), port);
        else Serial.printf("%s: %s\n", line.c_str(), why);
        if (port) ctl.printf("OK %c\r\n", port); else ctl.printf("ERR %s\r\n", why);
        return;
    }
    ctl.print("ERR unknown command\r\n");
}

/// Pin check without wiring: idle levels, pulses and bit rate of the inverted UART output.
static void pinCheck()
{
    gpio_input_enable((gpio_num_t)PIN_RESET);
    gpio_input_enable((gpio_num_t)PIN_TXA);
    Serial.printf("GPIO %d (reset) idle %d, GPIO %d (serial A) idle %d - both must be 0\n", PIN_RESET,
                  gpio_get_level((gpio_num_t)PIN_RESET), PIN_TXA, gpio_get_level((gpio_num_t)PIN_TXA));
    // 'U' inverted: 5 pulses per character, one every 2 bits
    const int characters = 16;
    int edges = 0, last = 0;
    uint32_t first = 0, latest = 0;
    Serial0.print("UUUUUUUUUUUUUUUU");
    uint32_t start = micros();
    while (micros() - start < 2000)
    {
        int level = gpio_get_level((gpio_num_t)PIN_TXA);
        if (level && !last)
        {
            latest = micros();
            if (edges++ == 0) first = latest;
        }
        last = level;
    }
    // sampling can start after the first start bit: one pulse less is normal
    Serial.printf("%d x 'U': %d pulses (%d or %d expected), %.0f baud, idle after it %d\n", characters, edges,
                  characters * 5 - 1, characters * 5, edges > 1 ? 2e6 * (edges - 1) / (latest - first) : 0.0,
                  gpio_get_level((gpio_num_t)PIN_TXA));
}

void setup()
{
    digitalWrite(PIN_RESET, LOW);        // before the pin becomes an output: never a reset at power on
    pinMode(PIN_RESET, OUTPUT);
    Serial0.begin(BAUD, SERIAL_8N1, -1, PIN_TXA, true);   // inverted: the transistor inverts it again
    prefs.begin("z180", false);
    wired = prefs.getBool("wired", false);

    Serial.begin(BAUD);
    Serial.setTxTimeoutMs(0);            // status text must never hold up the bridge (USB plugged in, port not open)
    SerialB.setRxBufferSize(2048);
    SerialB.begin(BAUD, SERIAL_8N1, PIN_RX, PIN_TX);

    WiFi.mode(WIFI_STA);
    WiFi.setHostname(HOSTNAME);
    WiFi.setSleep(false);                // low latency for single-stepping
    WiFi.setAutoReconnect(false);        // reconnecting (and choosing the network) is done in loop()
    connectTo(0);
    server.begin();
    server.setNoDelay(true);
    ctlServer.begin();
    ctlServer.setNoDelay(true);
}

void loop()
{
    if (WiFi.status() == WL_CONNECTED && !wifiShown)
    {
        wifiShown = true;
        MDNS.begin(HOSTNAME);
        MDNS.addService("z180", "tcp", TCP_PORT);
        status();
    }
    else if (WiFi.status() != WL_CONNECTED)
    {
        if (wifiShown)
        {
            // lost the network: try the same one again first
            wifiShown = false;
            Serial.println("WiFi lost");
            MDNS.end();
            connectTo(network);
        }
        else if (millis() - connectStart > CONNECT_TIMEOUT_MS)
        {
            connectTo(1 - network);      // regular <-> AUX
        }
    }

    // a new client replaces the old one
    WiFiClient incoming = server.accept();
    if (incoming)
    {
        if (client) client.stop();
        client = incoming;
        client.setNoDelay(true);
        clients++;
        Serial.printf("client %s connected\n", client.remoteIP().toString().c_str());
    }

    // control port: one line per connection or more, 5 s without a line closes it
    WiFiClient incomingCtl = ctlServer.accept();
    if (incomingCtl)
    {
        if (ctl) ctl.stop();
        ctl = incomingCtl;
        ctl.setNoDelay(true);
        ctlLine = "";
        ctlStart = millis();
    }
    if (ctl)
    {
        while (ctl.available() > 0)
        {
            char c = ctl.read();
            if (c == '\n' || c == '\r')
            {
                if (ctlLine.length() > 0) control(ctlLine);
                ctlLine = "";
                ctlStart = millis();
            }
            else if (ctlLine.length() < 32) ctlLine += c;
        }
        if (!ctl.connected() || millis() - ctlStart > 5000) ctl.stop();
    }

    uint8_t buf[256];

    // WiFi -> serial B
    if (client && client.connected())
    {
        int n = client.available();
        if (n > 0)
        {
            n = client.read(buf, min(n, (int)sizeof(buf)));
            if (n > 0) { SerialB.write(buf, n); bytesToZ180 += n; }
        }
    }

    // serial B -> WiFi (dropped while no client is connected)
    int m = SerialB.available();
    if (m > 0)
    {
        m = SerialB.read(buf, min(m, (int)sizeof(buf)));
        bytesFromZ180 += m;
        if (client && client.connected()) client.write(buf, m);
    }

    // USB: status
    while (Serial.available() > 0)
    {
        char c = Serial.read();
        if (c == '?') status();
        if (c == 'p') pinCheck();
    }
}
