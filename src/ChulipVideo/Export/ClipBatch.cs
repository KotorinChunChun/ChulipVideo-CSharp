using ChulipVideo.Core;
using ChulipVideo.Export;
using ChulipVideo.Media;
using ChulipVideo.Steps;

// 既存の公開型名を保つ。処理本体は画面に依存しない。
namespace ChulipVideo.UI;

[Flags]
public enum ClipBatchKind { None = 0, PngSequence = 1, Mp4 = 2, Gif = 4, Steps = 8 }

public sealed record ClipBatchRequest(ClipBatchKind Kinds, string Folder);
public sealed record ClipBatchResult(string Clip, string Kind, bool Succeeded, string Message);

/// <summary>区間ごとに選んだ形式を順に書き出す。出力名は「動画名_区間名」。</summary>
public static class ClipBatch
{
    public static async Task<IReadOnlyList<ClipBatchResult>> RunAsync(FfmpegService service, MediaInfo source, EventLog log, IReadOnlyList<ClipRegion> targets,
        ClipBatchRequest batch, CropRect defaultCrop, AppSettings settings, IReadOnlyList<MaskRegion> masks, IProgress<string>? progress, CancellationToken token)
    {
        var results = new List<ClipBatchResult>();
        var export = new ExportService(service);
        var kinds = new[] { (ClipBatchKind.PngSequence, "PNG連番"), (ClipBatchKind.Mp4, "MP4"), (ClipBatchKind.Gif, "GIF"), (ClipBatchKind.Steps, "手順書") }
            .Where(k => batch.Kinds.HasFlag(k.Item1)).ToArray();
        string video = Path.GetFileNameWithoutExtension(source.Path);
        for (int i = 0; i < targets.Count; i++)
        {
            var clip = targets[i];
            var crop = clip.Crop ?? defaultCrop;
            string name = StepDocumentWriter.SafeName($"{video}_{clip.Name}");
            foreach (var (kind, label) in kinds)
            {
                if (token.IsCancellationRequested) { results.Add(new(clip.Name, label, false, "中断しました。")); continue; }
                progress?.Report($"一括書き出し {i + 1} / {targets.Count}: {clip.Name}（{label}）");
                try
                {
                    results.Add(await WriteAsync(clip, crop, name, kind, label));
                }
                catch (OperationCanceledException) { results.Add(new(clip.Name, label, false, "中断しました。")); }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
                { results.Add(new(clip.Name, label, false, ex.Message)); }
            }
        }
        return results;

        async Task<ClipBatchResult> WriteAsync(ClipRegion clip, CropRect crop, string name, ClipBatchKind kind, string label)
        {
            if (kind == ClipBatchKind.Steps)
            {
                var document = await StepDetector.DetectAsync(service, source, log, clip.Start, clip.End, crop, settings, null, token).ConfigureAwait(false);
                if (document.Steps.Count == 0) return new(clip.Name, label, false, "区間内に手順となる操作がありません。");
                var formats = StepDocumentFormat.Markdown | StepDocumentFormat.Html | StepDocumentFormat.Word | (EdgePdf.FindEdge() is null ? 0 : StepDocumentFormat.Pdf);
                var result = await StepDocumentWriter.ExportAsync(service, source, log, document, settings, masks, new(clip.Name, formats, batch.Folder, name + "_手順書"), null, token).ConfigureAwait(false);
                return new(clip.Name, label, true, result.Directory + (result.PdfWarning is null ? "" : "（" + result.PdfWarning + "）"));
            }

            var (exportKind, suffix) = kind switch
            {
                ClipBatchKind.Mp4 => (ExportKind.Mp4, ".mp4"),
                ClipBatchKind.Gif => (ExportKind.Gif, ".gif"),
                _ => (ExportKind.PngSequence, "_連番")
            };
            string path = Path.Combine(batch.Folder, name + suffix);
            var done = await export.ExportAsync(new ExportRequest(source, crop, clip.Start, clip.End, path, exportKind, settings) { Masks = masks }, log, null, token).ConfigureAwait(false);
            return new(clip.Name, label, true, $"{done.OutputPath}（{done.FrameCount} フレーム）");
        }
    }
}
