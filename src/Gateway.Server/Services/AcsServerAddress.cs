using System.Text.Json;

namespace Gateway.Server.Services;

/// <summary>
/// 화면에서 입력한 ACS 서버 주소. 설정(appsettings)의 BaseUrl 에서 호스트(와 적었으면 포트·http/https)만 바꿔 API 베이스로 쓴다.
/// 경로·쿼리는 설정 그대로 두고, TAPE API 처럼 같은 호스트의 다른 포트를 쓰는 주소는 호스트만 바꾼다.
/// </summary>
public sealed record AcsServerAddress(string Host, int? Port = null, string? Scheme = null)
{
    public override string ToString()
    {
        var host = Host.Contains(':') ? $"[{Host}]" : Host;   // IPv6
        var hostPort = Port is { } p ? $"{host}:{p}" : host;
        return Scheme is null ? hostPort : $"{Scheme}://{hostPort}";
    }

    /// <summary>"10.1.2.3", "10.1.2.3:8000", "http://10.1.2.3:8000", "acs-server" 를 받는다. 비었으면 null(설정값 사용)</summary>
    public static bool TryParse(string? input, out AcsServerAddress? address, out string error)
    {
        address = null; error = "";
        var text = (input ?? "").Trim().TrimEnd('/');
        if (text.Length == 0) return true;
        string? scheme = null;
        var sep = text.IndexOf("://", StringComparison.Ordinal);
        if (sep >= 0)
        {
            scheme = text[..sep].ToLowerInvariant();
            if (scheme is not ("http" or "https")) { error = "http:// 또는 https:// 만 쓸 수 있습니다"; return false; }
        }
        if (!Uri.TryCreate(scheme is null ? "http://" + text : text, UriKind.Absolute, out var uri)
            || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
        { error = "서버 IP 형식이 아닙니다 (예: 10.20.30.40 또는 10.20.30.40:8000, 경로 없이)"; return false; }
        if (uri.HostNameType is not (UriHostNameType.IPv4 or UriHostNameType.IPv6 or UriHostNameType.Dns))
        { error = "서버 IP 형식이 아닙니다"; return false; }
        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host.Trim('[', ']') : uri.Host;
        // 숫자만 있는데 IPv4 로 읽히지 않는 것(예: 10.20.30)은 오타로 본다
        if (uri.HostNameType == UriHostNameType.Dns && host.All(c => char.IsDigit(c) || c == '.'))
        { error = "IPv4 주소는 숫자 네 칸입니다 (예: 10.20.30.40)"; return false; }
        // Uri 는 10.20.30 같은 줄임 표기를 10.20.0.30 으로 바꿔 받으므로 입력이 네 칸 그대로인지 본다
        var typed = sep >= 0 ? text[(sep + 3)..] : text;
        if (uri.HostNameType == UriHostNameType.IPv4 && !typed.StartsWith(host, StringComparison.Ordinal))
        { error = "IPv4 주소는 숫자 네 칸입니다 (예: 10.20.30.40)"; return false; }
        address = new AcsServerAddress(host, uri.IsDefaultPort && !HasExplicitPort(text) ? null : uri.Port, scheme);
        return true;
    }

    static bool HasExplicitPort(string text)
    {
        var sep = text.IndexOf("://", StringComparison.Ordinal);
        var rest = sep >= 0 ? text[(sep + 3)..] : text;
        if (rest.StartsWith('[')) return rest.Contains("]:");   // [IPv6]:포트
        return rest.Count(c => c == ':') == 1;                  // 호스트:포트 (맨 IPv6 는 포트 없음)
    }

    /// <summary>설정 BaseUrl 의 호스트를 바꾼다. withPort=false 면 포트·scheme 은 설정 그대로 (TAPE 처럼 다른 포트를 쓰는 주소)</summary>
    public string ApplyTo(string configuredBaseUrl, bool withPort = true)
    {
        var text = string.IsNullOrWhiteSpace(configuredBaseUrl) ? "http://127.0.0.1" : configuredBaseUrl.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) uri = new Uri("http://127.0.0.1");
        var b = new UriBuilder(uri) { Host = Host };
        if (withPort)
        {
            if (Scheme is not null)
            {
                var keepPort = !uri.IsDefaultPort;
                b.Scheme = Scheme;
                if (!keepPort) b.Port = -1;
            }
            if (Port is { } p) b.Port = p;
        }
        var result = b.Uri.GetLeftPart(UriPartial.Path);
        return uri.AbsolutePath == "/" && !text.EndsWith('/') ? result.TrimEnd('/') : result;
    }

    // ── 저장: {DataDir}/acs_server.json ──
    sealed record Saved(string? Address);

    public static AcsServerAddress? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file));
            return TryParse(saved?.Address, out var a, out _) ? a : null;
        }
        catch { return null; }
    }

    public static void Save(string file, AcsServerAddress? address)
    {
        if (address is null) { if (File.Exists(file)) File.Delete(file); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Saved(address.ToString())));
        File.Move(tmp, file, true);
    }
}
