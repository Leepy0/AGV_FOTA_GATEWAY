namespace Gateway.Core.Bridge;

public enum RssiGrade { None, Good, Fair, Weak, VeryWeak }

/// <summary>
/// Wi-Fi 신호 세기 등급 — 모든 화면이 같은 기준을 쓴다. 약함 기준은 Wi-Fi 분석의 집계(<see cref="WifiAggregator.WeakRssi"/>)와 같다.
/// 좋음 ≥ -60 · 보통 > -75 · 약함 ≤ -75 · 매우 약함 ≤ -80 (dBm)
/// </summary>
public static class RssiLevel
{
    public const int VeryWeakRssi = -80;

    public static RssiGrade Of(double? rssi) =>
        rssi is not { } r || r >= 0 ? RssiGrade.None
        : r <= VeryWeakRssi ? RssiGrade.VeryWeak
        : r <= WifiAggregator.WeakRssi ? RssiGrade.Weak
        : r >= -60 ? RssiGrade.Good : RssiGrade.Fair;

    public static string Text(double? rssi) => Of(rssi) switch
    {
        RssiGrade.Good => "좋음", RssiGrade.Fair => "보통", RssiGrade.Weak => "약함", RssiGrade.VeryWeak => "매우 약함", _ => "",
    };

    /// <summary>글자색 클래스 (정상은 중립)</summary>
    public static string Css(double? rssi) => Of(rssi) switch { RssiGrade.Weak => "warn-text", RssiGrade.VeryWeak => "bad-text", _ => "" };
}
