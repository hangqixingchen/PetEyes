using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PetEyes;

internal sealed class Conn : IDisposable
{
    private readonly NetworkStream _ns;
    private bool _chunked;

    public Conn(NetworkStream ns) => _ns = ns;

    public async Task WriteHeadAsync(int status, string reason, string contentType, bool chunked, long? contentLength = null)
    {
        _chunked = chunked;
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {status} {reason}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Connection: close\r\n");
        if (chunked) sb.Append("Transfer-Encoding: chunked\r\n");
        else sb.Append($"Content-Length: {contentLength ?? 0}\r\n");
        sb.Append("\r\n");
        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        await _ns.WriteAsync(bytes);
        await _ns.FlushAsync();
    }

    public async Task WriteChunkBytesAsync(byte[] data)
    {
        var head = Encoding.ASCII.GetBytes($"{data.Length:X}\r\n");
        await _ns.WriteAsync(head);
        await _ns.WriteAsync(data);
        await _ns.WriteAsync(new byte[] { 13, 10 });
        await _ns.FlushAsync();
    }

    public Task WriteRawAsync(string s) => WriteChunkBytesAsync(Encoding.UTF8.GetBytes(s));

    public Task WriteSseAsync(string json) => WriteRawAsync("data: " + json + "\n\n");

    public async Task FinishChunkedAsync()
    {
        if (!_chunked) return;
        await _ns.WriteAsync(Encoding.ASCII.GetBytes("0\r\n\r\n"));
        await _ns.FlushAsync();
    }

    public async Task WriteJsonAsync(int status, string reason, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        await WriteHeadAsync(status, reason, "application/json; charset=utf-8", chunked: false, contentLength: bytes.Length);
        await _ns.WriteAsync(bytes);
        await _ns.FlushAsync();
    }

    public async Task CompleteAsync()
    {
        try { await FinishChunkedAsync(); } catch { }
    }

    public void Dispose()
    {
        try { _ns.Dispose(); } catch { }
    }
}

internal sealed class HttpProxy
{
    private readonly Config _cfg;
    private readonly ActivityMonitor _monitor;
    private readonly Ledger _ledger;
    private readonly HttpClient _http;
    private readonly SessionState _session = new();
    private readonly string _apiKey;
    private readonly ProactiveService _proactive;
    private TcpListener? _listener;

    public bool Paused { get; set; }

    /// <summary>给托盘用：直接跑一次主动问候（不经过 HTTP）。</summary>
    public Task<ProactiveService.Result> RunProactiveAsync(bool force) => _proactive.RunAsync(force, null);

    /// <summary>给托盘用：清理截图 + 记忆压缩。</summary>
    public Task<System.Text.Json.Nodes.JsonObject> RunMaintenanceAsync(bool force) =>
        Maintenance.RunAsync(_cfg, _http, _apiKey, force);

    public Config CurrentConfig => _cfg;
    public int Port => _cfg.Port;
    public string KeyMasked => _apiKey.Length <= 8 ? "***" : _apiKey[..4] + "…" + _apiKey[^3..];

    public HttpProxy(Config cfg, ActivityMonitor monitor, Ledger ledger)
    {
        _cfg = cfg;
        _monitor = monitor;
        _ledger = ledger;
        _apiKey = cfg.ResolveApiKey();
        // 明确不走系统代理：桌宠在本地跑，直连上游最稳；需要代理的用户可在 config.json 里改 UpstreamBaseUrl。
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) };
        _proactive = new ProactiveService(cfg, monitor, ledger, _http, _apiKey);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _listener = new TcpListener(IPAddress.Loopback, _cfg.Port);
        _listener.Start();
        Log.Info($"监听 http://127.0.0.1:{_cfg.Port}/v1  →  {_cfg.UpstreamBaseUrl}{_cfg.UpstreamChatPath}");
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Warn("accept 失败：" + ex.Message); continue; }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    public void Stop()
    {
        try { _listener?.Stop(); } catch { }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using var _ = client;
        await using var ns = client.GetStream();
        using var conn = new Conn(ns);
        try
        {
            var (method, path, headers, body) = await ReadRequestAsync(ns);
            Log.Info($"{method} {path}" + (body.Length > 0 ? $"  {body.Length}B" : ""));

            if (method == "GET" && path.StartsWith("/health", StringComparison.OrdinalIgnoreCase))
            {
                await conn.WriteJsonAsync(200, "OK", HealthJson());
                return;
            }

            if (method == "GET" && path.StartsWith("/", StringComparison.Ordinal) && path == "/")
            {
                var page = $"PetEyes Proxy 正在运行（端口 {_cfg.Port}）。把模组的 API 地址指向 http://127.0.0.1:{_cfg.Port}/v1";
                await conn.WriteHeadAsync(200, "OK", "text/plain; charset=utf-8", chunked: false, page.Length);
                await ns.WriteAsync(Encoding.UTF8.GetBytes(page));
                return;
            }

            if (method == "GET" && path.StartsWith("/debug/look", StringComparison.OrdinalIgnoreCase))
            {
                var shot = ScreenCapture.Capture(_monitor, _cfg, out var note);
                var act0 = _monitor.GetSnapshot();
                var last0 = _monitor.LastForeign;
                var info = new JsonObject
                {
                    ["foreground"] = act0.Process,
                    ["title"] = act0.Title,
                    ["self"] = act0.IsSelf,
                    ["lastForeign"] = last0?.Process ?? "",
                    ["lastForeignTitle"] = last0?.Title ?? "",
                    ["ok"] = shot is not null,
                    ["note"] = note
                };
                if (shot is not null)
                {
                    var lookPath = Path.Combine(_cfg.DataDir, "look.jpg");
                    await File.WriteAllBytesAsync(lookPath, shot.Jpeg);
                    info["source"] = shot.Source;
                    info["width"] = shot.Width;
                    info["height"] = shot.Height;
                    info["kb"] = shot.Jpeg.Length / 1024;
                    info["file"] = lookPath;
                }
                await conn.WriteJsonAsync(200, "OK", info.ToJsonString());
                return;
            }

            if (method == "GET" && path.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                await HandleModelsAsync(conn);
                return;
            }

            if (method == "POST" && path.StartsWith("/v1/eyes/", StringComparison.OrdinalIgnoreCase))
            {
                await HandleEyesAsync(conn, path, body);
                return;
            }

            if (method == "POST" && path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                await HandleChatAsync(conn, body);
                return;
            }

            await conn.WriteJsonAsync(404, "Not Found", "{\"error\":{\"message\":\"PetEyes Proxy: 未知路径 " + path + "\"}}");
        }
        catch (Exception ex)
        {
            Log.Error("处理请求失败：" + ex);
            try
            {
                await conn.WriteJsonAsync(500, "Internal Server Error",
                    "{\"error\":{\"message\":\"PetEyes Proxy 内部错误: " + JsonEscape(ex.Message) + "\"}}");
            }
            catch { }
        }
    }

    /// <summary>插件侧接口：主动问候 / 记忆维护 / 清理。</summary>
    private async Task HandleEyesAsync(Conn conn, string path, byte[] bodyBytes)
    {
        JsonObject body = new();
        if (bodyBytes.Length > 0)
        {
            try { body = JsonNode.Parse(Encoding.UTF8.GetString(bodyBytes))?.AsObject() ?? new JsonObject(); }
            catch { }
        }
        var force = body["force"]?.GetValue<bool>() ?? false;

        try
        {
            if (path.EndsWith("/proactive", StringComparison.OrdinalIgnoreCase))
            {
                var state = body["state"] as JsonObject;
                var r = await _proactive.RunAsync(force, state);
                var json = new JsonObject
                {
                    ["speak"] = r.Speak,
                    ["text"] = r.Text,
                    ["reason"] = r.Reason,
                    ["cost"] = Math.Round(r.Cost, 6)
                };
                await conn.WriteJsonAsync(200, "OK", json.ToJsonString());
                return;
            }

            if (path.EndsWith("/maintenance", StringComparison.OrdinalIgnoreCase))
            {
                var r = await Maintenance.RunAsync(_cfg, _http, _apiKey, force, body["path"]?.GetValue<string>());
                await conn.WriteJsonAsync(200, "OK", r.ToJsonString());
                return;
            }

            if (path.EndsWith("/cleanup", StringComparison.OrdinalIgnoreCase))
            {
                var json = new JsonObject { ["cleanup"] = Maintenance.CleanupImages(_cfg) };
                await conn.WriteJsonAsync(200, "OK", json.ToJsonString());
                return;
            }

            if (path.EndsWith("/status", StringComparison.OrdinalIgnoreCase))
            {
                var snap = _ledger.Snapshot();
                var json = new JsonObject
                {
                    ["ok"] = true,
                    ["paused"] = Paused,
                    ["spentToday"] = Math.Round(snap.SpentToday, 5),
                    ["budget"] = _cfg.Budget.DailyYuan,
                    ["requests"] = snap.Requests,
                    ["searches"] = snap.Searches
                };
                await conn.WriteJsonAsync(200, "OK", json.ToJsonString());
                return;
            }

            await conn.WriteJsonAsync(404, "Not Found", "{\"error\":{\"message\":\"未知的 eyes 接口\"}}");
        }
        catch (Exception ex)
        {
            Log.Error("eyes 接口失败：" + ex);
            await conn.WriteJsonAsync(500, "Internal Server Error",
                "{\"error\":{\"message\":\"" + JsonEscape(ex.GetBaseException().Message) + "\"}}");
        }
    }

    private async Task HandleChatAsync(Conn conn, byte[] bodyBytes)
    {
        var body = Encoding.UTF8.GetString(bodyBytes);
        var peak = Util.IsPeakNow();
        var outcome = await Rewriter.BuildAsync(body, _cfg, _monitor, _ledger, _session, Paused, _http, _apiKey);
        var started = DateTime.Now;

        var (status, errorBody) = await ForwardAsync(conn, outcome, peak);
        if (status == 0)
        {
            Log.Info($"完成 用时 {(DateTime.Now - started).TotalMilliseconds:0}ms  丢弃历史={outcome.DroppedMessages} 摘工具={outcome.DroppedTools}  {outcome.Note}");
            try { Maintenance.CleanupImages(_cfg); } catch { }
            return;
        }

        // 400 且带了图：很可能是模型/接口不支持图片，去掉图重试一次
        if (status == 400 && outcome.WithImage)
        {
            Log.Warn("上游 400，去掉图片重试一次");
            var noImage = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(_cfg))!;
            noImage.Screen.Mode = "never";
            var retry = await Rewriter.BuildAsync(body, noImage, _monitor, _ledger, _session, Paused, _http, _apiKey);
            retry.Note += " （400 后去图重试）";
            var (s2, e2) = await ForwardAsync(conn, retry, peak);
            if (s2 == 0) return;
            await conn.WriteJsonAsync(s2, "Upstream Error", e2);
            return;
        }

        if (status != 200)
        {
            Log.Warn($"上游返回 {status}: {Util.Truncate(errorBody, 300)}");
            await conn.WriteJsonAsync(status, "Upstream Error", errorBody);
            return;
        }

        Log.Info($"完成 用时 {(DateTime.Now - started).TotalMilliseconds:0}ms  丢弃历史={outcome.DroppedMessages} 摘工具={outcome.DroppedTools}  {outcome.Note}");
    }

    /// <summary>转发。返回 (0,_) 表示已经完整写过响应；(status,body) 表示需要调用方写错误。</summary>
    private async Task<(int status, string body)> ForwardAsync(Conn conn, RewriteOutcome outcome, bool peak)
    {
        var streaming = outcome.UpstreamJson.Contains("\"stream\":true", StringComparison.Ordinal);
        using var req = new HttpRequestMessage(HttpMethod.Post, _cfg.UpstreamBaseUrl.TrimEnd('/') + _cfg.UpstreamChatPath);
        req.Content = new StringContent(outcome.UpstreamJson, Encoding.UTF8, "application/json");
        if (!string.IsNullOrEmpty(_apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        }
        catch (Exception ex)
        {
            Log.Error("上游连接失败：" + ex.Message + " | " + ex.InnerException?.Message);
            await conn.WriteJsonAsync(502, "Bad Gateway",
                "{\"error\":{\"message\":\"PetEyes Proxy 连不上上游: " + JsonEscape(ex.GetBaseException().Message) + "\"}}");
            return (0, "");
        }

        using (resp)
        {
            var code = (int)resp.StatusCode;
            if (code != 200)
            {
                var err = await resp.Content.ReadAsStringAsync();
                return (code, err);
            }

            if (!streaming)
            {
                var json = await resp.Content.ReadAsStringAsync();
                var usage = new UsageInfo();
                var reply = "";
                try
                {
                    var node = JsonNode.Parse(json)!.AsObject();
                    if (node["usage"] is JsonObject u) Relay.ReadUsage(u, usage);
                    reply = node["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
                }
                catch { }
                Record(usage, outcome, peak, reply);
                await conn.WriteJsonAsync(200, "OK", json);
                return (0, "");
            }

            await conn.WriteHeadAsync(200, "OK", "text/event-stream; charset=utf-8", chunked: true);
            await using var stream = await resp.Content.ReadAsStreamAsync();
            var (relayUsage, text) = await Relay.StreamAsync(stream, conn, _cfg.Search.AppendCitations, outcome.Sources);
            await conn.FinishChunkedAsync();

            _session.LastTurnHadImage = outcome.WithImage;
            _session.LastReply = text;

            if (!relayUsage.HasUsage)
            {
                relayUsage.Prompt = outcome.EstimatedInputTokens;
                relayUsage.Completion = Util.EstimateTokens(text);
                relayUsage.CacheMiss = relayUsage.Prompt;
            }
            if (!relayUsage.Searched && outcome.WithSearch) relayUsage.Searched = true;

            Record(relayUsage, outcome, peak, text);
            return (0, "");
        }
    }

    private void Record(UsageInfo usage, RewriteOutcome outcome, bool peak, string reply)
    {
        var cost = usage.Cost(peak, _cfg.Prices);
        if (usage.Searched || outcome.WithSearch) cost += _cfg.Search.UnitCost;   // Search API 按次计费
        _ledger.Record(usage.Prompt, usage.Completion, usage.CacheHit, cost, usage.Searched || outcome.WithSearch);
        Log.Info($"计费 {(peak ? "高峰" : "空闲")} in={usage.Prompt}(hit={usage.CacheHit}) out={usage.Completion} " +
                 $"¥{cost:0.00000} 图={outcome.WithImage} 搜={usage.Searched || outcome.WithSearch} 来源={outcome.Sources.Count} 回复={Util.Truncate(reply.Replace("\n", " "), 60)}");
    }

    private async Task HandleModelsAsync(Conn conn)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _cfg.UpstreamBaseUrl.TrimEnd('/') + _cfg.UpstreamModelsPath);
            if (!string.IsNullOrEmpty(_apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            using var resp = await _http.SendAsync(req);
            var txt = await resp.Content.ReadAsStringAsync();
            await conn.WriteJsonAsync((int)resp.StatusCode, "OK", txt);
        }
        catch (Exception ex)
        {
            await conn.WriteJsonAsync(502, "Bad Gateway",
                "{\"error\":{\"message\":\"模型列表获取失败: " + JsonEscape(ex.Message) + "\"}}");
        }
    }

    private string HealthJson()
    {
        var snap = _ledger.Snapshot();
        var act = _monitor.GetSnapshot();
        var obj = new JsonObject
        {
            ["ok"] = true,
            ["paused"] = Paused,
            ["port"] = _cfg.Port,
            ["peak"] = Util.IsPeakNow(),
            ["today"] = new JsonObject
            {
                ["spent"] = Math.Round(snap.SpentToday, 5),
                ["budget"] = _cfg.Budget.DailyYuan,
                ["requests"] = snap.Requests,
                ["searches"] = snap.Searches,
                ["tokensIn"] = snap.TokensIn,
                ["tokensOut"] = snap.TokensOut
            },
            ["activity"] = new JsonObject
            {
                ["process"] = act.Process,
                ["title"] = act.Title,
                ["self"] = act.IsSelf,
                ["sensitive"] = act.Sensitive,
                ["dwellSec"] = (int)act.Dwell.TotalSeconds,
                ["idleSec"] = (int)act.IdleSeconds
            }
        };
        return obj.ToJsonString();
    }

    private static string JsonEscape(string s) => JsonSerializer.Serialize(s)[1..^1];

    private static async Task<(string method, string path, Dictionary<string, string> headers, byte[] body)>
        ReadRequestAsync(NetworkStream ns)
    {
        var buffer = new MemoryStream();
        var buf = new byte[8192];
        int headerEnd = -1;
        while (true)
        {
            var n = await ns.ReadAsync(buf);
            if (n <= 0) throw new IOException("连接在请求头之前关闭");
            buffer.Write(buf, 0, n);
            headerEnd = FindHeaderEnd(buffer.GetBuffer(), (int)buffer.Length);
            if (headerEnd >= 0) break;
            if (buffer.Length > 64 * 1024) throw new IOException("请求头过大");
        }

        var all = buffer.GetBuffer();
        var headText = Encoding.UTF8.GetString(all, 0, headerEnd);
        var bodyStart = headerEnd + 4;

        var lines = headText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) throw new IOException("请求行为空");
        var parts = lines[0].Split(' ');
        var method = parts[0];
        var path = parts.Length > 1 ? parts[1] : "/";

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) break;
            var idx = lines[i].IndexOf(':');
            if (idx <= 0) continue;
            headers[lines[i][..idx].Trim()] = lines[i][(idx + 1)..].Trim();
        }

        if (headers.TryGetValue("Expect", out var expect) && expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            await ns.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"));
            await ns.FlushAsync();
        }

        var length = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var l) ? l : 0;
        var body = new byte[length];
        var preRead = (int)buffer.Length - bodyStart;
        if (preRead > length) preRead = length;
        if (preRead > 0) Buffer.BlockCopy(all, bodyStart, body, 0, preRead);

        var read = preRead;
        while (read < length)
        {
            var n = await ns.ReadAsync(body.AsMemory(read, length - read));
            if (n <= 0) break;
            read += n;
        }
        if (read != length) Array.Resize(ref body, read);

        return (method, path, headers, body);
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (var i = 0; i + 3 < length; i++)
        {
            if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                return i;
        }
        return -1;
    }
}
