using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MonitoringAndControllingRobotsApp
{
    public sealed class RemoteMediaItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public long Size { get; set; }
        public long TimeMs { get; set; }
        public long DurationMs { get; set; }
        public string Type { get; set; } // video / image / mime
        public string Etag { get; set; }
        public bool IsVideo => (Type != null && Type.IndexOf("video", StringComparison.OrdinalIgnoreCase) >= 0) ||
                               (Name != null && (Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || Name.EndsWith(".mov", StringComparison.OrdinalIgnoreCase)));
    }

    public sealed class RemoteMediaListResult
    {
        public List<RemoteMediaItem> Files { get; set; } = new List<RemoteMediaItem>();
        public long FreeBytes { get; set; }
        public string State { get; set; } = "Ready"; // Recording | Finalizing | Ready
        public string Error { get; set; } = "";
    }

    /// <summary>
    /// Isolated LRU cache on Windows PC (%LocalAppData%\FilmBotCache\remote_media).
    /// NEVER modifies or deletes originals on the Android Camera Device.
    /// </summary>
    public sealed class MediaLruCache
    {
        public string CacheDir { get; }
        public long MaxBytes { get; set; }

        public MediaLruCache(string cacheDir, long maxBytes = 512L * 1024 * 1024)
        {
            CacheDir = cacheDir;
            MaxBytes = Math.Max(16L * 1024 * 1024, maxBytes);
            Directory.CreateDirectory(CacheDir);
        }

        public string GetPathForKey(string safeKey)
        {
            string clean = Regex.Replace(safeKey ?? "item", @"[^a-zA-Z0-9._-]", "_");
            return Path.Combine(CacheDir, clean);
        }

        public void Touch(string filePath)
        {
            try
            {
                if (File.Exists(filePath)) File.SetLastAccessTimeUtc(filePath, DateTime.UtcNow);
            }
            catch { }
        }

        public long GetCurrentUsageBytes()
        {
            if (!Directory.Exists(CacheDir)) return 0;
            long total = 0;
            foreach (var f in new DirectoryInfo(CacheDir).GetFiles("*", SearchOption.TopDirectoryOnly))
            {
                if (f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".etag", StringComparison.OrdinalIgnoreCase)) continue;
                total += f.Length;
            }
            return total;
        }

        public int EnforceQuota(string protectedFilePath = null)
        {
            if (!Directory.Exists(CacheDir)) return 0;
            var files = new DirectoryInfo(CacheDir)
                .GetFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) &&
                            !f.Name.EndsWith(".etag", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.LastAccessTimeUtc)
                .ThenBy(f => f.LastWriteTimeUtc)
                .ToList();

            long total = files.Sum(f => f.Length);
            int evicted = 0;
            foreach (var f in files)
            {
                if (total <= MaxBytes) break;
                if (!string.IsNullOrEmpty(protectedFilePath) &&
                    string.Equals(f.FullName, protectedFilePath, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    long len = f.Length;
                    f.Delete();
                    total -= len;
                    evicted++;
                }
                catch { }
            }
            return evicted;
        }

        public void ClearAll()
        {
            if (!Directory.Exists(CacheDir)) return;
            foreach (var f in new DirectoryInfo(CacheDir).GetFiles("*", SearchOption.TopDirectoryOnly))
            {
                try { f.Delete(); } catch { }
            }
        }
    }

    /// <summary>
    /// HTTP client for Android Streamer FilmArchive API (/film/list, /film/thumb, /film/file with Range+ETag+Resume, /film/sha).
    /// </summary>
    public sealed class RemoteMediaClient
    {
        private readonly HttpClient _http;

        public RemoteMediaClient(HttpMessageHandler handler = null)
        {
            _http = handler != null ? new HttpClient(handler) : new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(15);
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string url, string filmKey)
        {
            var req = new HttpRequestMessage(method, url);
            if (!string.IsNullOrEmpty(filmKey))
                req.Headers.TryAddWithoutValidation("X-Film-Key", filmKey);
            return req;
        }

        public async Task<RemoteMediaListResult> ListAsync(string baseUrl, string filmKey, CancellationToken ct)
        {
            using (var req = CreateRequest(HttpMethod.Get, baseUrl.TrimEnd('/') + "/film/list", filmKey))
            using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
            {
                if (res.StatusCode == HttpStatusCode.Forbidden)
                    throw new UnauthorizedAccessException("HTTP 403: Sai X-Film-Key (PIN Streamer)");
                res.EnsureSuccessStatusCode();
                string json = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                return ParseListJson(json);
            }
        }

        public async Task<byte[]> GetThumbnailAsync(string baseUrl, string filmKey, string id, CancellationToken ct)
        {
            using (var req = CreateRequest(HttpMethod.Get, baseUrl.TrimEnd('/') + "/film/thumb/" + Uri.EscapeDataString(id), filmKey))
            using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
            {
                if (!res.IsSuccessStatusCode) return null;
                return await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        public async Task<string> GetSha256Base64Async(string baseUrl, string filmKey, string id, CancellationToken ct)
        {
            using (var req = CreateRequest(HttpMethod.Get, baseUrl.TrimEnd('/') + "/film/sha/" + Uri.EscapeDataString(id), filmKey))
            using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
            {
                if (!res.IsSuccessStatusCode) return null;
                return (await res.Content.ReadAsStringAsync().ConfigureAwait(false)).Trim();
            }
        }

        /// <summary>
        /// Downloads remote file using .part resume (HTTP Range 206 + ETag If-Match + optional bandwidth throttle + SHA-256 verification).
        /// </summary>
        public async Task<string> DownloadWithResumeAsync(
            string baseUrl,
            string filmKey,
            RemoteMediaItem item,
            string finalPath,
            long throttleBytesPerSec,
            IProgress<(long received, long total, string status)> progress,
            CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(finalPath));
            string partPath = finalPath + ".part";
            string etagPath = finalPath + ".etag";

            long existingLen = 0;
            string savedEtag = File.Exists(etagPath) ? File.ReadAllText(etagPath).Trim() : "";
            if (File.Exists(partPath))
            {
                if (!string.IsNullOrEmpty(item.Etag) && !string.IsNullOrEmpty(savedEtag) && savedEtag != item.Etag)
                {
                    File.Delete(partPath);
                }
                else
                {
                    existingLen = new FileInfo(partPath).Length;
                    if (item.Size > 0 && existingLen > item.Size)
                    {
                        File.Delete(partPath);
                        existingLen = 0;
                    }
                }
            }

            string url = baseUrl.TrimEnd('/') + "/film/file/" + Uri.EscapeDataString(item.Id);

            for (int pass = 0; pass < 2; pass++)
            {
                using (var req = CreateRequest(HttpMethod.Get, url, filmKey))
                {
                    if (existingLen > 0)
                    {
                        req.Headers.Range = new RangeHeaderValue(existingLen, null);
                        if (!string.IsNullOrEmpty(item.Etag))
                            req.Headers.TryAddWithoutValidation("If-Match", item.Etag);
                    }

                    using (var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (res.StatusCode == HttpStatusCode.PreconditionFailed || res.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                        {
                            if (File.Exists(partPath)) File.Delete(partPath);
                            existingLen = 0;
                            continue;
                        }
                        if (res.StatusCode == HttpStatusCode.Forbidden)
                            throw new UnauthorizedAccessException("HTTP 403: Sai X-Film-Key");
                        res.EnsureSuccessStatusCode();

                        bool isPartial = res.StatusCode == HttpStatusCode.PartialContent;
                        if (existingLen > 0 && !isPartial)
                        {
                            existingLen = 0;
                        }
                        if (isPartial)
                        {
                            var cr = res.Content.Headers.ContentRange;
                            if (cr == null || !cr.From.HasValue || cr.From.Value != existingLen)
                            {
                                if (File.Exists(partPath)) File.Delete(partPath);
                                existingLen = 0;
                                continue;
                            }
                        }

                        string serverEtag = res.Headers.ETag != null ? res.Headers.ETag.Tag : (item.Etag ?? "");
                        if (!string.IsNullOrEmpty(serverEtag)) File.WriteAllText(etagPath, serverEtag);

                        long totalBytes = item.Size;
                        if (res.Content.Headers.ContentRange?.Length.HasValue == true)
                            totalBytes = res.Content.Headers.ContentRange.Length.Value;
                        else if (res.Content.Headers.ContentLength.HasValue)
                            totalBytes = existingLen + res.Content.Headers.ContentLength.Value;

                        FileMode mode = existingLen > 0 ? FileMode.Append : FileMode.Create;
                        using (var netStream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var fs = new FileStream(partPath, mode, FileAccess.Write, FileShare.None, 65536, true))
                        {
                            byte[] buffer = new byte[32768];
                            long received = existingLen;
                            var sw = Stopwatch.StartNew();
                            long bytesInWindow = 0;

                            int read;
                            while ((read = await netStream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                await fs.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                                received += read;
                                bytesInWindow += read;

                                progress?.Report((received, totalBytes, isPartial ? "Đang tiếp tục tải (206 Resume)..." : "Đang tải (200 OK)..."));

                                if (throttleBytesPerSec > 0)
                                {
                                    double expectedMs = (bytesInWindow * 1000.0) / throttleBytesPerSec;
                                    double elapsedMs = sw.Elapsed.TotalMilliseconds;
                                    if (expectedMs > elapsedMs + 5)
                                    {
                                        int delay = (int)Math.Min(500, expectedMs - elapsedMs);
                                        if (delay > 0) await Task.Delay(delay, ct).ConfigureAwait(false);
                                    }
                                    if (sw.ElapsedMilliseconds >= 1000)
                                    {
                                        sw.Restart();
                                        bytesInWindow = 0;
                                    }
                                }
                            }
                            await fs.FlushAsync(ct).ConfigureAwait(false);
                        }
                        break;
                    }
                }
            }

            // SHA-256 verification against /film/sha/{id}
            progress?.Report((item.Size, item.Size, "Đang kiểm tra SHA-256..."));
            string expectedSha = await GetSha256Base64Async(baseUrl, filmKey, item.Id, ct).ConfigureAwait(false);
            string actualSha = ComputeFileSha256Base64(partPath);
            if (!string.IsNullOrEmpty(expectedSha) && !string.Equals(expectedSha, actualSha, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"SHA-256 không khớp! Server={expectedSha}, Local={actualSha}");
            }

            if (File.Exists(finalPath)) File.Delete(finalPath);
            File.Move(partPath, finalPath);
            if (File.Exists(etagPath)) File.Delete(etagPath);

            progress?.Report((item.Size, item.Size, string.IsNullOrEmpty(expectedSha) ? "Đã tải xong" : "Đã tải xong • SHA-256 KHỚP ✓"));
            return actualSha;
        }

        public static string ComputeFileSha256Base64(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                return Convert.ToBase64String(sha.ComputeHash(fs));
            }
        }

        public static RemoteMediaListResult ParseListJson(string json)
        {
            var result = new RemoteMediaListResult();
            if (string.IsNullOrWhiteSpace(json)) return result;

            var mFree = Regex.Match(json, "\"free\"\\s*:\\s*(-?\\d+)");
            if (mFree.Success && long.TryParse(mFree.Groups[1].Value, out long freeB)) result.FreeBytes = freeB;

            var mState = Regex.Match(json, "\"state\"\\s*:\\s*\"([^\"]*)\"");
            if (mState.Success) result.State = mState.Groups[1].Value;

            var mErr = Regex.Match(json, "\"error\"\\s*:\\s*\"([^\"]*)\"");
            if (mErr.Success) result.Error = mErr.Groups[1].Value;

            var mArr = Regex.Match(json, "\"files\"\\s*:\\s*\\[(.*)\\]", RegexOptions.Singleline);
            if (mArr.Success)
            {
                string body = mArr.Groups[1].Value;
                foreach (Match obj in Regex.Matches(body, "\\{[^{}]*\\}"))
                {
                    var fields = FilmSessionClient.ParseFlatJson(obj.Value);
                    if (fields == null) continue;
                    var item = new RemoteMediaItem
                    {
                        Id = fields.ContainsKey("id") ? fields["id"] : "",
                        Name = fields.ContainsKey("name") ? fields["name"] : "",
                        Type = fields.ContainsKey("type") ? fields["type"] : "",
                        Etag = fields.ContainsKey("etag") ? fields["etag"] : "",
                        Size = fields.ContainsKey("size") && long.TryParse(fields["size"], out long sz) ? sz : 0,
                        TimeMs = fields.ContainsKey("time") && long.TryParse(fields["time"], out long tm) ? tm : 0,
                        DurationMs = fields.ContainsKey("duration") && long.TryParse(fields["duration"], out long dur) ? dur : 0,
                    };
                    if (!string.IsNullOrEmpty(item.Id)) result.Files.Add(item);
                }
            }

            result.Files.Sort((a, b) => b.TimeMs.CompareTo(a.TimeMs));
            return result;
        }
    }

    /// <summary>
    /// WinForms Remote Media Gallery Control (T2-A02): list, thumbnail, preview, playback/open, Resume Download + SHA-256 + LRU cache.
    /// </summary>
    public sealed class RemoteMediaGalleryControl : UserControl
    {
        private readonly RemoteMediaClient _client = new RemoteMediaClient();
        private readonly MediaLruCache _cache;
        private readonly Action<string, string> _logEvent;

        private TextBox _txtHost;
        private TextBox _txtKey;
        private Button _btnRefresh;
        private ComboBox _cboCacheQuota;
        private CheckBox _chkThrottle;
        private Button _btnClearCache;
        private Label _lblStreamerState;
        private ListView _listView;
        private PictureBox _pbPreview;
        private Label _lblItemDetail;
        private ProgressBar _progressBar;
        private Label _lblDownloadStatus;
        private Button _btnDownload;
        private Button _btnOpenLocal;
        private Button _btnCancelDownload;

        private List<RemoteMediaItem> _items = new List<RemoteMediaItem>();
        private CancellationTokenSource _downloadCts;

        public RemoteMediaGalleryControl(Action<string, string> logEvent = null)
        {
            _logEvent = logEvent;
            string cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FilmBotCache", "remote_media");
            _cache = new MediaLruCache(cacheDir, 512L * 1024 * 1024);

            BackColor = Color.White;
            Dock = DockStyle.Fill;
            BuildUi();
        }

        public void SetDefaultStreamerIp(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;
            string host = ip.Trim();
            if (!host.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                if (!host.Contains(":")) host += ":8080";
                host = "http://" + host;
            }
            if (_txtHost != null && string.IsNullOrWhiteSpace(_txtHost.Text))
                _txtHost.Text = host;
        }

        private void BuildUi()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(8)
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));

            // Row 0: Connection & Cache settings
            var topFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = true,
                AutoScroll = false,
                Padding = new Padding(2)
            };

            topFlow.Controls.Add(new Label { Text = "Streamer:", AutoSize = true, Padding = new Padding(0, 6, 2, 0), Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) });
            _txtHost = new TextBox { Width = 165, Text = "http://192.168.2.104:8080", Font = new Font("Consolas", 8.8f) };
            topFlow.Controls.Add(_txtHost);

            topFlow.Controls.Add(new Label { Text = "X-Film-Key:", AutoSize = true, Padding = new Padding(6, 6, 2, 0), Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) });
            _txtKey = new TextBox { Width = 92, Font = new Font("Consolas", 8.8f) };
            topFlow.Controls.Add(_txtKey);

            _btnRefresh = new Button { Text = "↻ Tải danh sách", Width = 112, Height = 26, BackColor = Color.FromArgb(29, 92, 229), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.3f, FontStyle.Bold) };
            _btnRefresh.Click += async (s, e) => await RefreshListAsync();
            topFlow.Controls.Add(_btnRefresh);

            _chkThrottle = new CheckBox { Text = "Giới hạn 1 MiB/s", Checked = true, AutoSize = true, Padding = new Padding(6, 4, 2, 0), Font = new Font("Segoe UI", 8.2f) };
            topFlow.Controls.Add(_chkThrottle);

            _cboCacheQuota = new ComboBox { Width = 92, DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 8.2f) };
            _cboCacheQuota.Items.AddRange(new object[] { "128 MB", "512 MB", "2048 MB" });
            _cboCacheQuota.SelectedIndex = 1;
            _cboCacheQuota.SelectedIndexChanged += (s, e) =>
            {
                long mb = _cboCacheQuota.SelectedIndex == 0 ? 128 : (_cboCacheQuota.SelectedIndex == 2 ? 2048 : 512);
                _cache.MaxBytes = mb * 1024L * 1024L;
                _cache.EnforceQuota();
                UpdateCacheLabel();
            };
            topFlow.Controls.Add(_cboCacheQuota);

            _btnClearCache = new Button { Text = "Xóa Cache PC", Width = 96, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(241, 245, 249), Font = new Font("Segoe UI", 8.0f) };
            _btnClearCache.Click += (s, e) =>
            {
                _cache.ClearAll();
                UpdateCacheLabel();
                _lblDownloadStatus.Text = "Đã xóa cache tạm trên PC (bản gốc trên Android không bị ảnh hưởng).";
            };
            topFlow.Controls.Add(_btnClearCache);

            _lblStreamerState = new Label
            {
                Text = "Streamer: Chưa kết nối • Cache PC: 0 MB",
                AutoSize = true,
                Padding = new Padding(6, 6, 0, 0),
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold)
            };
            topFlow.Controls.Add(_lblStreamerState);
            root.Controls.Add(topFlow, 0, 0);

            // Row 1: Split ListView + Preview
            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                SplitterDistance = 360,
                Panel1MinSize = 200,
                Panel2MinSize = 180
            };

            _listView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
                Font = new Font("Segoe UI", 8.5f)
            };
            _listView.Columns.Add("Tên tệp", 170);
            _listView.Columns.Add("Loại", 62);
            _listView.Columns.Add("Dung lượng", 78);
            _listView.Columns.Add("Thời lượng", 66);
            _listView.SelectedIndexChanged += async (s, e) => await OnSelectionChangedAsync();
            split.Panel1.Controls.Add(_listView);

            var rightPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(4) };
            rightPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 58f));

            _pbPreview = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(15, 23, 42),
                BorderStyle = BorderStyle.FixedSingle
            };
            rightPanel.Controls.Add(_pbPreview, 0, 0);

            _lblItemDetail = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Chọn tệp ảnh/video từ Camera Device để xem trước hoặc tải bản gốc (có Resume + SHA-256).",
                Font = new Font("Segoe UI", 8.3f),
                ForeColor = Color.FromArgb(51, 65, 85),
                Padding = new Padding(2, 4, 2, 2)
            };
            rightPanel.Controls.Add(_lblItemDetail, 0, 1);
            split.Panel2.Controls.Add(rightPanel);
            root.Controls.Add(split, 0, 1);

            // Row 2: Download / Resume / Open buttons & Progress
            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2 };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155f));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125f));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90f));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));

            _btnDownload = new Button { Text = "⬇ Tải / Resume (SHA-256)", Dock = DockStyle.Fill, BackColor = Color.FromArgb(16, 185, 129), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.2f, FontStyle.Bold) };
            _btnDownload.Click += async (s, e) => await DownloadSelectedAsync();
            bottom.Controls.Add(_btnDownload, 0, 0);

            _btnOpenLocal = new Button { Text = "▶ Mở file đã tải", Dock = DockStyle.Fill, BackColor = Color.FromArgb(238, 244, 254), ForeColor = Color.FromArgb(29, 92, 229), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.2f, FontStyle.Bold) };
            _btnOpenLocal.Click += (s, e) => OpenSelectedLocalFile();
            bottom.Controls.Add(_btnOpenLocal, 1, 0);

            _btnCancelDownload = new Button { Text = "✕ Hủy tải", Dock = DockStyle.Fill, BackColor = Color.FromArgb(254, 226, 226), ForeColor = Color.FromArgb(220, 38, 38), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.2f, FontStyle.Bold), Enabled = false };
            _btnCancelDownload.Click += (s, e) => _downloadCts?.Cancel();
            bottom.Controls.Add(_btnCancelDownload, 2, 0);

            _progressBar = new ProgressBar { Dock = DockStyle.Fill, Minimum = 0, Maximum = 100, Margin = new Padding(6, 4, 2, 4) };
            bottom.Controls.Add(_progressBar, 3, 0);

            _lblDownloadStatus = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Sẵn sàng. Lưu ý: bản gốc luôn nằm trên Android MediaStore; PC chỉ dùng cache cục bộ có giới hạn LRU.",
                Font = new Font("Segoe UI", 8.0f),
                ForeColor = Color.FromArgb(100, 116, 139)
            };
            bottom.Controls.Add(_lblDownloadStatus, 0, 1);
            bottom.SetColumnSpan(_lblDownloadStatus, 4);
            root.Controls.Add(bottom, 0, 2);

            Controls.Add(root);
            UpdateCacheLabel();
        }

        private string BaseUrl => (_txtHost?.Text ?? "").Trim();
        private string FilmKey => (_txtKey?.Text ?? "").Trim();

        private RemoteMediaItem SelectedItem()
        {
            if (_listView.SelectedIndices.Count == 0) return null;
            int idx = _listView.SelectedIndices[0];
            return (idx >= 0 && idx < _items.Count) ? _items[idx] : null;
        }

        private void UpdateCacheLabel(string streamerPart = null)
        {
            double usedMb = _cache.GetCurrentUsageBytes() / (1024.0 * 1024.0);
            double maxMb = _cache.MaxBytes / (1024.0 * 1024.0);
            string left = streamerPart ?? "Streamer: Chờ kết nối";
            _lblStreamerState.Text = $"{left}  |  Cache PC: {usedMb:F1}/{maxMb:F0} MB";
        }

        public async Task RefreshListAsync()
        {
            if (string.IsNullOrWhiteSpace(BaseUrl)) return;
            _btnRefresh.Enabled = false;
            _lblDownloadStatus.Text = "Đang truy vấn /film/list...";
            try
            {
                var res = await _client.ListAsync(BaseUrl, FilmKey, CancellationToken.None);
                _items = res.Files;
                _listView.BeginUpdate();
                _listView.Items.Clear();
                foreach (var it in _items)
                {
                    var lvi = new ListViewItem(it.Name);
                    lvi.SubItems.Add(it.IsVideo ? "Video" : "Ảnh");
                    lvi.SubItems.Add(FormatBytes(it.Size));
                    lvi.SubItems.Add(it.DurationMs > 0 ? TimeSpan.FromMilliseconds(it.DurationMs).ToString(@"mm\:ss") : "--");
                    _listView.Items.Add(lvi);
                }
                _listView.EndUpdate();

                string freeStr = res.FreeBytes > 0 ? FormatBytes(res.FreeBytes) : "--";
                UpdateCacheLabel($"Online • {res.State} • Trống: {freeStr} • {_items.Count} tệp");
                _lblDownloadStatus.Text = string.IsNullOrEmpty(res.Error)
                    ? $"Đã tải {_items.Count} tệp từ Camera Device."
                    : $"Cảnh báo Streamer: {res.Error}";
                _logEvent?.Invoke("MediaListLoaded", $"Count={_items.Count} State={res.State}");
            }
            catch (Exception ex)
            {
                UpdateCacheLabel("Offline / Lỗi");
                _lblDownloadStatus.Text = "Lỗi kết nối Gallery: " + ex.Message;
                _logEvent?.Invoke("NetworkError", "Gallery /film/list: " + ex.Message);
            }
            finally
            {
                _btnRefresh.Enabled = true;
            }
        }

        private async Task OnSelectionChangedAsync()
        {
            var item = SelectedItem();
            if (item == null) return;
            string cachedPath = _cache.GetPathForKey(item.Id + "_" + item.Name);
            bool hasLocal = File.Exists(cachedPath);
            _lblItemDetail.Text = $"{item.Name} ({FormatBytes(item.Size)}) | ETag: {item.Etag} | Cache PC: {(hasLocal ? "Đã tải" : "Chưa tải")}";

            try
            {
                byte[] thumb = await _client.GetThumbnailAsync(BaseUrl, FilmKey, item.Id, CancellationToken.None);
                if (thumb != null && thumb.Length > 0)
                {
                    using (var ms = new MemoryStream(thumb))
                    {
                        var img = Image.FromStream(ms);
                        var old = _pbPreview.Image;
                        _pbPreview.Image = new Bitmap(img);
                        old?.Dispose();
                    }
                }
            }
            catch { }
        }

        private async Task DownloadSelectedAsync()
        {
            var item = SelectedItem();
            if (item == null)
            {
                _lblDownloadStatus.Text = "Hãy chọn 1 tệp trong danh sách trước khi tải.";
                return;
            }

            _downloadCts?.Cancel();
            _downloadCts = new CancellationTokenSource();
            _btnDownload.Enabled = false;
            _btnCancelDownload.Enabled = true;
            _progressBar.Value = 0;

            string dest = _cache.GetPathForKey(item.Id + "_" + item.Name);
            long throttle = _chkThrottle.Checked ? 1024L * 1024L : 0L;

            var progress = new Progress<(long received, long total, string status)>(p =>
            {
                int pct = p.total > 0 ? (int)Math.Min(100, (p.received * 100L) / p.total) : 0;
                _progressBar.Value = pct;
                _lblDownloadStatus.Text = $"{p.status} ({FormatBytes(p.received)} / {FormatBytes(p.total)} - {pct}%)";
            });

            try
            {
                await _client.DownloadWithResumeAsync(BaseUrl, FilmKey, item, dest, throttle, progress, _downloadCts.Token);
                _cache.Touch(dest);
                _cache.EnforceQuota(dest);
                UpdateCacheLabel("Online • Đã tải xong");
                _lblItemDetail.Text = $"{item.Name} ({FormatBytes(item.Size)}) | Cache PC: ĐÃ TẢI ({dest})";
                _logEvent?.Invoke("MediaDownloaded", $"{item.Name} ({item.Size} B)");
            }
            catch (OperationCanceledException)
            {
                _lblDownloadStatus.Text = "Đã tạm dừng tải (.part được giữ lại để Resume lần sau).";
            }
            catch (Exception ex)
            {
                _lblDownloadStatus.Text = "Lỗi tải tệp: " + ex.Message;
                _logEvent?.Invoke("NetworkError", "Download failed: " + ex.Message);
            }
            finally
            {
                _btnDownload.Enabled = true;
                _btnCancelDownload.Enabled = false;
            }
        }

        private void OpenSelectedLocalFile()
        {
            var item = SelectedItem();
            if (item == null) return;
            string dest = _cache.GetPathForKey(item.Id + "_" + item.Name);
            if (!File.Exists(dest))
            {
                _lblDownloadStatus.Text = "Tệp chưa có trong cache PC. Hãy bấm 'Tải / Resume' trước.";
                return;
            }
            _cache.Touch(dest);
            try { Process.Start(new ProcessStartInfo(dest) { UseShellExecute = true }); }
            catch (Exception ex) { _lblDownloadStatus.Text = "Không mở được file: " + ex.Message; }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024.0)).ToString("F2", CultureInfo.InvariantCulture) + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("F2", CultureInfo.InvariantCulture) + " GB";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _downloadCts?.Cancel();
                _downloadCts?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
