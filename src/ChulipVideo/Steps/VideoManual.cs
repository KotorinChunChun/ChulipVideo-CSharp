using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ChulipVideo.Audio;
using ChulipVideo.Core;
using ChulipVideo.Export;
using ChulipVideo.Media;

namespace ChulipVideo.Steps;

internal sealed record VideoManualOptions(double Start, double End, double Before, double After,
    bool ClickEffects, bool KeyCaptions);

internal static class VideoManual
{
    private sealed record Speech(long startMs, long endMs, string text);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static long Ms(double seconds) => (long)Math.Round(seconds * 1000);

    internal static async Task<int> WriteAsync(FfmpegService media, MediaInfo info, EventLog log, string output,
        CropRect crop, AppSettings settings, IReadOnlyList<MaskRegion> masks, VideoManualOptions options,
        Func<CancellationToken, Task<IReadOnlyList<(double Start, double End, string Text)>>>? speech,
        IProgress<string>? progress, CancellationToken ct)
    {
        if (!double.IsFinite(options.Start) || !double.IsFinite(options.End) || options.Start < 0 ||
            options.End > info.Duration || options.End <= options.Start ||
            !(options.Before > 0 && options.Before <= 10 && options.After > 0 && options.After <= 10))
            throw new ArgumentException("動画内の区間と、0秒より長く10秒以下の前後時間を指定してください。");
        output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        string parent = Path.GetDirectoryName(output) ?? throw new ArgumentException("出力フォルダーが無効です。");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("親フォルダーがありません。");
        if (Path.Exists(output)) throw new IOException("出力フォルダーは既に存在します。");
        var actions = InputActions.Extract(log, options.Start, options.End)
            .Where(a => (a.Kind is InputActionKind.Click or InputActionKind.DoubleClick or InputActionKind.RightClick or InputActionKind.MiddleClick) &&
                crop.Rectangle.Contains(a.Point)).ToArray();
        if (actions.Length == 0) throw new IOException("指定した範囲にクリックがありません。同名の録画TSVを確認してください。");

        var transcript = await ReadTranscriptAsync(speech, options, progress, ct).ConfigureAwait(false);
        var spoken = AssignSpeech(actions, transcript);

        var render = settings with
        {
            BurnOverlay = options.ClickEffects || options.KeyCaptions,
            ExportTsv = false, ExportSrt = false, ExportVtt = false,
            Zoom = new(), Idle = new(),
            Overlay = settings.Overlay with
            {
                ShowPointer = options.ClickEffects, ShowClicks = options.ClickEffects, ShowKeys = options.KeyCaptions
            }
        };
        var writer = new ExportService(media);
        string stage = Path.Combine(parent, ".chulip-manual-" + Guid.NewGuid().ToString("N"));
        var rows = new List<string>();
        var html = new StringBuilder("<!doctype html><html lang=\"ja\"><meta charset=\"utf-8\"><title>動画マニュアル</title><main><h1>動画マニュアル</h1>");
        try
        {
            Directory.CreateDirectory(Path.Combine(stage, "img"));
            Directory.CreateDirectory(Path.Combine(stage, "clips"));
            for (int i = 0; i < actions.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var action = actions[i];
                progress?.Report($"手順 {i + 1}/{actions.Length} を書き出しています…");
                string stem = (i + 1).ToString("D4", CultureInfo.InvariantCulture);
                double from = Math.Max(options.Start, action.Time - options.Before);
                double to = Math.Min(options.End, Math.Max(action.Time, action.EndTime) + options.After);
                string clip = $"clips/{stem}.mp4";
                var cut = await writer.ExportAsync(new(info, crop, from, to, Path.Combine(stage, clip), ExportKind.Mp4, render)
                    { Masks = masks }, log, null, ct).ConfigureAwait(false);
                string beforeFile = $"img/{stem}_before.png", afterFile = $"img/{stem}_after.png";
                double before = info.FrameTime(from);
                double after = info.FrameTime(before + (cut.FrameCount - 1) / info.Fps);
                await Still(before, beforeFile).ConfigureAwait(false);
                await Still(after, afterFile).ConfigureAwait(false);
                var area = new { x = crop.X, y = crop.Y, w = crop.Width, h = crop.Height };
                rows.Add(JsonSerializer.Serialize(new
                {
                    seq = i + 1, kind = action.Kind.ToString().ToLowerInvariant(), tMs = Ms(action.Time),
                    button = action.Kind == InputActionKind.RightClick ? "right" : action.Kind == InputActionKind.MiddleClick ? "middle" : "left",
                    screen = new { x = action.Point.X, y = action.Point.Y },
                    before = new { file = beforeFile, area, offsetMs = Ms(before) - Ms(action.Time), offsetBasis = "eventStart", masked = IsMasked(before) },
                    after = new { file = afterFile, area, offsetMs = Ms(after) - Ms(action.Time), offsetBasis = "eventStart", masked = IsMasked(after) },
                    videoClip = new { file = clip, sourceStartMs = Ms(before),
                        sourceEndMs = Ms(Math.Min(info.Duration, before + cut.FrameCount / info.Fps)) }
                }));
                html.Append("<section><h2>").Append(i + 1).Append(". ").Append(WebUtility.HtmlEncode(action.Label))
                    .Append("</h2><p>").Append(WebUtility.HtmlEncode(StepDetector.Describe(action))).Append("</p>");
                foreach (string line in spoken[i]) html.Append("<p>").Append(WebUtility.HtmlEncode(line)).Append("</p>");
                html.Append("<video controls preload=\"metadata\" width=\"640\" src=\"").Append(clip).Append("\"></video>")
                    .Append("<p><a href=\"").Append(beforeFile).Append("\">操作前の画像</a> / <a href=\"").Append(afterFile)
                    .Append("\">操作後の画像</a></p></section>\n");
            }
            await File.WriteAllLinesAsync(Path.Combine(stage, "events.jsonl"), rows, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(stage, "session.json"), JsonSerializer.Serialize(new
            {
                tool = "operation-recorder", source = "chulip-video", mode = "Window",
                caption = Path.GetFileNameWithoutExtension(info.Path), description = "録画から作成した手順",
                sourceStartMs = Ms(options.Start), sourceEndMs = Ms(options.End),
                beforeMs = Ms(options.Before), afterMs = Ms(options.After), eventCount = rows.Count,
                marks = "output", markerRadius = 14
            }, Json), ct).ConfigureAwait(false);
            if (transcript.Count != 0)
            {
                string json = JsonSerializer.Serialize(transcript);
                if (Encoding.UTF8.GetByteCount(json) > 8 * 1024 * 1024) throw new IOException("文字起こしが8 MiBを超えています。");
                await File.WriteAllTextAsync(Path.Combine(stage, "transcript.json"), json, ct).ConfigureAwait(false);
            }
            await File.WriteAllTextAsync(Path.Combine(stage, "manual.html"), html.Append("</main></html>").ToString(), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, output);
            return rows.Count;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }

        bool IsMasked(double time) => masks.Any(m => m.IsActive(time) && m.Rect.Rectangle.IntersectsWith(crop.Rectangle));

        async Task Still(double time, string file)
        {
            using var bitmap = await writer.RenderStillAsync(info, new(crop, time, log, render.Overlay)
                { Masks = masks, DrawOverlay = false }, ct).ConfigureAwait(false);
            ExportService.SavePng(bitmap, Path.Combine(stage, file), settings.PngCompression);
        }
    }

    private static async Task<List<Speech>> ReadTranscriptAsync(
        Func<CancellationToken, Task<IReadOnlyList<(double Start, double End, string Text)>>>? speech,
        VideoManualOptions options, IProgress<string>? progress, CancellationToken ct)
    {
        var transcript = new List<Speech>();
        if (speech is not null)
        {
            progress?.Report("音声を文字に起こしています…");
            foreach (var cue in await speech(ct).ConfigureAwait(false))
            {
                long from = Ms(Math.Max(options.Start, cue.Start)), to = Ms(Math.Min(options.End, cue.End));
                if (to > from && !string.IsNullOrWhiteSpace(cue.Text))
                    transcript.Add(new(from, to, cue.Text.Length > 8000 ? cue.Text[..8000] : cue.Text));
            }
            if (transcript.Count == 0) throw new IOException("指定区間に時刻付きの発言がありません。");
        }
        transcript.Sort((a, b) => a.startMs.CompareTo(b.startMs));
        return transcript;
    }

    private static List<string>[] AssignSpeech(InputAction[] actions, IReadOnlyList<Speech> transcript)
    {
        var spoken = new List<string>[actions.Length];
        for (int i = 0; i < spoken.Length; i++) spoken[i] = [];
        int stepIndex = 0;
        foreach (var segment in transcript)
        {
            // OperationRecorderと同じく、直前の操作へ寄せる。最初のクリック前の発言は先頭手順。
            while (stepIndex + 1 < actions.Length && Ms(actions[stepIndex + 1].Time) <= segment.startMs) stepIndex++;
            spoken[stepIndex].Add(segment.text);
        }
        return spoken;
    }

    internal static Func<CancellationToken, Task<IReadOnlyList<(double Start, double End, string Text)>>> Recognizer(
        FfmpegService media, string video, Uri origin, string model) => async ct =>
    {
        using var http = TranscriptionClient.CreateHttpClient();
        try { return await new SubtitleTranscription(new(http), media).RecognizeVideoAsync(video, origin, model, ct).ConfigureAwait(false); }
        catch (System.Net.Http.HttpRequestException) { throw new IOException("TranscriptionServerに接続できません。"); }
    };
}
