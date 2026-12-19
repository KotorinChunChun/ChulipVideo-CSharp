namespace ChulipVideo.Core;

/// <summary>CLI実行中だけCtrl+Cを中断要求へ変換する。</summary>
internal sealed class ConsoleCancellation : IDisposable
{
    private readonly CancellationTokenSource source = new();
    internal CancellationToken Token => source.Token;

    internal ConsoleCancellation() => Console.CancelKeyPress += OnCancel;

    private void OnCancel(object? sender, ConsoleCancelEventArgs args)
    {
        args.Cancel = true;
        try { source.Cancel(); }
        catch (ObjectDisposedException) { } // 終了時に配信済みのイベントが届いた場合
    }

    public void Dispose()
    {
        Console.CancelKeyPress -= OnCancel;
        source.Dispose();
    }
}
