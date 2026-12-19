using System.Diagnostics;
using System.Globalization;
using ChulipVideo.Core;
using ChulipVideo.Media;

namespace ChulipVideo.Export;

internal sealed class MovieWriter(FfmpegService media)
{
    internal async Task<int> WriteAsync(ExportRequest request, EventLog events, CameraTrack camera, TimeMap timeMap, string? narration, string stage, string output, int total, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        bool gif = request.Kind == ExportKind.Gif;
        string encoded = gif ? Path.Combine(stage, "rendered.nut") : output;
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-f", "rawvideo", "-pixel_format", "bgra",
            "-video_size", $"{request.Crop.Width}x{request.Crop.Height}", "-framerate", request.Media.Fps.ToString("R", CultureInfo.InvariantCulture),
            "-i", "pipe:0"
        };
        // 音声はナレーションだけ。動画より長い分は切る。
        if (narration is null) args.Add("-an");
        else args.AddRange(["-i", narration, "-map", "0:v", "-map", "1:a", "-c:a", "aac", "-b:a", "128k", "-shortest"]);
        if (gif) args.AddRange(["-c:v", "ffv1", "-level", "3", "-pix_fmt", "bgra"]);
        else args.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt",
            request.Crop.Width % 2 == 0 && request.Crop.Height % 2 == 0 ? "yuv420p" : "yuv444p", "-movflags", "+faststart"]);
        args.Add(encoded);
        int count = 0, source = 0, lastSlot = -1;
        using var encoder = StartProcess(args, true);
        Task<string> errors = encoder.StandardError.ReadToEndAsync();
        using var registration = ct.Register(() => Kill(encoder));
        try
        {
            await using (var reader = media.OpenReader(request.Media, request.Start, request.End))
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    using Bitmap? frame = await reader.ReadAsync(ct).ConfigureAwait(false);
                    if (frame is null) break;
                    double seconds = request.Media.FrameTime(request.Start + source++ / request.Media.Fps);
                    if (!timeMap.IsIdentity)
                    {
                        // 出力のフレーム枠が進んだときだけ書く（カットは飛ばし、早送りは間引く）。演出は元の時刻で描く。
                        int slot = (int)Math.Floor(timeMap.ToOutput(seconds) * request.Media.Fps + 1e-6);
                        if (slot <= lastSlot) continue;
                        lastSlot = slot;
                    }
                    using Bitmap rendered = FrameComposer.Compose(frame, new(request.Crop, seconds, events,
                        request.Settings.Overlay) { DrawOverlay = request.Settings.BurnOverlay, Masks = request.Masks,
                        View = camera.IsIdentity ? null : camera.ViewAt(seconds) });
                    byte[] pixels = BitmapPixels.Bgra(rendered);
                    await encoder.StandardInput.BaseStream.WriteAsync(pixels, ct).ConfigureAwait(false);
                    count++;
                    progress?.Report(new(Math.Min(count, total), total, $"{(gif ? "GIF準備" : "MP4保存")} {count} / {total}"));
                }
            }
            encoder.StandardInput.Close();
            await encoder.WaitForExitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (encoder.ExitCode != 0) throw new IOException("FFmpegの書き出しに失敗しました。\n" + await errors.ConfigureAwait(false));
            if (count == 0) throw new IOException("指定区間からフレームを読み取れませんでした。");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Kill(encoder);
            await encoder.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            string detail = await errors.ConfigureAwait(false);
            throw new IOException("動画の書き出しに失敗しました。\n" + detail, ex);
        }
        finally
        {
            Kill(encoder);
            await encoder.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
        }
        if (gif)
        {
            // パレット生成と適用を分け、大きな動画全体をRAMにためない。
            string palette = Path.Combine(stage, "palette.png");
            progress?.Report(new(total, total, "GIFのパレットを作成しています…"));
            await RunAsync(["-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-i", encoded, "-vf", "palettegen", "-frames:v", "1", palette], ct).ConfigureAwait(false);
            progress?.Report(new(total, total, "GIFに変換しています…"));
            await RunAsync(["-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-i", encoded, "-i", palette,
                "-lavfi", "paletteuse=dither=sierra2_4a", "-loop", "0", output], ct).ConfigureAwait(false);
        }
        return count;
    }

    private Process StartProcess(IEnumerable<string> arguments, bool input)
    {
        var info = new ProcessStartInfo(media.Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = input, RedirectStandardError = true };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new IOException("FFmpegを起動できませんでした。");
    }

    private async Task RunAsync(IEnumerable<string> arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = StartProcess(arguments, false);
        Task<string> errors = process.StandardError.ReadToEndAsync();
        using var registration = ct.Register(() => Kill(process));
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException("FFmpegの変換に失敗しました。\n" + await errors.ConfigureAwait(false));
        }
        finally
        {
            Kill(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
        }
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
