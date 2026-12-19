using System.Text;
using ChulipVideo.Core;
using ChulipVideo.Export;
using ChulipVideo.Media;

namespace ChulipVideo.UI;

/// <summary>複数の区間・マーカーと一括書き出し（R11）。区間とマーカーは動画別設定に属し、上部の「保存」で記録する。</summary>
public sealed partial class MainForm
{
    private List<ClipRegion> clips = [];
    private List<Marker> markers = [];

    private void SyncClips()
    {
        timeline.Markers = markers.Select(m => m.Time).ToArray();
        timeline.ClipRanges = clips.Where(c => c.Enabled).Select(c => (c.Start, c.End)).ToArray();
        timeline.Invalidate();
    }

    private void AddMarker()
    {
        if (current is null) return;
        double time = current.FrameTime(currentTime);
        if (markers.Any(m => Math.Abs(m.Time - time) < 1e-9)) { Status("この位置にはマーカーがあります。"); return; }
        markers.Add(new Marker { Time = time, Label = $"マーカー{markers.Count + 1}" });
        markers = markers.OrderBy(m => m.Time).ToList();
        SyncClips();
        Status($"マーカーを追加しました（{TimecodeUpDown.FormatTimecode((decimal)time)}）。上部の「保存」で動画別設定へ記録します。");
    }

    private void JumpMarker(int direction)
    {
        if (current is null) return;
        double time = current.FrameTime(currentTime);
        var target = direction < 0 ? markers.LastOrDefault(m => m.Time < time - 1e-9) : markers.FirstOrDefault(m => m.Time > time + 1e-9);
        if (target is null) { Status(direction < 0 ? "前のマーカーはありません。" : "次のマーカーはありません。"); return; }
        Seek(target.Time);
        Status($"{target.Label}（{TimecodeUpDown.FormatTimecode((decimal)target.Time)}）");
    }

    private void OpenClipList()
    {
        if (current is null) { Status("先に動画を選択してください。"); return; }
        StopPlaying();
        using var form = new ClipListForm(clips, markers, current, rangeStart, rangeEnd, canvas.Crop, currentTime, Path.GetDirectoryName(current.Path) ?? "");
        if (form.ShowDialog(this) != DialogResult.OK) return;
        clips = form.Clips; markers = form.Markers;
        SyncClips();
        if (form.Apply is ClipRegion apply)
        {
            if (apply.Crop is CropRect crop) SetCrop(crop);
            SetRange(apply.Start, apply.End);
            Status($"区間「{apply.Name}」をトリミング範囲へ反映しました。");
        }
        if (form.Batch is ClipBatchRequest batch) BeginBatch(batch);
    }

    private void BeginBatch(ClipBatchRequest batch)
    {
        if (current is null || media is null || exporting || loading) return;
        var targets = clips.Where(c => c.Enabled).Select(c => c with { }).ToArray();
        if (targets.Length == 0) { Status("有効な区間がありません。"); return; }
        var snapshot = settings.Snapshot();
        var token = BeginOperation();
        exportTask = BatchAsync(targets, batch, current, media, events, canvas.Crop, snapshot, MaskSnapshot(), token);
    }

    /// <summary>1件の失敗で止めず、残りの区間・形式を続けてから結果をまとめて示す。</summary>
    private async Task BatchAsync(ClipRegion[] targets, ClipBatchRequest batch, MediaInfo source, FfmpegService service, EventLog log, CropRect defaultCrop,
        AppSettings snapshot, MaskRegion[] maskSnapshot, CancellationToken token)
    {
        IReadOnlyList<ClipBatchResult> results;
        try
        {
            results = await ClipBatch.RunAsync(service, source, log, targets, batch, defaultCrop, snapshot, maskSnapshot,
                new Progress<string>(message => { if (!closing) Status(message); }), token);
        }
        catch (Exception ex) { if (!closing) ShowError(ex); return; }
        finally { EndOperation(); }
        if (closing) return;
        progress.Value = 100;
        int failed = results.Count(r => !r.Succeeded);
        Status($"一括書き出し: 成功 {results.Count - failed} 件・失敗 {failed} 件");
        var text = new StringBuilder($"一括書き出しが終わりました（成功 {results.Count - failed} 件・失敗 {failed} 件）。\n\n");
        foreach (var r in results) text.Append(r.Succeeded ? "○ " : "× ").Append(r.Clip).Append(" / ").Append(r.Kind).Append("\n　").Append(r.Message).Append('\n');
        MessageBox.Show(this, text.ToString(), WindowTitle.Create("一括書き出し"), MessageBoxButtons.OK, failed == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }
}
