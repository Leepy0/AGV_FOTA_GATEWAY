using Gateway.Server.Options;

namespace Gateway.Server.Services;

/// <summary>
/// 배포 작업 화면의 '새 작업' 입력 내용. 접속(회로)마다 하나라서 다른 화면에 다녀와도 남고, 다른 사람과 섞이지 않는다. 브라우저를 새로 고치면 비워진다.
/// </summary>
public sealed class JobDraft
{
    public int Step = 1;   // 1 펌웨어 · 2 대상 호기 · 3 방식·시각
    public string FwId = "", Name = "", ExtraTargets = "", When = "now";
    public DateTime At, NotAfter;
    public ApplyMode ApplyMode = ApplyMode.Approve;
    public bool StopOnFailure = true, UseNotAfter, Recover;
    public HashSet<int> Targets { get; } = new();

    public JobDraft() => Reset();

    public bool IsEmpty => FwId.Length == 0 && Name.Length == 0 && ExtraTargets.Length == 0 && Targets.Count == 0;

    public void Reset()
    {
        Step = 1; FwId = Name = ExtraTargets = ""; When = "now";
        ApplyMode = ApplyMode.Approve; StopOnFailure = true; UseNotAfter = Recover = false;
        Targets.Clear();
        ResetTimes();
    }

    public void ResetTimes() { At = Minute(DateTime.Now.AddMinutes(10)); NotAfter = Minute(DateTime.Now.AddHours(2)); }

    static DateTime Minute(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0, d.Kind);
}
