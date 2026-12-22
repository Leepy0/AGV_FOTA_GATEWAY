using System.Net;
using Gateway.Core.Acs;
using Gateway.Server.Data;
using Gateway.Server.Options;
using Gateway.Server.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Gateway.Server.Tests;

/// <summary>화면이 기대는 서비스 동작: 로그 화면별 비우기, 기준값 미리 채우기, 일반 화면에 서버 주소 숨김, 작업 입력 유지</summary>
public class UiSupportTests
{
    [Fact]
    public void Trace_snapshot_after_a_position_hides_only_older_lines()
    {
        var reg = new AgvRegistry();
        using var bridge = new BridgeUdpService(OpsKit.Opts(), reg, NullLogger<BridgeUdpService>.Instance);
        var log = new TraceLog(bridge);
        for (var i = 0; i < 350; i++) log.Add($"줄{i}");
        Assert.Equal(350, log.Total);
        Assert.Equal(300, log.Snapshot().Length);
        var from = log.Total;
        Assert.Empty(log.Snapshot(from));
        log.Add("새 줄");
        Assert.EndsWith("새 줄", Assert.Single(log.Snapshot(from)));
        Assert.Equal(300, log.Snapshot().Length);   // 다른 화면은 그대로
    }

    [Fact]
    public async Task Most_common_values_are_returned_without_saving()
    {
        var reg = new AgvRegistry();
        var fleet = new FakeFleet(reg);
        var store = new CfgStore(new GatewayDb(OpsKit.TempDir()), reg, null, fleet, OpsKit.Opts(), NullLogger<CfgStore>.Instance);
        fleet.Add(7);
        Assert.True((await store.CollectAsync(7)).Ok);
        Assert.Equal("AGV_WIFI", store.MostCommonValues()["ssid"]);
        Assert.Empty(store.Baseline());
    }

    sealed class Down : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException($"Connection refused ({request.RequestUri!.Host}:{request.RequestUri.Port})");
    }

    [Fact]
    public async Task Failed_acs_result_for_user_screens_has_no_server_address()
    {
        var svc = new AcsMapInventoryService(Microsoft.Extensions.Options.Options.Create(new AcsMapInventoryOptions { Enabled = true, BaseUrl = "http://10.9.8.7:8000" }),
            new AcsRestPublisher(new HttpClient(new Down())), new AgvRegistry(), NullLogger<AcsMapInventoryService>.Instance,
            Microsoft.Extensions.Options.Options.Create(new GatewayOptions { DataDir = OpsKit.TempDir() }));
        await svc.RefreshSafeAsync();
        Assert.True(svc.LastFailed);
        Assert.Contains("10.9.8.7", svc.LastResult);          // 관리자(설정 화면)용
        Assert.DoesNotContain("10.9.8.7", svc.PublicResult);  // 일반 화면용
        Assert.DoesNotContain("10.9.8.7", AcsInventoryPullService.PublicProblem(new PublishResult(false, 0, "", TimeSpan.Zero, "10.9.8.7:8000 거부")));
    }

    [Fact]
    public void Job_draft_reset_clears_everything()
    {
        var d = new JobDraft { Step = 3, FwId = "a", Name = "b", ExtraTargets = "1", Recover = true, StopOnFailure = false };
        d.Targets.Add(1);
        Assert.False(d.IsEmpty);
        d.Reset();
        Assert.True(d.IsEmpty);
        Assert.Equal((1, false, true), (d.Step, d.Recover, d.StopOnFailure));
        Assert.True(d.NotAfter > d.At);
    }
}
