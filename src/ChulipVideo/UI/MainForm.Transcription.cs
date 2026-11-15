using System.Net.Http;
using ChulipVideo.Audio;
using ChulipVideo.Media;

namespace ChulipVideo.UI;

public sealed partial class MainForm
{
    private void BeginTranscription() => RunUiAsync(ChooseTranscriptionAsync);

    private async Task ChooseTranscriptionAsync()
    {
        if (current is not { } source || media is not { } ffmpeg || loading || exporting || closing)
        {
            Status("音声字幕を作る動画を開いてください。");
            return;
        }
        StopPlaying();
        using var connection = new BrandedForm
        {
            Text = WindowTitle.Create("音声から字幕"), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ClientSize = new Size(540, 138)
        };
        var url = new TextBox { Text = TranscriptionClient.DefaultUrl, AccessibleName = "サーバーURL", Dock = DockStyle.Fill };
        var model = new TextBox { AccessibleName = "モデルID（engine/model）", Dock = DockStyle.Fill };
        tips.SetToolTip(model, "空欄は取得済みのローカルモデルから選択。指定したモデルは初回取得が必要な場合があります。");
        var next = new Button { Text = "次へ", DialogResult = DialogResult.OK, AutoSize = true };
        var back = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.Controls.Add(new Label { Text = "サーバーURL", AutoSize = true }, 0, 0);
        grid.Controls.Add(url, 1, 0);
        grid.Controls.Add(new Label { Text = "モデル（任意）", AutoSize = true }, 0, 1);
        grid.Controls.Add(model, 1, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.AddRange([next, back]);
        grid.Controls.Add(actions, 1, 2);
        connection.Controls.Add(grid);
        connection.AcceptButton = next;
        connection.CancelButton = back;
        if (connection.ShowDialog(this) != DialogResult.OK) return;
        var origin = TranscriptionClient.ParseOrigin(url.Text.Trim());
        using var dialog = SaveDialog("SRT字幕|*.srt|WebVTT字幕|*.vtt",
            Path.GetFileNameWithoutExtension(source.Path) + "-音声字幕", Path.GetDirectoryName(source.Path));
        dialog.AddExtension = false;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string output = Path.GetExtension(dialog.FileName).ToLowerInvariant() is ".srt" or ".vtt"
            ? dialog.FileName : dialog.FileName + (dialog.FilterIndex == 2 ? ".vtt" : ".srt");
        if (MessageBox.Show(this,
            $"動画全体の先頭の音声トラックを {origin.GetLeftPart(UriPartial.Authority)} に送信して字幕を生成します。送信しますか？",
            WindowTitle.Create("音声の送信"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        exportCancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        exporting = true;
        SetBusy(true);
        cancel.Enabled = true;
        progress.Value = 0;
        Status("音声字幕を生成中…");
        exportTask = TranscribeAsync(ffmpeg, source.Path, output, origin, model.Text.Trim(), exportCancel.Token);
        await exportTask;
    }

    private async Task TranscribeAsync(FfmpegService ffmpeg, string video, string output, Uri origin, string model, CancellationToken ct)
    {
        try
        {
            using var http = TranscriptionClient.CreateHttpClient();
            int count = await new SubtitleTranscription(new(http), ffmpeg).WriteAsync(video, output, origin, model, ct);
            if (!closing) { progress.Value = 100; Status($"字幕を保存しました: {count} 件 / {output}"); }
        }
        catch (OperationCanceledException) { if (!closing) Status(ct.IsCancellationRequested ? "字幕生成を中断しました。" : "字幕生成の応答待ちが時間切れになりました。"); }
        catch (HttpRequestException) { if (!closing) ShowError(new IOException("TranscriptionServerに接続できません。URLと通信状態を確認してください。")); }
        catch (Exception ex) { if (!closing) ShowError(ex); }
        finally
        {
            exporting = false;
            exportCancel?.Dispose();
            exportCancel = null;
            if (!closing) { cancel.Enabled = false; SetBusy(false); }
        }
    }
}
