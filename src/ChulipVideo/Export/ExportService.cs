using System.Text;
using ChulipVideo.Core;
using ChulipVideo.Media;

namespace ChulipVideo.Export;

public sealed class ExportService(FfmpegService media)
{
    public static void SavePng(Bitmap image, string path, int compression) => PngEncoder.Save(image, path, compression);

    public async Task<Bitmap> RenderStillAsync(MediaInfo info, RenderContext context, CancellationToken ct)
    {
        double time = info.FrameTime(context.Time);
        using var frame = await media.ReadFrameAsync(info, time, ct).ConfigureAwait(false);
        return FrameComposer.Compose(frame, context with { Time = time });
    }

    public Task<ExportResult> ExportAsync(ExportRequest request, EventLog events, IProgress<ExportProgress>? progress, CancellationToken ct) =>
        Task.Run(() => ExportCoreAsync(request, events, progress, ct), ct);

    private async Task<ExportResult> ExportCoreAsync(ExportRequest request, EventLog events, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        request = NormalizeRange(request);
        string target = Path.GetFullPath(request.OutputPath);
        string parent = Path.GetDirectoryName(target) ?? throw new ArgumentException("保存先が無効です。");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("保存先フォルダーがありません: " + parent);
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("保存先は既に存在します: " + target);
        var sidecars = new List<string>();
        if (events.Count > 0)
        {
            if (request.Settings.ExportTsv) sidecars.Add(".tsv");
            if (request.Settings.ExportSrt) sidecars.Add(".srt");
            if (request.Settings.ExportVtt) sidecars.Add(".vtt");
        }
        if (request.Kind != ExportKind.PngSequence)
            foreach (string suffix in sidecars)
            {
                string path = Path.ChangeExtension(target, suffix);
                if (File.Exists(path) || Directory.Exists(path)) throw new IOException("字幕の保存先は既に存在します: " + path);
            }
        string stage = Path.Combine(parent, ".chulip-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var moved = new List<string>();
        try
        {
            int total = Math.Max(1, checked((int)Math.Ceiling((request.End - request.Start) * request.Media.Fps - 1e-7)));
            string stagedTarget = Path.Combine(stage, Path.GetFileName(target));
            int count;
            // 自動ズームは動画（MP4・GIF）だけに使う。PNG連番は切り出し範囲のまま。
            var camera = request.Kind != ExportKind.PngSequence && request.Settings.Zoom.Enabled
                ? CameraTrack.FromEvents(events, request.Crop, request.Settings.Zoom) : CameraTrack.Identity(request.Crop);
            // 無操作区間のカット・早送りも動画だけ。区間を縮小映像で一度測ってから時刻の写像を作る。
            var timeMap = TimeMap.Identity(request.Start, request.End);
            if (request.Kind != ExportKind.PngSequence && request.Settings.Idle.Enabled)
            {
                progress?.Report(new(0, total, "無操作区間を調べています…"));
                var profile = await MotionProfile.MeasureAsync(media, request.Media, request.Start, request.End, request.Crop, request.Settings.Stability, null, ct).ConfigureAwait(false);
                timeMap = new TimeMap(request.Start, request.End, IdleDetector.Detect(events, profile, request.Settings.Idle), request.Settings.Idle);
                total = Math.Max(1, (int)Math.Ceiling(timeMap.OutputDuration * request.Media.Fps - 1e-7));
            }
            string? narration = await CreateNarrationAsync(request, timeMap, stage, total, progress, ct).ConfigureAwait(false);
            if (request.Kind == ExportKind.PngSequence)
            {
                Directory.CreateDirectory(stagedTarget);
                count = await new PngSequenceWriter(media).WriteAsync(request, events, stagedTarget, total, progress, ct).ConfigureAwait(false);
            }
            else count = await new MovieWriter(media).WriteAsync(request, events, camera, timeMap, narration, stage, stagedTarget, total, progress, ct).ConfigureAwait(false);

            string sidecarBase = request.Kind == ExportKind.PngSequence
                ? Path.Combine(stagedTarget, "operations") : Path.Combine(stage, Path.GetFileNameWithoutExtension(target));
            foreach (string suffix in sidecars)
            {
                string content = suffix switch
                {
                    ".tsv" => events.ToTsv(request.Start, request.End, request.Media.Fps, request.Crop, camera.IsIdentity ? null : camera.ViewAt, timeMap.IsIdentity ? null : timeMap.ToOutput),
                    ".srt" => events.ToSubtitles(request.Start, request.End, request.Settings.Overlay, false, timeMap.IsIdentity ? null : timeMap.ToOutput),
                    _ => events.ToSubtitles(request.Start, request.End, request.Settings.Overlay, true, timeMap.IsIdentity ? null : timeMap.ToOutput)
                };
                await File.WriteAllTextAsync(sidecarBase + suffix, content, new UTF8Encoding(false), ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if (request.Kind == ExportKind.PngSequence) Directory.Move(stagedTarget, target);
            else
            {
                foreach (string suffix in sidecars)
                {
                    string destination = Path.ChangeExtension(target, suffix);
                    File.Move(sidecarBase + suffix, destination, false);
                    moved.Add(destination);
                }
                File.Move(stagedTarget, target, false);
            }
            progress?.Report(new(total, total, $"完了: {count} フレーム"));
            return new(target, count);
        }
        catch
        {
            // 最後の動画移動に失敗した場合、今回新規作成した字幕だけを取り消す。
            foreach (string path in moved) if (File.Exists(path)) File.Delete(path);
            throw;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    private static ExportRequest NormalizeRange(ExportRequest request)
    {
        if (!double.IsFinite(request.Start) || !double.IsFinite(request.End) || request.Start < 0 || request.Start >= request.Media.Duration || request.End <= request.Start || request.End > request.Media.Duration + .01)
            throw new ArgumentException("書き出し範囲は動画内の開始時刻から終了時刻までを指定してください。");
        // プレビューと同じフレームを起点とし、区間の終了は次の格子まで広げる。
        // 元要求を検証してから揃えることで、空区間や動画外の開始を最後のフレームへ変換しない。
        double effectiveStart = request.Media.FrameTime(request.Start);
        double frameCount = Math.Max(1, Math.Ceiling((request.End - effectiveStart) * request.Media.Fps - 1e-7));
        double effectiveEnd = Math.Min(request.Media.Duration, effectiveStart + frameCount / request.Media.Fps);
        request = request with { Start = effectiveStart, End = effectiveEnd };
        if (request.Crop.Width is < 1 or > 16384 || request.Crop.Height is < 1 or > 16384)
            throw new ArgumentException("出力サイズが無効です。");
        return request;
    }

    private static async Task<string?> CreateNarrationAsync(ExportRequest request, TimeMap timeMap, string stage, int total,
        IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        // ナレーション（MP4のみ）は説明文を読み上げ、出力の時刻に並べた1本の音声にする。
        string? narration = null;
        if (request.Kind == ExportKind.Mp4 && request.Narration.Count > 0)
        {
            var clips = new List<(double, Audio.PcmWave)>();
            foreach (var (time, text) in request.Narration.Where(n => n.Time >= request.Start && n.Time < request.End && !string.IsNullOrWhiteSpace(n.Text)))
            {
                progress?.Report(new(0, total, $"ナレーションを作成しています… {clips.Count + 1}"));
                var wave = Audio.PcmWave.Parse(await Audio.NarrationService.SynthesizeAsync(text, request.Settings.Narration.VoiceId, request.Settings.Narration.Rate, ct).ConfigureAwait(false));
                clips.Add((timeMap.ToOutput(time), wave));
            }
            if (clips.Count > 0)
            {
                narration = Path.Combine(stage, "narration.wav");
                await File.WriteAllBytesAsync(narration, Audio.NarrationService.Mix(clips).ToBytes(), ct).ConfigureAwait(false);
            }
        }
        return narration;
    }
}
