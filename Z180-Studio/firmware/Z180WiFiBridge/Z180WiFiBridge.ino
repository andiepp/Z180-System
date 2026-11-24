// ****************************************************************************
// ***                                                                      ***
// ***   ESP32-C3:   Z 1 8 0   W I F I   B R I D G E   1.0                   ***
// ***                                                                      ***
// ****************************************************************************
//
//  Author:   Dr. Andreas Eppinger
//  Version:  1.0 (2026-11-24) - replaces SerialToWiFiHHB (2025, UDP to the HHB access point)
//  Target:   ESP32-C3 Super Mini (XIAO-style), board "ESP32C3 Dev Module", USB CDC on boot
//
//  Connects the SC126's serial B to the home WiFi:
//    - TCP port 2323: one client (Z180 Studio) - bytes pass unchanged to and from serial B
//    - mDNS name z180.local
//    - serial B: HWSerial(1) RX GPIO 9, TX GPIO 10, 115200 8N1 (as SerialToWiFiHHB)
//    - USB serial 115200: status ("?"), the IP address after connecting
//  SCM uses serial B as its console after CONSOLE 2 (Z180 Studio types it over the USB adapter on
//  serial A after a reset). Graphics frames of programs on device 2 reach Z180 Studio the same way.
//
//  WiFi: secrets.h (copy secrets.example.h, never commit it): the regular network, the AUX one
//  when the regular one does not connect within 12 s (alternating until one works).
//
// ----------------------------------------------------------------------------
// LICENSE: GNU General Public License v2 or later, Copyright (C) 2025-2026 Andreas Eppinger
// ----------------------------------------------------------------------------

#include <WiFi.h>
#include <ESPmDNS.h>

#if __has_include("secrets.h")
#include "secrets.h"
#else
#error "Copy secrets.example.h to secrets.h and enter the WiFi name and password"
#endif

#define VERSION     "1.0"
#define HOSTNAME    "z180"
#define TCP_PORT    2323
#define PIN_RX      9
#define PIN_TX      10
#define BAUD        115200

HardwareSerial SerialB(1);
WiFiServer server(TCP_PORT);
WiFiClient client;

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
}

void setup()
{
    Serial.begin(BAUD);
    SerialB.setRxBufferSize(2048);
    SerialB.begin(BAUD, SERIAL_8N1, PIN_RX, PIN_TX);

    WiFi.mode(WIFI_STA);
    WiFi.setHostname(HOSTNAME);
    WiFi.setSleep(false);                // low latency for single-stepping
    WiFi.setAutoReconnect(false);        // reconnecting (and choosing the network) is done in loop()
    connectTo(0);
    server.begin();
    server.setNoDelay(true);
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
    }
}
