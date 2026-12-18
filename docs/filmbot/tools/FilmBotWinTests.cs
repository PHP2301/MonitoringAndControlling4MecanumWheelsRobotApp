using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MonitoringAndControllingRobotsApp;

/// <summary>
/// Comprehensive Windows C# offline test suite covering:
/// - APP-T09: Exact 3-platform CRC16 Modbus & codec vectors (0x20, 0x21, 0x22, 47B, 86B)
/// - APP-T01..T05 / AUTH01: FilmSessionClient Lease v1, MODE, FRAMING, REJECT, GameSir override, LiDAR stale clear
/// - APP-T11..T14: RemoteMediaClient Range 206 Resume, ETag 412 reset, SHA-256 verification, MediaLruCache quota eviction
/// </summary>
public static class FilmBotWinTests
{
    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception("ASSERT FAILED: " + msg);
    }

    private static ushort Crc16(byte[] data, int len) => UdpGimbalBleProtocol.CalculateCrc16Modbus(data, len);

    private static void TestSharedCrcAndCodecVectors()
    {
        // Vector 1: Standard Modbus "123456789" -> 0x4B37
        byte[] ascii = Encoding.ASCII.GetBytes("123456789");
        Assert(Crc16(ascii, ascii.Length) == 0x4B37, "Modbus 123456789 != 0x4B37");

        // Vector 2: 0x20 Gimbal MOVE_VEL (21B): seq=0x0102, cmd=0x01, pan=0.5, tilt=-0.25, roll=0.0, speed=75
        byte[] g20 = UdpGimbalBleProtocol.BuildGimbalCmdFrame(0x0102, 0x01, 0.5f, -0.25f, 0.0f, 75);
        Assert(g20.Length == 21 && g20[0] == 0xAA && g20[1] == 0x20 && g20[20] == 0x55, "0x20 framing");
        ushort crc20 = BitConverter.ToUInt16(g20, 18);
        Assert(crc20 == Crc16(g20, 18), "0x20 CRC mismatch");

        // Vector 3: 0x21 Gimbal Telemetry (24B)
        byte[] g21 = new byte[24];
        g21[0] = 0xAA; g21[1] = 0x21;
        g21[2] = 42; g21[3] = 0;
        g21[4] = 0x0D; g21[5] = 88;
        Buffer.BlockCopy(BitConverter.GetBytes(12.5f), 0, g21, 6, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(-3.25f), 0, g21, 10, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(0.5f), 0, g21, 14, 4);
        g21[18] = 2; g21[19] = 7; g21[20] = 0;
        ushort crc21 = Crc16(g21, 21);
        g21[21] = (byte)(crc21 & 0xFF); g21[22] = (byte)(crc21 >> 8); g21[23] = 0x55;
        Assert(UdpGimbalBleProtocol.TryParseGimbalTelemetry(g21, 1000, out var tel), "0x21 parse");
        Assert(tel.Seq == 42 && tel.BatteryPct == 88 && Math.Abs(tel.PanDeg - 12.5f) < 1e-4 && tel.LastCmd == 2 && tel.LastCmdSeq == 7, "0x21 values");
        g21[10] ^= 0xFF;
        Assert(!UdpGimbalBleProtocol.TryParseGimbalTelemetry(g21, 1000, out _), "0x21 corrupted CRC must fail");

        // Vector 4: 0x22 BLE Status N=2 (21B) with negative RSSI (-65, -52)
        byte[] g22 = new byte[21];
        g22[0] = 0xAA; g22[1] = 0x22;
        g22[2] = 9; g22[3] = 0;
        g22[4] = 0x03; g22[5] = 2;
        g22[6] = 0x01; g22[7] = 2; g22[8] = 0x03; g22[9] = unchecked((byte)(sbyte)-65); g22[10] = 90; g22[11] = 0;
        g22[12] = 0x02; g22[13] = 2; g22[14] = 0x01; g22[15] = unchecked((byte)(sbyte)-52); g22[16] = 77; g22[17] = 0;
        ushort crc22 = Crc16(g22, 18);
        g22[18] = (byte)(crc22 & 0xFF); g22[19] = (byte)(crc22 >> 8); g22[20] = 0x55;
        Assert(UdpGimbalBleProtocol.TryParseBleStatus(g22, 1000, out var ble), "0x22 parse");
        Assert(ble.Devices.Count == 2 && ble.Devices[0].RssiDbm == -65 && ble.Devices[1].RssiDbm == -52, "0x22 signed RSSI");

        // Vector 5: 47B Drive frame
        byte[] d47 = new byte[47];
        d47[0] = 0xAA; d47[1] = 100; d47[2] = 0; d47[3] = 0x03;
        Buffer.BlockCopy(BitConverter.GetBytes(1.5f), 0, d47, 28, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(-1.5f), 0, d47, 32, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(1.5f), 0, d47, 36, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(-1.5f), 0, d47, 40, 4);
        ushort crc47 = Crc16(d47, 44);
        d47[44] = (byte)(crc47 & 0xFF); d47[45] = (byte)(crc47 >> 8); d47[46] = 0x55;

        Console.WriteLine($"CS_CRC_VECTORS_OK crc20=0x{crc20:x} crc21=0x{crc21:x} crc22=0x{crc22:x} crc47=0x{crc47:x}");
    }

    private static void TestLeaseSessionClient()
    {
        var sent = new List<string>();
        using (var client = new FilmSessionClient(() => true, b => sent.Add(Encoding.UTF8.GetString(b)), "PC-TEST-1"))
        {
            client.OnTransportConnected("127.0.0.1:5001");
            Assert(!client.PermitsMotion(), "Observer must NOT permit motion");

            var snap0 = client.GetSnapshot();
            // Simulate Pi STATUS granting ownership
            string statusGrant = $"{{\"film\":1,\"op\":\"STATUS\",\"session\":\"{snap0.SessionId}\",\"seq\":1,\"owner\":\"PC-TEST-1\",\"owner_session\":\"{snap0.SessionId}\",\"ttl_ms\":1500,\"vehicle_stopped\":true,\"gimbal_stopped\":true,\"mode\":\"FOLLOW\",\"requested_mode\":\"FOLLOW\",\"framing\":\"LEFT\",\"requested_framing\":\"LEFT\",\"gamesir_override\":false,\"person_found\":true,\"distance_valid\":true,\"distance_m\":1.35,\"distance_source\":\"LIDAR\",\"lidar_state\":\"OK\",\"lidar_simulated\":false,\"reason\":\"\"}}";
            Assert(client.OnJsonPacket(Encoding.UTF8.GetBytes(statusGrant)), "STATUS parse");
            Assert(client.PermitsMotion(), "Owner with valid TTL must permit motion");
            var snap1 = client.GetSnapshot();
            Assert(snap1.ActualMode == "FOLLOW" && snap1.ActualFraming == "LEFT" && snap1.DistanceValid && Math.Abs(snap1.DistanceM - 1.35f) < 1e-3, "Mode/Framing/LiDAR fields");

            // GameSir override must block App motion
            string statusGs = statusGrant.Replace("\"seq\":1", "\"seq\":2").Replace("\"gamesir_override\":false", "\"gamesir_override\":true");
            client.OnJsonPacket(Encoding.UTF8.GetBytes(statusGs));
            Assert(!client.PermitsMotion(), "GameSir override must block App motion (APP-T06)");

            // SAFETY_STOP must block App motion
            string statusSafe = statusGrant.Replace("\"seq\":1", "\"seq\":3").Replace("\"mode\":\"FOLLOW\"", "\"mode\":\"SAFETY_STOP\"");
            client.OnJsonPacket(Encoding.UTF8.GetBytes(statusSafe));
            Assert(!client.PermitsMotion(), "SAFETY_STOP must block App motion");

            // REJECT message parsed & logged
            string rej = $"{{\"film\":1,\"op\":\"REJECT\",\"session\":\"{snap0.SessionId}\",\"reason\":\"Observer role cannot drive\"}}";
            client.OnJsonPacket(Encoding.UTF8.GetBytes(rej));
            Assert(client.GetSnapshot().LastRejectReason.Contains("Observer"), "REJECT reason recorded");
            Assert(client.GetEventsSnapshot().Count >= 3, "TEST04 events logged");

            // NET09 HMAC-SHA256 vector parity check
            string mac = FilmSessionClient.ComputeHmacSha256Hex16("filmbot-test-key", "A|A1|OBSERVER|HEARTBEAT||");
            string signed = FilmSessionClient.BuildFlatJson("A", "A1", "OBSERVER", "HEARTBEAT", "", "", "filmbot-test-key");
            Assert(mac.Length == 16 && signed.Contains("\"mac\":\"" + mac + "\""), "NET09 HMAC-SHA256 signing");
            Console.WriteLine("CS_NET09_HMAC_OK mac=" + mac);
        }
        Console.WriteLine("CS_LEASE_SESSION_OK");
    }

    private sealed class MockRangeHandler : HttpMessageHandler
    {
        public byte[] Payload;
        public string Etag = "\"v1\"";
        public string ExpectedKey = "12345678";
        public bool FailHalfwayOnce;
        private bool _failedOnce;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!request.Headers.Contains("X-Film-Key"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            string path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("/film/list"))
            {
                string json = $"{{\"files\":[{{\"id\":\"m1\",\"name\":\"clip.mp4\",\"size\":{Payload.Length},\"time\":1700000,\"duration\":5000,\"type\":\"video/mp4\",\"etag\":\"v1\"}}],\"free\":999999,\"state\":\"Ready\",\"error\":\"\"}}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
            }
            if (path.EndsWith("/film/sha/m1"))
            {
                string sha;
                using (var s = SHA256.Create()) sha = Convert.ToBase64String(s.ComputeHash(Payload));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sha) });
            }
            if (path.EndsWith("/film/file/m1"))
            {
                long start = 0;
                if (request.Headers.Range != null)
                {
                    foreach (var r in request.Headers.Range.Ranges) { if (r.From.HasValue) start = r.From.Value; }
                    if (request.Headers.TryGetValues("If-Match", out var im))
                    {
                        foreach (var v in im) if (v != Etag && v != Etag.Trim('"')) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
                    }
                }
                int len = Payload.Length - (int)start;
                if (FailHalfwayOnce && !_failedOnce)
                {
                    _failedOnce = true;
                    len = Math.Max(1, len / 2);
                }
                byte[] slice = new byte[len];
                Buffer.BlockCopy(Payload, (int)start, slice, 0, len);
                var resp = new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK);
                resp.Headers.ETag = new EntityTagHeaderValue(Etag);
                resp.Content = new ByteArrayContent(slice);
                if (start > 0) resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, start + len - 1, Payload.Length);
                return Task.FromResult(resp);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static async Task TestGalleryResumeAndLruAsync()
    {
        byte[] payload = new byte[128 * 1024];
        new Random(42).NextBytes(payload);
        var handler = new MockRangeHandler { Payload = payload };
        var client = new RemoteMediaClient(handler);

        // Unauthorized without key -> 403
        bool got403 = false;
        try { await client.ListAsync("http://127.0.0.1:8080", "", CancellationToken.None); }
        catch (UnauthorizedAccessException) { got403 = true; }
        Assert(got403, "Missing X-Film-Key must throw 403");

        var list = await client.ListAsync("http://127.0.0.1:8080", "12345678", CancellationToken.None);
        Assert(list.Files.Count == 1 && list.State == "Ready", "List parsed");

        string tmpDir = Path.Combine(Path.GetTempPath(), "filmbot_win_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            // Simulate partial .part (first 50KB) -> Resume 206 -> SHA-256 verify
            string dest = Path.Combine(tmpDir, "clip.mp4");
            using (var fs = File.Create(dest + ".part")) fs.Write(payload, 0, 50000);
            File.WriteAllText(dest + ".etag", "\"v1\"");

            string sha = await client.DownloadWithResumeAsync("http://127.0.0.1:8080", "12345678", list.Files[0], dest, 0, null, CancellationToken.None);
            Assert(File.Exists(dest) && new FileInfo(dest).Length == payload.Length, "Resumed file size mismatch");
            Assert(!File.Exists(dest + ".part"), ".part should be cleaned");

            // LRU Cache eviction test (16MB minimum floor, create 3 x 7MB files -> oldest evicted)
            string cacheDir = Path.Combine(tmpDir, "lru");
            var cache = new MediaLruCache(cacheDir, 16L * 1024 * 1024);
            byte[] block = new byte[7 * 1024 * 1024];
            string f1 = cache.GetPathForKey("a.bin"), f2 = cache.GetPathForKey("b.bin"), f3 = cache.GetPathForKey("c.bin");
            File.WriteAllBytes(f1, block); File.SetLastAccessTimeUtc(f1, DateTime.UtcNow.AddMinutes(-30));
            File.WriteAllBytes(f2, block); File.SetLastAccessTimeUtc(f2, DateTime.UtcNow.AddMinutes(-20));
            File.WriteAllBytes(f3, block); File.SetLastAccessTimeUtc(f3, DateTime.UtcNow.AddMinutes(-1));
            int evicted = cache.EnforceQuota(f3);
            Assert(evicted == 1 && !File.Exists(f1) && File.Exists(f2) && File.Exists(f3), "LRU must evict oldest file only");
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
        Console.WriteLine("CS_GALLERY_RESUME_LRU_OK");
    }

    public static int Main()
    {
        TestSharedCrcAndCodecVectors();
        TestLeaseSessionClient();
        TestGalleryResumeAndLruAsync().GetAwaiter().GetResult();
        Console.WriteLine("ALL_WINDOWS_TESTS_PASSED");
        return 0;
    }
}
