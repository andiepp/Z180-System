<#
.SYNOPSIS
    Tests the reset wiring of the Z180 WiFi bridge (manual 7.3) and switches the WiFi reset on.
.DESCRIPTION
    Sends TEST to the bridge's control port (TCP 2324, firmware 1.2). Bridge on serial A: one reset, SCM's
    banner is the proof (OK A). Bridge on serial B: two resets with CONSOLE 2 typed on serial A; the second
    prompt proves the reset line (OK B). Only then does the bridge report reset=1 and Z180 Studio uses it. Programs running on the board are
    stopped. Reconnect Z180 Studio (Simulator, then SC126 board) afterwards.
.PARAMETER BridgeHost
    Name or IP address of the bridge.
.PARAMETER Off
    Forget the wiring: Z180 Studio resets over USB again.
#>
param([string]$BridgeHost = 'z180.local', [switch]$Off)

function Send-Bridge([string]$Command) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        if (-not $client.ConnectAsync($BridgeHost, 2324).Wait(4000)) { throw "no connection to ${BridgeHost}:2324" }
        $stream = $client.GetStream()
        $stream.ReadTimeout = 15000
        $bytes = [Text.Encoding]::ASCII.GetBytes("$Command`r`n")
        $stream.Write($bytes, 0, $bytes.Length)
        return (New-Object System.IO.StreamReader($stream)).ReadLine()
    }
    finally { $client.Close() }
}

Write-Host (Send-Bridge '?')
if ($Off) { Write-Host ('UNWIRED: ' + (Send-Bridge 'UNWIRED')) }
else {
    Write-Host 'Testing (1 to 5 s) ...'
    Write-Host ('TEST: ' + (Send-Bridge 'TEST'))
}
Write-Host (Send-Bridge '?')
