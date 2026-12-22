using Gateway.Core.Bridge;
using Xunit;

namespace Gateway.Core.Tests;

/// <summary>호기 설정 값 형식 검사(브리지에 보내기 전 오타 거르기)와 Wi-Fi 신호 등급</summary>
public class CfgValueTests
{
    [Theory]
    [InlineData("mask", "255.255.255.0")]
    [InlineData("gw", "192.168.10.1")]
    [InlineData("dns", "auto")]
    [InlineData("rfid_dst", "off")]
    [InlineData("server_port", "65535")]
    [InlineData("hb_ms", "0")]
    [InlineData("hb_ms", "2000")]
    [InlineData("ssid", "AGV-현장")]
    [InlineData("unknown_key", "무엇이든")]
    public void Valid_values_pass(string key, string value) => Assert.Null(CfgValue.Problem(key, value));

    [Theory]
    [InlineData("mask", "999.1")]
    [InlineData("mask", "255.0.255.0")]
    [InlineData("mask", "0.0.0.0")]
    [InlineData("gw", "192.168.10")]
    [InlineData("server", "192.168.10.256")]
    [InlineData("server_port", "0")]
    [InlineData("rfid_port", "65536")]
    [InlineData("hb_ms", "99")]
    [InlineData("hb_ms", "2001")]
    [InlineData("main_baud", "빠르게")]
    [InlineData("ssid", "")]
    public void Bad_values_name_the_item_and_the_format(string key, string value)
    {
        var p = CfgValue.Problem(key, value);
        Assert.NotNull(p);
        Assert.Contains(CfgValue.Name(key), p);
        Assert.Contains(CfgValue.Hint(key), p);
    }

    [Fact]
    public void Ssid_length_is_counted_in_bytes()
    {
        Assert.Null(CfgValue.Problem("ssid", new string('a', 32)));
        Assert.NotNull(CfgValue.Problem("ssid", new string('가', 11)));   // 33바이트
    }

    [Theory]
    [InlineData(null, RssiGrade.None)]
    [InlineData(0.0, RssiGrade.None)]
    [InlineData(-60.0, RssiGrade.Good)]
    [InlineData(-61.0, RssiGrade.Fair)]
    [InlineData(-74.0, RssiGrade.Fair)]
    [InlineData(-75.0, RssiGrade.Weak)]
    [InlineData(-80.0, RssiGrade.VeryWeak)]
    public void Rssi_grade_boundaries(double? rssi, RssiGrade grade) => Assert.Equal(grade, RssiLevel.Of(rssi));
}
