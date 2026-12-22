using System.Net;
using System.Text.Json;
using Gateway.Core.Acs;
using Gateway.Server.Options;
using Microsoft.Extensions.Options;

namespace Gateway.Server.Services;

public sealed record AcsMapAgv(
    string Ip, string Name, string AgvCode, string AgvId, string AcsKey,
    string Area, string Product, string AgvType, string StatusCode,
    string StatusLabel, decimal? BatteryPercent, DateTimeOffset UpdatedAt);

/// <summary>Combines ACS map agv-info with the tape AGV status API.</summary>
public sealed class AcsMapInventoryService : BackgroundService
{
    readonly AcsMapInventoryOptions _opt;
    readonly AcsRestPublisher _http;
    readonly AgvRegistry _registry;
    readonly ILogger<AcsMapInventoryService> _log;
    readonly object _lock = new();
    IReadOnlyList<AcsMapAgv> _items = [];
    string _lastResult = "아직 받지 않음";
    DateTimeOffset? _lastOk;
    public event Action? Changed;
    public IReadOnlyList<AcsMapAgv> Snapshot { get { lock (_lock) return _items.ToArray(); } }
    /// <summary>관리자용 자세한 결과 (서버 주소가 들어갈 수 있음 — 설정 화면에서만)</summary>
    public string LastResult { get { lock (_lock) return _lastResult; } }
    bool _lastFailed;
    public bool LastFailed { get { lock (_lock) return _lastFailed; } }
    /// <summary>일반 화면용 결과 — 서버 주소를 넣지 않는다</summary>
    public string PublicResult
    {
        get { lock (_lock) return _lastFailed ? "ACS 목록 받기 실패" + (_items.Count > 0 ? " · 마지막으로 받은 목록 표시 중" : "") : _lastOk is null ? "ACS 응답 대기 중" : $"정상 · TAPE AGV {_items.Count}대"; }
    }
    public DateTimeOffset? LastOk { get { lock (_lock) return _lastOk; } }
    /// <summary>설정 Enabled 이거나 화면에서 서버 IP 를 넣었으면 주기적으로 받아옴</summary>
    public bool Enabled => _opt.Enabled || ServerAddress is not null;

    readonly string? _serverFile;
    AcsServerAddress? _server;
    CancellationTokenSource _wake = new();
    /// <summary>화면에서 입력한 ACS 서버 주소. null 이면 설정(AcsMapInventory.BaseUrl) 그대로</summary>
    public AcsServerAddress? ServerAddress { get { lock (_lock) return _server; } }
    /// <summary>지금 쓰는 지도 API(subareas·agv-info) 베이스</summary>
    public string EffectiveBaseUrl { get { var s = ServerAddress; return s is null ? _opt.BaseUrl : s.ApplyTo(_opt.BaseUrl); } }
    /// <summary>지금 쓰는 TAPE 상태 API 베이스. TapeBaseUrl 이 비었으면 지도 API 와 같음, 있으면 호스트만 바꾸고 포트는 설정 그대로</summary>
    public string EffectiveTapeBaseUrl
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_opt.TapeBaseUrl)) return EffectiveBaseUrl;
            var s = ServerAddress;
            return s is null ? _opt.TapeBaseUrl : s.ApplyTo(_opt.TapeBaseUrl, withPort: false);
        }
    }
    public string ConfiguredBaseUrl => _opt.BaseUrl;

    public AcsMapInventoryService(IOptions<AcsMapInventoryOptions> options, AcsRestPublisher http, AgvRegistry registry, ILogger<AcsMapInventoryService> log, IOptions<GatewayOptions>? gateway = null)
    {
        _opt = options.Value; _http = http; _registry = registry; _log = log;
        if (gateway?.Value.DataDir is { Length: > 0 } dir)
        {
            _serverFile = Path.Combine(dir, "acs_server.json");
            _server = AcsServerAddress.Load(_serverFile);
        }
    }

    /// <summary>화면에서 서버 IP 입력. 비우면 설정값으로 돌아감. 파일에 저장해 재시작 뒤에도 유지하고 바로 다시 받아오게 깨움</summary>
    public string? SetServerAddress(string? input)
    {
        if (!AcsServerAddress.TryParse(input, out var address, out var error)) return error;
        if (_serverFile is not null)
        {
            try { AcsServerAddress.Save(_serverFile, address); }
            catch (Exception e) { _log.LogWarning(e, "ACS server address save failed"); return "저장 실패: " + e.Message; }
        }
        CancellationTokenSource old;
        lock (_lock)
        {
            // 다른 서버의 목록이 남아 있으면 헷갈리므로 주소가 바뀌면 비우고 새로 받음
            if (!Equals(_server, address)) { _items = []; _lastOk = null; }
            _server = address; old = _wake; _wake = new();
            _lastFailed = false;
            _lastResult = Enabled ? $"{EffectiveBaseUrl} 에서 받는 중…" : Off;
        }
        _log.LogInformation("ACS map server address set to {Address}", address?.ToString() ?? "(config)");
        try { old.Cancel(); } catch { }
        try { Changed?.Invoke(); } catch { }
        return null;
    }

    const string Off = "사용 안 함 (ACS 서버 IP 미설정)";

    AcsRestSettings Settings(string path, string baseUrl) => new(baseUrl, path, "GET", _opt.AuthType, _opt.AuthValue, _opt.ApiKeyHeader, _opt.TimeoutMs);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled) SetResult(Off, failed: false);
        while (!stoppingToken.IsCancellationRequested)
        {
            CancellationToken wake;
            lock (_lock) wake = _wake.Token;
            if (Enabled)
            {
                try { await RefreshAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception e) { _log.LogWarning(e, "ACS map inventory refresh failed"); SetResult("실패: " + e.Message); }
            }
            // 주기만큼 기다리되, 서버 IP 를 바꾸면 바로 깨어 새 주소로 받아옴
            using var both = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, wake);
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_opt.IntervalSec, 10, 3600)), both.Token); }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>화면 버튼용: 예외(응답이 JSON 이 아님 등)도 실패 결과로 남긴다</summary>
    public async Task RefreshSafeAsync()
    {
        try { await RefreshAsync(); }
        catch (Exception e) { _log.LogWarning(e, "ACS map inventory refresh failed"); SetResult("실패: " + e.Message); }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var server = ServerAddress;
        var baseUrl = EffectiveBaseUrl;
        var tapeBaseUrl = EffectiveTapeBaseUrl;
        var subareas = await _http.GetAsync(Settings(_opt.SubareasPath, baseUrl), ct);
        if (!subareas.Ok) { SetResult("구역 코드(subareas) 받기 실패: " + subareas); return; }
        var codes = new HashSet<string>(StringComparer.Ordinal);
        using (var doc = JsonDocument.Parse(subareas.Body))
        {
            var root = UnwrapArray(doc.RootElement);
            if (root.ValueKind != JsonValueKind.Array) { SetResult("subareas 응답이 배열이 아님"); return; }
            foreach (var row in root.EnumerateArray())
                if (row.ValueKind == JsonValueKind.Object)
                {
                    var code = First(row, "code", "subareaCode", "areaCode");
                    if (!string.IsNullOrWhiteSpace(code)) codes.Add(code);
                }
        }
        if (codes.Count == 0) { SetResult("subareas 목록이 비어 있음 — 기존 목록 유지"); return; }

        var query = string.Join("&", codes.OrderBy(x => x, StringComparer.Ordinal)
            .Select(x => Uri.EscapeDataString("subareaCode[]") + "=" + Uri.EscapeDataString(x)));
        var path = _opt.AgvInfoPath + (_opt.AgvInfoPath.Contains('?') ? "&" : "?") + query;
        var response = await _http.GetAsync(Settings(path, baseUrl), ct);
        if (!response.Ok) { SetResult("AGV 목록(agv-info) 받기 실패: " + response); return; }

        var mapRows = new List<JsonElement>();
        using (var doc = JsonDocument.Parse(response.Body))
        {
            var root = UnwrapArray(doc.RootElement);
            if (root.ValueKind != JsonValueKind.Array) { SetResult("agv-info 응답이 배열이 아님 — 기존 목록 유지"); return; }
            mapRows.AddRange(root.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => x.Clone()));
        }

        // The second API provides live tape/status fields. Its path may include query parameters.
        var tapeResponse = await _http.GetAsync(Settings(_opt.TapePath, tapeBaseUrl), ct);
        if (!tapeResponse.Ok) { SetResult("TAPE AGV 상태 받기 실패: " + tapeResponse); return; }
        var tapeRows = new List<JsonElement>();
        using (var doc = JsonDocument.Parse(tapeResponse.Body))
        {
            var root = UnwrapArray(doc.RootElement);
            if (root.ValueKind != JsonValueKind.Array) { SetResult("TAPE 상태 API 응답이 배열이 아님 — 기존 목록 유지"); return; }
            tapeRows.AddRange(root.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => x.Clone()));
        }

        var tapeById = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in tapeRows)
        {
            var id = First(row, _opt.TapeAgvIdField, "agvid", "agvId", "agvCode", "agvdode", "agvcode");
            if (!string.IsNullOrWhiteSpace(id)) tapeById[id] = row;
        }

        var parsed = new List<AcsMapAgv>();
        foreach (var row in mapRows)
        {
            var type = First(row, "agvType");
            if (!type.Equals("TAPE", StringComparison.OrdinalIgnoreCase)) continue;
            var code = First(row, "agvCode", "agvdode", "agvcode");
            var id = First(row, "agvId", "agvid", "agvCode", "agvdode", "agvcode");
            tapeById.TryGetValue(id, out var live);
            var hasLive = live.ValueKind == JsonValueKind.Object;
            var ip = First(row, "agvOpcUrl").Trim();
            if (!IPAddress.TryParse(ip, out _)) ip = "";
            var status = hasLive ? First(live, _opt.TapeStatusField, "status") : "";
            var batteryText = hasLive ? First(live, _opt.TapeBatteryField, "battery", "battery_level", "batteryLevel") : "";
            decimal? battery = decimal.TryParse(batteryText, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var b) ? Math.Clamp(b, 0m, 100m) : null;
            parsed.Add(new AcsMapAgv(
                ip, First(row, "agvName", "agvCode"), code, id,
                hasLive ? First(live, "ACS_KEY", "acsKey", "acs_key") : "",
                hasLive ? First(live, "area", "areaCode") : First(row, "areaCode"),
                First(row, "product"),
                type, status, ResolveStatus(status), battery, DateTimeOffset.UtcNow));
        }

        var duplicates = parsed.Where(x => x.AgvId.Length > 0).GroupBy(x => x.AgvId, StringComparer.OrdinalIgnoreCase).Count(g => g.Count() > 1);
        lock (_lock)
        {
            if (!Equals(server, _server)) return;   // 조회 중에 서버 IP 가 바뀜 — 옛 서버 결과는 버림
            _items = parsed.GroupBy(x => x.AgvId.Length > 0 ? x.AgvId : x.AgvCode, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First()).OrderBy(x => x.Product).ThenBy(x => x.Name).ThenBy(x => x.AgvId).ToArray();
            _lastOk = DateTimeOffset.UtcNow; _lastFailed = false;
            _lastResult = $"정상 · TAPE {_items.Count}대 · 상태 데이터 {tapeById.Count}건" + (duplicates > 0 ? $" · 중복 ID {duplicates}개" : "");
        }
        try { Changed?.Invoke(); } catch { }
    }

    string ResolveStatus(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "상태 미수신";
        foreach (var pair in _opt.StatusLabels)
            if (string.Equals(pair.Key, code, StringComparison.OrdinalIgnoreCase)) return Korean(pair.Value);
        return $"알 수 없는 상태 ({code})";
    }

    /// <summary>예전 기본값(영문 약어)이 남은 appsettings.json 도 한글로 보이게. 현장에서 따로 정한 이름은 그대로</summary>
    static string Korean(string label) => label.ToLowerInvariant() switch { "offline" => "오프라인", "stop" => "정지", "run" => "운행 중", "err" => "오류", _ => label };

    static JsonElement UnwrapArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var name in new[] { "data", "items", "result", "list" })
                if (root.TryGetProperty(name, out var value))
                {
                    if (value.ValueKind == JsonValueKind.Array) return value;
                    if (value.ValueKind == JsonValueKind.Object)
                        foreach (var nested in new[] { "data", "items", "list" })
                            if (value.TryGetProperty(nested, out var arr) && arr.ValueKind == JsonValueKind.Array) return arr;
                }
        return root;
    }

    static string First(JsonElement row, params string[] names)
    {
        foreach (var name in names)
        {
            if (row.ValueKind != JsonValueKind.Object) return "";
            foreach (var prop in row.EnumerateObject())
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    return prop.Value.ValueKind switch
                    {
                        JsonValueKind.String => prop.Value.GetString() ?? "",
                        JsonValueKind.Number => prop.Value.GetRawText(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => ""
                    };
        }
        return "";
    }

    void SetResult(string value, bool failed = true)
    {
        lock (_lock) { _lastResult = value; _lastFailed = failed; }
        try { Changed?.Invoke(); } catch { }
    }

    public bool IsConnected(AcsMapAgv agv, int offlineAfterSec)
    {
        if (string.IsNullOrWhiteSpace(agv.Ip)) return false;
        var state = _registry.Snapshot();
        return state.Any(s => s.EndPoint is not null
            && IPAddress.TryParse(agv.Ip, out var expected)
            && s.EndPoint.Address.Equals(expected)
            && s.Online(offlineAfterSec));
    }
}
