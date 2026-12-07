using System.Net;
using System.Text;
using Gateway.Core.Acs;
using Gateway.Core.Agv;
using Gateway.Server.Options;
using Gateway.Server.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gateway.Server.Tests;

/// <summary>ACS AGV 연결 화면에서 입력한 서버 IP 를 지도·TAPE API 베이스로 쓰는지</summary>
public class AcsServerAddressTests
{
    [Theory]
    [InlineData("10.20.30.40", "http://127.0.0.1:8000", "http://10.20.30.40:8000")]
    [InlineData(" 10.20.30.40:9000 ", "http://127.0.0.1:8000", "http://10.20.30.40:9000")]
    [InlineData("http://10.20.30.40:9000/", "http://127.0.0.1:8000", "http://10.20.30.40:9000")]
    [InlineData("https://acs-server", "http://127.0.0.1:8000", "https://acs-server:8000")]
    [InlineData("https://acs-server", "http://127.0.0.1", "https://acs-server")]
    [InlineData("10.20.30.40:80", "http://127.0.0.1:8000", "http://10.20.30.40")]
    [InlineData("10.20.30.40", "http://127.0.0.1:8000/acs", "http://10.20.30.40:8000/acs")]
    public void Applies_host_and_port_to_configured_base(string input, string configured, string expected)
    {
        Assert.True(AcsServerAddress.TryParse(input, out var a, out var error), error);
        Assert.Equal(expected, a!.ApplyTo(configured));
    }

    [Fact]
    public void Tape_base_keeps_its_own_port()
    {
        Assert.True(AcsServerAddress.TryParse("10.20.30.40:9000", out var a, out _));
        Assert.Equal("http://10.20.30.40:8100", a!.ApplyTo("http://127.0.0.1:8100", withPort: false));
    }

    [Theory]
    [InlineData("10.20.30")]
    [InlineData("10.20.30.40/api")]
    [InlineData("ftp://10.20.30.40")]
    [InlineData("10.20.30.40:99999")]
    [InlineData("10.20 .30.40")]
    public void Rejects_bad_input(string input)
    {
        Assert.False(AcsServerAddress.TryParse(input, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Empty_means_config()
    {
        Assert.True(AcsServerAddress.TryParse("  ", out var a, out _));
        Assert.Null(a);
    }

    sealed class Capture : HttpMessageHandler
    {
        public readonly List<string> Urls = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Urls) Urls.Add(request.RequestUri!.ToString());
            var body = request.RequestUri!.AbsolutePath switch
            {
                "/v1/map/subareas" => """[{"code":"A1"}]""",
                "/v1/map/agv-info" => """[{"agvType":"TAPE","agvId":"T01","agvName":"T01","agvOpcUrl":"10.0.0.5"}]""",
                _ => """[{"agvid":"T01","status":"1","battery":"80"}]""",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static (AcsMapInventoryService svc, Capture http, string dir) Make(string tapeBase = "")
    {
        var dir = Path.Combine(Path.GetTempPath(), "acs-server-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var http = new Capture();
        var opt = new AcsMapInventoryOptions { BaseUrl = "http://127.0.0.1:8000", TapeBaseUrl = tapeBase, TapePath = "/api/edge/acs/tape?site=KR03" };
        var svc = new AcsMapInventoryService(Microsoft.Extensions.Options.Options.Create(opt), new AcsRestPublisher(new HttpClient(http)),
            new AgvRegistry(), NullLogger<AcsMapInventoryService>.Instance, Microsoft.Extensions.Options.Options.Create(new GatewayOptions { DataDir = dir }));
        return (svc, http, dir);
    }

    [Fact]
    public async Task Entered_ip_is_used_for_all_calls_and_survives_restart()
    {
        var (svc, http, dir) = Make(tapeBase: "http://127.0.0.1:8100");
        try
        {
            Assert.False(svc.Enabled);
            Assert.Null(svc.SetServerAddress("10.20.30.40"));
            Assert.True(svc.Enabled);   // 서버 IP 를 넣으면 설정 Enabled=false 여도 받아옴
            await svc.RefreshAsync();
            Assert.Equal(3, http.Urls.Count);
            Assert.StartsWith("http://10.20.30.40:8000/v1/map/subareas", http.Urls[0]);
            Assert.StartsWith("http://10.20.30.40:8000/v1/map/agv-info?", http.Urls[1]);
            Assert.Equal("http://10.20.30.40:8100/api/edge/acs/tape?site=KR03", http.Urls[2]);
            Assert.Single(svc.Snapshot);

            var again = new AcsMapInventoryService(Microsoft.Extensions.Options.Options.Create(new AcsMapInventoryOptions()),
                new AcsRestPublisher(new HttpClient(new Capture())), new AgvRegistry(), NullLogger<AcsMapInventoryService>.Instance,
                Microsoft.Extensions.Options.Options.Create(new GatewayOptions { DataDir = dir }));
            Assert.Equal("10.20.30.40", again.ServerAddress?.ToString());

            Assert.Null(svc.SetServerAddress(""));   // 비우면 설정값으로
            Assert.Null(svc.ServerAddress);
            Assert.Empty(svc.Snapshot);               // 다른 서버 목록은 비움
            Assert.Equal("http://127.0.0.1:8000", svc.EffectiveBaseUrl);
            Assert.False(File.Exists(Path.Combine(dir, "acs_server.json")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Bad_input_is_rejected_and_keeps_previous()
    {
        var (svc, _, dir) = Make();
        try
        {
            Assert.Null(svc.SetServerAddress("10.20.30.40:9000"));
            Assert.NotNull(svc.SetServerAddress("10.20.30"));
            Assert.Equal("http://10.20.30.40:9000", svc.EffectiveBaseUrl);
            Assert.Equal("http://10.20.30.40:9000", svc.EffectiveTapeBaseUrl);   // TapeBaseUrl 비었으면 지도 API 와 같음
        }
        finally { Directory.Delete(dir, true); }
    }
}
