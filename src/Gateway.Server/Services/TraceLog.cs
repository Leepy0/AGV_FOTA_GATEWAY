namespace Gateway.Server.Services;

/// <summary>화면에 보여줄 최근 통신 로그 (메모리 링버퍼). Changed 는 250ms 단위로 묶어서 발생 (프레임 폭주 시 UI 재렌더 억제)</summary>
public sealed class TraceLog
{
    readonly LinkedList<string> _lines = new();
    const int Max = 300;
    int _pending;
    long _total;   // 지금까지 쌓은 줄 수 — 화면마다 '여기부터 보기' 위치로 쓴다
    public event Action? Changed;

    public TraceLog(BridgeUdpService bridge) => bridge.Trace += Add;

    public void Add(string line)
    {
        lock (_lines)
        {
            _lines.AddLast($"{DateTime.Now:HH:mm:ss.fff} {line}");
            _total++;
            if (_lines.Count > Max) _lines.RemoveFirst();
        }
        if (Interlocked.Exchange(ref _pending, 1) == 0)
            _ = Task.Delay(250).ContinueWith(_ =>
            {
                Interlocked.Exchange(ref _pending, 0);
                try { Changed?.Invoke(); } catch { }
            });
    }

    public long Total { get { lock (_lines) return _total; } }

    /// <summary>최신 줄부터. after 를 주면 그 뒤에 쌓인 줄만 (한 화면에서 비워도 서버 로그와 다른 사람의 화면은 그대로)</summary>
    public string[] Snapshot(long after = 0) { lock (_lines) return _lines.Reverse().Take((int)Math.Clamp(_total - after, 0, Max)).ToArray(); }
}
