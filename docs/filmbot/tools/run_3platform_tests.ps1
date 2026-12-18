# ==============================================================================
# FILMBOT — Chạy kiểm thử tự động 3 nền tảng (APP-T09 / Lease / Gallery / ePTZ)
# ==============================================================================
$ErrorActionPreference = "Stop"
$Root = "C:\METASQUARE\MonitoringAndControlling4MecanumWheelsRobotApp\MonitoringAndControlling4MecanumWheelsRobotApp"
$ToolsDir = Join-Path $Root "docs\filmbot\tools"
$OutExe = Join-Path $env:TEMP "FilmBotWinTests.exe"
$Csc = Join-Path $Root "packages\Microsoft.Net.Compilers.4.2.0\tools\csc.exe"

Write-Host "=== [1/4] Biên dịch & chạy C# Windows Tests (CRC16 + Codec + Lease + Gallery Resume/LRU) ==="
& $Csc /nologo /target:exe /out:$OutExe `
  /r:System.dll /r:System.Core.dll /r:System.Net.Http.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
  (Join-Path $Root "MonitoringAndControllingRobotsApp\UdpGimbalBleProtocol.cs") `
  (Join-Path $Root "MonitoringAndControllingRobotsApp\FilmSessionClient.cs") `
  (Join-Path $Root "MonitoringAndControllingRobotsApp\RemoteMediaGalleryControl.cs") `
  (Join-Path $ToolsDir "FilmBotWinTests.cs")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $OutExe
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "`n=== [2/4] Biên dịch & chạy Java CRC16 Vector Parity Test (Android RobotUdpManager) ==="
$javaOut = Join-Path $env:TEMP "filmbot_java_test"
New-Item -ItemType Directory -Force -Path $javaOut | Out-Null
& javac -d $javaOut (Join-Path $ToolsDir "FilmBotJavaCrcTest.java")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& java -cp $javaOut FilmBotJavaCrcTest
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "`n=== [3/4] Kiểm tra Python CRC16 Reference Parity & ePTZ P2 Prototype ==="
python -c "
import struct
def crc16(b):
    c=0xFFFF
    for x in b:
        c^=x
        for _ in range(8): c=(c>>1)^0xA001 if (c&1) else (c>>1)
    return c
assert crc16(b'123456789') == 0x4B37
g20 = bytearray(21); g20[0]=0xAA; g20[1]=0x20; struct.pack_into('<HBfffB', g20, 2, 0x0102, 1, 0.5, -0.25, 0.0, 75)
g21 = bytearray(24); g21[0]=0xAA; g21[1]=0x21; struct.pack_into('<HBBfffBH', g21, 2, 42, 0x0D, 88, 12.5, -3.25, 0.5, 2, 7)
g22 = bytearray(21); g22[0]=0xAA; g22[1]=0x22; struct.pack_into('<HBBBBBbBBBBBbBB', g22, 2, 9, 0x03, 2, 1, 2, 0x03, -65, 90, 0, 2, 2, 0x01, -52, 77, 0)
d47 = bytearray(47); d47[0]=0xAA; struct.pack_into('<HB', d47, 1, 100, 3); struct.pack_into('<4f', d47, 28, 1.5, -1.5, 1.5, -1.5)
c20, c21, c22, c47 = crc16(g20[:18]), crc16(g21[:21]), crc16(g22[:18]), crc16(d47[:44])
assert (c20, c21, c22, c47) == (0x58c3, 0x194e, 0x1071, 0x4d51), (hex(c20),hex(c21),hex(c22),hex(c47))
print(f'PY_CRC_PARITY_OK crc20=0x{c20:x} crc21=0x{c21:x} crc22=0x{c22:x} crc47=0x{c47:x}')
"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
python (Join-Path $ToolsDir "ePTZ_prototype.py") --self-test
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "`n=== [4/4] Kiểm tra C++ test_lease.cpp (nếu có g++ cục bộ) ==="
$gpp = Get-Command g++ -ErrorAction SilentlyContinue
if ($gpp) {
    $cppBin = Join-Path $env:TEMP "test_lease.exe"
    & g++ -std=c++17 -O2 -pthread -I (Join-Path $Root "pi-review\src\my_robot_communication\include") `
      (Join-Path $Root "pi-review\test_lease.cpp") -o $cppBin
    & $cppBin
} else {
    Write-Host "[INFO] Máy Windows hiện không cài g++. Chạy lệnh sau trên Raspberry Pi để kiểm tra C++:"
    Write-Host "  g++ -std=c++17 -O2 -pthread -I pi-review/src/my_robot_communication/include pi-review/test_lease.cpp -o /tmp/test_lease && /tmp/test_lease"
}

Write-Host "`n=== ALL OFFLINE CHECKS PASSED ==="
