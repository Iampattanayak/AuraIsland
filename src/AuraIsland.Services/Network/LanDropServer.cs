using System.Collections;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using AuraIsland.Core.Models;
using AuraIsland.Services.FileShelf;
using QRCoder;

namespace AuraIsland.Services.Network;

/// <summary>
/// Ephemeral local-WiFi HTTP file drop server with 16-byte cryptographic session token,
/// automatic 10-minute inactivity shutdown, and QRCoder matrix generation.
/// Tries HttpListener first and seamlessly falls back to a raw TcpListener HTTP/1.1 handler
/// when Windows non-admin URLACL restricts wildcard HttpListener prefixes.
/// </summary>
public sealed class LanDropServer : IDisposable
{
    public static readonly TimeSpan InactivityTimeout = TimeSpan.FromMinutes(10);

    private readonly FileShelfService _shelf;
    private readonly string _uploadDirectory;
    private readonly object _sync = new();

    private HttpListener? _httpListener;
    private TcpListener? _tcpFallback;
    private CancellationTokenSource? _cts;
    private Timer? _inactivityTimer;
    private DateTimeOffset _lastActivityUtc;

    public LanDropServer(FileShelfService shelf, string? uploadDirectory = null)
    {
        _shelf = shelf;
        _uploadDirectory = uploadDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "AuraIsland_Drop");
        Directory.CreateDirectory(_uploadDirectory);
    }

    public bool IsRunning { get; private set; }
    public string SessionToken { get; private set; } = string.Empty;
    public int Port { get; private set; }
    public string LanIpAddress { get; private set; } = "127.0.0.1";
    public long MaxUploadBytes { get; set; } = 100L * 1024 * 1024;
    public string ShareUrl => IsRunning ? $"http://{LanIpAddress}:{Port}/?token={SessionToken}" : string.Empty;

    public event Action? StateChanged;

    public bool Start()
    {
        lock (_sync)
        {
            if (IsRunning)
            {
                TouchActivity();
                return true;
            }

            LanIpAddress = GetPreferredLanIPv4();
            SessionToken = GenerateSessionToken();
            Port = FindAvailablePort();
            _cts = new CancellationTokenSource();
            _lastActivityUtc = DateTimeOffset.UtcNow;

            bool startedWithHttpListener = TryStartHttpListener();
            if (!startedWithHttpListener)
            {
                StartTcpFallbackListener();
            }

            IsRunning = true;
            _inactivityTimer = new Timer(CheckInactivity, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        }

        StateChanged?.Invoke();
        return true;
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!IsRunning)
            {
                return;
            }

            IsRunning = false;
            _inactivityTimer?.Dispose();
            _inactivityTimer = null;

            _cts?.Cancel();
            try { _httpListener?.Stop(); _httpListener?.Close(); } catch { }
            try { _tcpFallback?.Stop(); } catch { }
            _httpListener = null;
            _tcpFallback = null;
            _cts?.Dispose();
            _cts = null;
        }

        StateChanged?.Invoke();
    }

    public static string GenerateSessionToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(16);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public bool ValidateToken(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(SessionToken))
        {
            return false;
        }

        byte[] expected = Encoding.UTF8.GetBytes(SessionToken);
        byte[] actual = Encoding.UTF8.GetBytes(candidate.Trim());
        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public bool[,]? GenerateQrMatrix()
    {
        if (!IsRunning || string.IsNullOrEmpty(ShareUrl))
        {
            return null;
        }

        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(ShareUrl, QRCodeGenerator.ECCLevel.M);
        List<BitArray> matrix = data.ModuleMatrix;
        int size = matrix.Count;
        var grid = new bool[size, size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                grid[y, x] = matrix[y][x];
            }
        }
        return grid;
    }

    public static string GetPreferredLanIPv4()
    {
        try
        {
            var candidates = new List<(IPAddress Ip, int Score)>();
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (ni.NetworkInterfaceType is not (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet))
                {
                    continue;
                }

                string desc = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                if (desc.Contains("virtual") || desc.Contains("vmware") || desc.Contains("virtualbox") ||
                    desc.Contains("hyper-v") || desc.Contains("wsl") || desc.Contains("loopback") ||
                    desc.Contains("tunnel") || desc.Contains("tailscale") || desc.Contains("zerotier"))
                {
                    continue;
                }

                IPInterfaceProperties props = ni.GetIPProperties();
                bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);

                foreach (UnicastIPAddressInformation unicast in props.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(unicast.Address))
                    {
                        continue;
                    }

                    byte[] b = unicast.Address.GetAddressBytes();
                    bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                    int score = (hasGateway ? 100 : 0) + (isPrivate ? 50 : 10) + (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 20 : 10);
                    candidates.Add((unicast.Address, score));
                }
            }

            if (candidates.Count > 0)
            {
                return candidates.OrderByDescending(c => c.Score).First().Ip.ToString();
            }
        }
        catch
        {
        }

        return "127.0.0.1";
    }

    private bool TryStartHttpListener()
    {
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://+:{Port}/");
            listener.Start();
            _httpListener = listener;
            _ = AcceptHttpListenerLoopAsync(listener, _cts!.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void StartTcpFallbackListener()
    {
        var tcp = new TcpListener(IPAddress.Any, Port);
        tcp.Start();
        _tcpFallback = tcp;
        _ = AcceptTcpLoopAsync(tcp, _cts!.Token);
    }

    private async Task AcceptHttpListenerLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                HttpListenerContext ctx = await listener.GetContextAsync();
                _ = Task.Run(() => HandleHttpListenerContextAsync(ctx), ct);
            }
            catch
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task HandleHttpListenerContextAsync(HttpListenerContext ctx)
    {
        try
        {
            string? token = ctx.Request.QueryString["token"] ?? ctx.Request.Headers["X-Aura-Token"];
            if (!ValidateToken(token))
            {
                ctx.Response.StatusCode = 403;
                byte[] denied = Encoding.UTF8.GetBytes("Invalid or expired Aura Island session token.");
                await ctx.Response.OutputStream.WriteAsync(denied);
                ctx.Response.Close();
                return;
            }

            TouchActivity();
            string path = ctx.Request.Url?.AbsolutePath ?? "/";
            if (path.Contains("..", StringComparison.Ordinal))
            {
                ctx.Response.StatusCode = 400;
                ctx.Response.Close();
                return;
            }

            if (string.Equals(ctx.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(path, "/download", StringComparison.OrdinalIgnoreCase))
            {
                string? id = ctx.Request.QueryString["id"];
                FileShelfItem? item = _shelf.Items.FirstOrDefault(i => i.Id == id && !i.IsDirectory && File.Exists(i.FullPath));
                if (item is null)
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                    return;
                }

                ctx.Response.ContentType = "application/octet-stream";
                ctx.Response.AddHeader("Content-Disposition", $"attachment; filename=\"{Uri.EscapeDataString(item.FileName)}\"");
                ctx.Response.ContentLength64 = new FileInfo(item.FullPath).Length;
                await using FileStream fs = File.OpenRead(item.FullPath);
                await fs.CopyToAsync(ctx.Response.OutputStream);
                ctx.Response.Close();
                return;
            }

            if (string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(path, "/upload", StringComparison.OrdinalIgnoreCase))
            {
                if (ctx.Request.ContentLength64 > MaxUploadBytes)
                {
                    ctx.Response.StatusCode = 413;
                    byte[] tooLarge = Encoding.UTF8.GetBytes($"File exceeds {MaxUploadBytes / (1024 * 1024)} MB limit.");
                    await ctx.Response.OutputStream.WriteAsync(tooLarge);
                    ctx.Response.Close();
                    return;
                }

                if (!TryResolveSafeUploadPath(ctx.Request.Headers["X-File-Name"], out string destPath, out string? error))
                {
                    ctx.Response.StatusCode = 400;
                    byte[] bad = Encoding.UTF8.GetBytes(error ?? "Invalid filename.");
                    await ctx.Response.OutputStream.WriteAsync(bad);
                    ctx.Response.Close();
                    return;
                }

                bool withinLimit = await CopyStreamWithLimitAsync(ctx.Request.InputStream, destPath, MaxUploadBytes, CancellationToken.None);
                if (!withinLimit)
                {
                    try { File.Delete(destPath); } catch { }
                    ctx.Response.StatusCode = 413;
                    ctx.Response.Close();
                    return;
                }

                _shelf.AddPaths([destPath]);
                ctx.Response.StatusCode = 200;
                byte[] ok = Encoding.UTF8.GetBytes("OK");
                await ctx.Response.OutputStream.WriteAsync(ok);
                ctx.Response.Close();
                return;
            }

            byte[] html = Encoding.UTF8.GetBytes(BuildMobileHtml());
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.ContentLength64 = html.Length;
            await ctx.Response.OutputStream.WriteAsync(html);
            ctx.Response.Close();
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { }
        }
    }

    private async Task AcceptTcpLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleTcpClientAsync(client, ct), ct);
            }
            catch
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task HandleTcpClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        await using (NetworkStream stream = client.GetStream())
        {
            try
            {
                var headerBytes = new MemoryStream();
                byte[] buf = new byte[1];
                int match = 0;
                while (headerBytes.Length < 16384 && await stream.ReadAsync(buf, ct) == 1)
                {
                    headerBytes.WriteByte(buf[0]);
                    match = (match, buf[0]) switch
                    {
                        (0, (byte)'\r') => 1,
                        (1, (byte)'\n') => 2,
                        (2, (byte)'\r') => 3,
                        (3, (byte)'\n') => 4,
                        _ => 0
                    };
                    if (match == 4)
                    {
                        break;
                    }
                }

                string headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
                string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0)
                {
                    return;
                }

                string[] reqParts = lines[0].Split(' ');
                if (reqParts.Length < 2)
                {
                    return;
                }

                string method = reqParts[0];
                string rawTarget = reqParts[1];
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in lines.Skip(1))
                {
                    int colon = line.IndexOf(':');
                    if (colon > 0)
                    {
                        headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                    }
                }

                var uri = new Uri($"http://localhost{rawTarget}");
                var query = HttpUtility.ParseQueryString(uri.Query);
                string? token = query["token"] ?? (headers.TryGetValue("X-Aura-Token", out string? hdrTok) ? hdrTok : null);

                if (!ValidateToken(token))
                {
                    await WriteTcpTextResponseAsync(stream, "403 Forbidden", "text/plain", "Invalid or expired Aura Island session token.");
                    return;
                }

                TouchActivity();

                if (uri.AbsolutePath.Contains("..", StringComparison.Ordinal))
                {
                    await WriteTcpTextResponseAsync(stream, "400 Bad Request", "text/plain", "Invalid request path.");
                    return;
                }

                if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(uri.AbsolutePath, "/download", StringComparison.OrdinalIgnoreCase))
                {
                    string? id = query["id"];
                    FileShelfItem? item = _shelf.Items.FirstOrDefault(i => i.Id == id && !i.IsDirectory && File.Exists(i.FullPath));
                    if (item is null)
                    {
                        await WriteTcpTextResponseAsync(stream, "404 Not Found", "text/plain", "File not found.");
                        return;
                    }

                    long length = new FileInfo(item.FullPath).Length;
                    string respHeaders =
                        $"HTTP/1.1 200 OK\r\n" +
                        $"Content-Type: application/octet-stream\r\n" +
                        $"Content-Disposition: attachment; filename=\"{Uri.EscapeDataString(item.FileName)}\"\r\n" +
                        $"Content-Length: {length}\r\n" +
                        $"Connection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(respHeaders), ct);
                    await using FileStream fs = File.OpenRead(item.FullPath);
                    await fs.CopyToAsync(stream, ct);
                    return;
                }

                if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(uri.AbsolutePath, "/upload", StringComparison.OrdinalIgnoreCase))
                {
                    long contentLength = headers.TryGetValue("Content-Length", out string? clStr) && long.TryParse(clStr, out long cl) ? cl : 0;
                    if (contentLength < 0 || contentLength > MaxUploadBytes)
                    {
                        await WriteTcpTextResponseAsync(stream, "413 Payload Too Large", "text/plain", $"File exceeds {MaxUploadBytes / (1024 * 1024)} MB limit.");
                        return;
                    }

                    string? rawHdrName = headers.TryGetValue("X-File-Name", out string? fn) ? fn : null;
                    if (!TryResolveSafeUploadPath(rawHdrName, out string destPath, out string? error))
                    {
                        await WriteTcpTextResponseAsync(stream, "400 Bad Request", "text/plain", error ?? "Invalid filename.");
                        return;
                    }

                    await using (FileStream fs = File.Create(destPath))
                    {
                        byte[] copyBuf = new byte[16384];
                        long remaining = contentLength;
                        long written = 0;
                        while (remaining > 0)
                        {
                            int toRead = (int)Math.Min(copyBuf.Length, remaining);
                            int read = await stream.ReadAsync(copyBuf.AsMemory(0, toRead), ct);
                            if (read <= 0)
                            {
                                break;
                            }
                            written += read;
                            if (written > MaxUploadBytes)
                            {
                                fs.Close();
                                try { File.Delete(destPath); } catch { }
                                await WriteTcpTextResponseAsync(stream, "413 Payload Too Large", "text/plain", "Upload exceeded limit.");
                                return;
                            }
                            await fs.WriteAsync(copyBuf.AsMemory(0, read), ct);
                            remaining -= read;
                        }
                    }

                    _shelf.AddPaths([destPath]);
                    await WriteTcpTextResponseAsync(stream, "200 OK", "text/plain", "OK");
                    return;
                }

                await WriteTcpTextResponseAsync(stream, "200 OK", "text/html; charset=utf-8", BuildMobileHtml());
            }
            catch
            {
            }
        }
    }

    private static async Task WriteTcpTextResponseAsync(NetworkStream stream, string status, string contentType, string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        string hdr =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {bytes.Length}\r\n" +
            $"Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(hdr));
        await stream.WriteAsync(bytes);
    }

    private string BuildMobileHtml()
    {
        IReadOnlyList<FileShelfItem> items = _shelf.Items;
        var listHtml = new StringBuilder();
        foreach (FileShelfItem item in items.Where(i => !i.IsDirectory))
        {
            string safeName = HttpUtility.HtmlEncode(item.FileName);
            string sizeLabel = FormatBytes(item.SizeBytes);
            listHtml.Append($"""
                <a class="file-card" href="/download?id={item.Id}&token={SessionToken}">
                  <div>
                    <div class="fname">{safeName}</div>
                    <div class="fsize">{sizeLabel}</div>
                  </div>
                  <span class="dl-btn">Download</span>
                </a>
                """);
        }

        if (listHtml.Length == 0)
        {
            listHtml.Append("<div class='empty'>No files on PC shelf yet. Upload files from your phone below!</div>");
        }

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>Aura Island — LAN Drop</title>
              <style>
                body { margin: 0; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; background: #090b10; color: #f1f5f9; padding: 20px; }
                .wrap { max-width: 520px; margin: 0 auto; }
                h1 { font-size: 22px; margin: 0 0 4px; }
                .sub { color: #94a3b8; font-size: 13px; margin-bottom: 20px; }
                .section { background: #121722; border: 1px solid #1e293b; border-radius: 16px; padding: 16px; margin-bottom: 16px; }
                .file-card { display: flex; justify-content: space-between; align-items: center; padding: 12px; background: #1a2130; border-radius: 12px; text-decoration: none; color: inherit; margin-bottom: 10px; }
                .fname { font-weight: 600; font-size: 14px; word-break: break-all; }
                .fsize { font-size: 12px; color: #94a3b8; margin-top: 2px; }
                .dl-btn { background: #6366f1; color: #fff; font-size: 12px; font-weight: 600; padding: 7px 12px; border-radius: 999px; margin-left: 10px; }
                .empty { color: #94a3b8; font-size: 13px; text-align: center; padding: 12px; }
                .upload-btn { width: 100%; background: #10b981; color: #052e16; font-weight: 700; border: 0; border-radius: 12px; padding: 14px; font-size: 15px; cursor: pointer; margin-top: 10px; }
                input[type=file] { width: 100%; color: #cbd5e1; }
                #status { margin-top: 10px; font-size: 13px; color: #a5b4fc; }
              </style>
            </head>
            <body>
              <div class="wrap">
                <h1>Aura Island LAN Drop</h1>
                <div class="sub">Local Wi-Fi transfer • Zero cloud • Session expires after 10m idle</div>
                <div class="section">
                  <div style="font-weight:600;margin-bottom:10px;">Files from PC</div>
                  {{listHtml}}
                </div>
                <div class="section">
                  <div style="font-weight:600;margin-bottom:10px;">Send Photos / Files to PC</div>
                  <input id="picker" type="file" multiple />
                  <button class="upload-btn" onclick="uploadFiles()">Upload to PC File Shelf</button>
                  <div id="status"></div>
                </div>
              </div>
              <script>
                async function uploadFiles() {
                  const input = document.getElementById('picker');
                  const status = document.getElementById('status');
                  if (!input.files.length) { status.textContent = 'Select one or more files first.'; return; }
                  for (let i = 0; i < input.files.length; i++) {
                    const f = input.files[i];
                    status.textContent = `Uploading ${f.name} (${i+1}/${input.files.length})...`;
                    const resp = await fetch('/upload?token={{SessionToken}}', {
                      method: 'POST',
                      headers: { 'X-File-Name': encodeURIComponent(f.name), 'X-Aura-Token': '{{SessionToken}}' },
                      body: f
                    });
                    if (!resp.ok) { status.textContent = 'Upload failed.'; return; }
                  }
                  status.textContent = 'Sent to PC File Shelf!';
                  setTimeout(() => location.reload(), 600);
                }
              </script>
            </body>
            </html>
            """;
    }

    /// <summary>
    /// Validates and resolves an upload filename strictly inside the drop directory,
    /// rejecting path traversal (".."), directory separators, and rooted paths.
    /// </summary>
    public bool TryResolveSafeUploadPath(string? rawHeaderFileName, out string resolvedPath, out string? error)
    {
        resolvedPath = string.Empty;
        error = null;

        string decoded = string.IsNullOrWhiteSpace(rawHeaderFileName)
            ? $"upload_{DateTime.Now:HHmmss}.bin"
            : Uri.UnescapeDataString(rawHeaderFileName).Trim();

        if (decoded.Contains("..", StringComparison.Ordinal) ||
            decoded.Contains('/') ||
            decoded.Contains('\\') ||
            decoded.Contains(':') ||
            decoded.IndexOf('\0') >= 0)
        {
            error = "Path traversal or directory separator rejected.";
            return false;
        }

        string safeName = SanitizeFileName(decoded);
        string candidate = GetUniqueDestinationPath(safeName);

        string rootFull = Path.GetFullPath(_uploadDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candFull = Path.GetFullPath(candidate);
        if (!candFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            error = "Resolved upload path escapes drop directory.";
            return false;
        }

        resolvedPath = candFull;
        return true;
    }

    private static async Task<bool> CopyStreamWithLimitAsync(Stream input, string destPath, long maxBytes, CancellationToken ct)
    {
        await using FileStream fs = File.Create(destPath);
        byte[] buf = new byte[16384];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buf, ct)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                return false;
            }
            await fs.WriteAsync(buf.AsMemory(0, read), ct);
        }
        return true;
    }

    private string GetUniqueDestinationPath(string fileName)
    {
        string candidate = Path.Combine(_uploadDirectory, fileName);
        int idx = 1;
        while (File.Exists(candidate))
        {
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            candidate = Path.Combine(_uploadDirectory, $"{stem}_{idx}{ext}");
            idx++;
        }
        return candidate;
    }

    private static string SanitizeFileName(string name)
    {
        string clean = Path.GetFileName(name);
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            clean = clean.Replace(c, '_');
        }
        return string.IsNullOrWhiteSpace(clean) ? "upload.bin" : clean;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    private static int FindAvailablePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private void TouchActivity() => _lastActivityUtc = DateTimeOffset.UtcNow;

    private void CheckInactivity(object? state)
    {
        if (IsRunning && DateTimeOffset.UtcNow - _lastActivityUtc >= InactivityTimeout)
        {
            Stop();
        }
    }

    public void Dispose() => Stop();
}
