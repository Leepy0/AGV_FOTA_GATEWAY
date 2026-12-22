using System.Net;
using System.Net.Sockets;

namespace Gateway.Core.Bridge;

/// <summary>호기 설정 항목의 화면 이름과 값 형식 검사 (공통 기준값·일괄 변경 공통). 브리지에 보내기 전에 오타를 거른다</summary>
public static class CfgValue
{
    static readonly Dictionary<string, string> Names = new()
    {
        ["ssid"] = "Wi-Fi 이름", ["pass"] = "Wi-Fi 비밀번호", ["pass_len"] = "비밀번호 글자 수", ["ip"] = "호기 IP", ["mask"] = "서브넷 마스크", ["gw"] = "네트워크 게이트웨이",
        ["dns"] = "DNS 서버", ["dns2"] = "보조 DNS 서버", ["server"] = "이 서버(FOTA) IP", ["server_port"] = "서버 UDP 포트", ["local_port"] = "브리지 UDP 포트",
        ["rfid_dst"] = "RFID 전송 대상 IP", ["rfid_port"] = "RFID UDP 포트", ["main_baud"] = "메인보드 통신 속도", ["rfid_baud"] = "RFID 통신 속도", ["hb_ms"] = "상태 신호 주기(ms)",
    };

    /// <summary>화면 이름. 모르는 키는 키 그대로</summary>
    public static string Name(string key) => Names.TryGetValue(key, out var n) ? n : key;

    /// <summary>칸 아래에 적는 입력 형식 안내</summary>
    public static string Hint(string key) => key switch
    {
        "ssid" => "32바이트 이하",
        "mask" => "예: 255.255.255.0",
        "gw" or "server" => "예: 192.168.10.1",
        "dns" or "dns2" => "IP 또는 auto",
        "rfid_dst" => "IP 또는 off(전송 안 함)",
        "server_port" or "local_port" or "rfid_port" => "1~65535",
        "main_baud" or "rfid_baud" => "예: 115200, 9600",
        "hb_ms" => "0(끔) 또는 100~2000",
        _ => "",
    };

    /// <summary>값 형식이 틀리면 사유, 맞으면 null. 모르는 키는 검사하지 않는다</summary>
    public static string? Problem(string key, string value)
    {
        var v = value.Trim();
        var ok = key switch
        {
            "ssid" => System.Text.Encoding.UTF8.GetByteCount(v) is >= 1 and <= 32,
            "mask" => IsMask(v),
            "gw" or "server" => IsIpv4(v),
            "dns" or "dns2" => v is "auto" or "off" or "none" or "-" || IsIpv4(v),
            "rfid_dst" => v == "off" || IsIpv4(v),
            "server_port" or "local_port" or "rfid_port" => IsInt(v, 1, 65535),
            "main_baud" or "rfid_baud" => IsInt(v, 1200, 3_000_000),
            "hb_ms" => v == "0" || IsInt(v, 100, 2000),
            _ => true,
        };
        return ok ? null : $"{Name(key)}({key}) 값 '{v}' 형식 오류 — {Hint(key)}";
    }

    static bool IsInt(string v, int min, int max) => v.Length is > 0 and <= 9 && v.All(char.IsAsciiDigit) && int.Parse(v) is var n && n >= min && n <= max;

    static bool IsIpv4(string v)
    {
        var p = v.Split('.');
        return p.Length == 4 && p.All(x => IsInt(x, 0, 255) && (x.Length == 1 || x[0] != '0'));
    }

    /// <summary>왼쪽부터 1 이 이어지는 IPv4 마스크만 (999.1 같은 오타와 255.0.255.0 거부)</summary>
    static bool IsMask(string v)
    {
        if (!IsIpv4(v) || !IPAddress.TryParse(v, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        uint m = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        return m != 0 && (~m & (~m + 1)) == 0;
    }
}
