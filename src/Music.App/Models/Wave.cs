using CommunityToolkit.Mvvm.ComponentModel;

namespace Music.App.Models;

// 재생 막대의 파형. 그려 둔 것이 있으면 바로 보이고, 없으면 재생을 시작한 뒤에 만든다.
public sealed partial class PlayerModel
{
    const int Settle = 700; // 곡을 빠르게 넘기는 동안에는 만들지 않는다
    CancellationTokenSource? waving;
    bool stopped; // 닫은 뒤에 늦게 온 재생 알림으로 라이브러리를 다시 열지 않는다
    string? waveless; // 그려 둔 파형이 없는 지금 곡

    /// <summary>칸마다의 소리 크기. 아직 없으면 null 이고 화면은 보통 막대를 보인다.</summary>
    [ObservableProperty] public partial byte[]? Wave { get; set; }

    /// <summary>파일을 읽는 일. 끝낼 때 기다린다.</summary>
    public Task Waving { get; private set; } = Task.CompletedTask;

    async partial void OnCurrentPathChanged(string? value)
    {
        waving?.Cancel();
        (Wave, waveless) = (null, null);
        if (value == null || stopped || Music.Core.Radio.RadioDecoder.Is(value)) { waving = null; return; }
        var mine = waving = new();
        var saved = await Work(() => app.Library.Wave(value));
        if (mine.IsCancellationRequested) return;
        if (saved != null) Wave = saved;
        else { waveless = value; MakeWave(); }
    }

    partial void OnIsPlayingChanged(bool value) => MakeWave();

    async void MakeWave()
    {
        if (stopped || !IsPlaying || waveless is not { } path || waving is not { } mine) return;
        waveless = null;
        await Task.Delay(Settle);
        if (mine.IsCancellationRequested) return;
        var made = await Work(() => app.Library.MakeWave(path, mine.Token));
        if (!mine.IsCancellationRequested) Wave = made;
    }

    // 재생과 화면이 먼저다. 우선순위를 낮춘 스레드 하나에서 한다.
    Task<byte[]?> Work(Func<byte[]?> read)
    {
        var run = Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            try { return read(); }
            catch (Exception) { return null; } // 읽지 못하는 파일은 재생 엔진이 알린다. 파형은 없어도 된다.
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Waving = Task.WhenAll(Waving, run);
        return run;
    }
}
