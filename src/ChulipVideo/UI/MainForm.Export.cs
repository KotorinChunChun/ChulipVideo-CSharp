using ChulipVideo.Core;
using ChulipVideo.Media;
using ChulipVideo.Export;

namespace ChulipVideo.UI;

public sealed partial class MainForm
{
    private CancellationToken BeginOperation(bool resetProgress = true)
    {
        exportCancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        exporting = true;
        SetBusy(true);
        cancel.Enabled = true;
        if (resetProgress) progress.Value = 0;
        return exportCancel.Token;
    }

    private void EndOperation()
    {
        exporting = false;
        exportCancel?.Dispose();
        exportCancel = null;
        if (closing) return;
        cancel.Enabled = false;
        SetBusy(false);
    }

    private async Task<Bitmap> CurrentImageAsync()
    {
        if(current is null||media is null)throw new InvalidOperationException("先に動画を選択してください。");StopPlaying();
        var source=current;
        // 読込を待つ間の編集が混ざらないよう、合成の指定は先に確定する。
        var context=OutputContext(canvas.Crop,currentTime) with{Options=settings.Overlay with{}};
        return await new ExportService(media).RenderStillAsync(source,context,lifetime.Token);
    }
    private async Task CopyAsync(){using var image=await CurrentImageAsync();Clipboard.SetImage(image);Status($"{image.Width}×{image.Height} の画像をコピーしました。");}
    private async Task SaveImageAsync()
    {
        if(current is null)return;StopPlaying();
        using var dialog=SaveDialog("PNG画像|*.png",$"{Path.GetFileNameWithoutExtension(current.Path)}_{currentTime:0.000}.png",Path.GetDirectoryName(current.Path));
        if (!ChooseNewFile(dialog)) return;
        using var image=await CurrentImageAsync();ExportService.SavePng(image,dialog.FileName,settings.PngCompression);Status("画像を保存しました: "+dialog.FileName);
    }
    // 既存ファイルは常に保護するため、上書き確認は出さずに選択後に別名を求める。
    private static SaveFileDialog SaveDialog(string filter,string fileName,string? directory)=>new(){Filter=filter,FileName=fileName,InitialDirectory=directory??"",OverwritePrompt=false};

    private bool ChooseNewFile(SaveFileDialog dialog)
    {
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        if (!File.Exists(dialog.FileName)) return true;
        MessageBox.Show(this, "既存ファイルを保護するため、新しい名前を指定してください。", WindowTitle.Create("保存先"));
        return false;
    }

    private void BeginExport(ExportKind kind)
    {
        if (current is null || media is null || exporting || loading) return;
        StopPlaying();
        string outputPath;
        if (kind == ExportKind.PngSequence)
        {
            using var dialog = new FolderBrowserDialog { Description = "PNG連番を保存する親フォルダー", UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            outputPath = Path.Combine(dialog.SelectedPath, $"{Path.GetFileNameWithoutExtension(current.Path)}_crops_{DateTime.Now:yyyyMMdd_HHmmss_fff}");
        }
        else
        {
            var ext = kind == ExportKind.Mp4 ? "mp4" : "gif";
            using var dialog = SaveDialog($"{ext.ToUpperInvariant()}|*.{ext}", $"{Path.GetFileNameWithoutExtension(current.Path)}_clip_{DateTime.Now:HHmmss}.{ext}", null);
            if (!ChooseNewFile(dialog)) return;
            outputPath = dialog.FileName;
        }
        var snapshot = settings.Snapshot();
        var request = new ExportRequest(current, canvas.Crop, rangeStart, rangeEnd, outputPath, kind, snapshot)
        {
            Masks = MaskSnapshot(),
            Narration = NarrationLines(kind)
        };
        var token = BeginOperation();
        exportTask = ExportAsync(request, media, events, token);
    }
    private async Task ExportAsync(ExportRequest request,FfmpegService service,EventLog log,CancellationToken token)
    {
        try
        {
            var report = new Progress<ExportProgress>(p =>
            {
                if (closing) return;
                progress.Value = p.Total > 0 ? (int)Math.Clamp(p.Completed * 100L / p.Total, 0, 100) : 0;
                Status(p.Message + $" ({p.Completed}/{p.Total})");
            });
            var result = await new ExportService(service).ExportAsync(request, log, report, token);
            progress.Value = 100;
            Status($"保存完了: {result.FrameCount} フレーム / {result.OutputPath}");
        }
        catch (OperationCanceledException) { Status("書出しを中断しました。"); }
        catch (Exception ex) { if (!closing) ShowError(ex); }
        finally { EndOperation(); }
    }
}
