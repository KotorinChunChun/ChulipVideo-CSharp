using ChulipVideo.Core;
using ChulipVideo.Media;

namespace ChulipVideo.Export;

internal sealed class PngSequenceWriter(FfmpegService media)
{
    internal async Task<int> WriteAsync(ExportRequest request, EventLog events, string output, int total, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        await using var reader = media.OpenReader(request.Media, request.Start, request.End);
        FrameData? current = null, next = null;
        byte[]? previous = null, lastSaved = null;
        int index = 0, saved = 0;
        try
        {
            int read = 0;
            current = await ReadAsync(reader, request, read++, ct).ConfigureAwait(false);
            if (current is null) throw new IOException("指定区間からフレームを読み取れませんでした。");
            next = await ReadAsync(reader, request, read++, ct).ConfigureAwait(false);
            while (current is not null)
            {
                ct.ThrowIfCancellationRequested();
                var tolerance = request.Settings.Stability;
                bool stable = !request.Settings.StableOnly ||
                    ((previous is null || FrameComparer.IsSame(previous, current.Pixels, tolerance)) && (next is null || FrameComparer.IsSame(next.Pixels, current.Pixels, tolerance)));
                bool duplicate = request.Settings.SkipDuplicates && lastSaved is not null && FrameComparer.IsSame(lastSaved, current.Pixels, tolerance);
                if (stable && !duplicate)
                {
                    double seconds = request.Media.FrameTime(request.Start + index / request.Media.Fps);
                    using Bitmap rendered = FrameComposer.Compose(current.Frame, new(request.Crop, seconds, events, request.Settings.Overlay) { Masks = request.Masks });
                    string name = FormattableString.Invariant($"frame_{index:D8}_{seconds:F3}s.png");
                    PngEncoder.Save(rendered, Path.Combine(output, name), request.Settings.PngCompression);
                    lastSaved = current.Pixels;
                    saved++;
                }
                previous = current.Pixels;
                current.Dispose(); current = next; next = null;
                index++;
                progress?.Report(new(Math.Min(index, total), total, $"PNG確認 {index} / {total}、保存 {saved} 枚"));
                if (current is not null) next = await ReadAsync(reader, request, read++, ct).ConfigureAwait(false);
            }
            return saved;
        }
        finally { current?.Dispose(); next?.Dispose(); }
    }

    // 静止・重複の比較は、マスク後・演出前の見えている画像で行う。
    private static async Task<FrameData?> ReadAsync(FrameReader reader, ExportRequest request, int index, CancellationToken ct)
    {
        Bitmap? frame = await reader.ReadAsync(ct).ConfigureAwait(false);
        if (frame is null) return null;
        try
        {
            double seconds = request.Media.FrameTime(request.Start + index / request.Media.Fps);
            using Bitmap raw = FrameComposer.Compose(frame, new(request.Crop, seconds, EventLog.Empty, new()) { DrawOverlay = false, Masks = request.Masks });
            return new(frame, BitmapPixels.Bgra(raw));
        }
        catch { frame.Dispose(); throw; }
    }

    private sealed record FrameData(Bitmap Frame, byte[] Pixels) : IDisposable
    {
        public void Dispose() => Frame.Dispose();
    }
}
