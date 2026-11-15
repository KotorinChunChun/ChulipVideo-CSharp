using ChulipVideo.Audio;
using ChulipVideo.Steps;

namespace ChulipVideo.UI;

public sealed partial class StepEditorForm
{
    private Button ExportMenu()
    {
        var button = Tool("書き出し ▼", () => { }, "手順書または動画マニュアルを書き出す");
        var menu = new ContextMenuStrip();
        menu.Items.Add("画像を使った手順書…", null, (_, _) => ExportDocument());
        menu.Items.Add("動画マニュアル…", null, (_, _) => ExportVideoManual());
        button.Click += (_, _) => menu.Show(button, new Point(0, button.Height));
        button.Disposed += (_, _) => menu.Dispose();
        return button;
    }

    private void ExportVideoManual()
    {
        if (busy) return;
        using var dialog = new BrandedForm
        {
            Text = WindowTitle.Create("動画マニュアル"), ClientSize = new Size(540, 212),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, Padding = new Padding(10) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        var effects = new CheckBox { Text = "クリック演出", AutoSize = true, Checked = settings.Overlay.ShowClicks };
        var keys = new CheckBox { Text = "キー字幕", AutoSize = true, Checked = settings.Overlay.ShowKeys };
        var recognize = new CheckBox { Text = "発言を文字に起こす", AutoSize = true };
        var origin = new TextBox { Text = TranscriptionClient.DefaultUrl, Dock = DockStyle.Fill, Enabled = false, AccessibleName = "サーバーURL" };
        var model = new TextBox { Dock = DockStyle.Fill, Enabled = false, AccessibleName = "モデルID" };
        recognize.CheckedChanged += (_, _) => origin.Enabled = model.Enabled = recognize.Checked;
        using var tooltip = new ToolTip();
        tooltip.SetToolTip(recognize, "動画全体の最初の音声を送信し、指定区間内の発言を説明文に使います。");
        tooltip.SetToolTip(model, "engine/model。空欄の場合はサーバーに取得済みのモデルから選びます。");
        grid.Controls.Add(effects, 0, 0);
        grid.Controls.Add(keys, 1, 0);
        grid.Controls.Add(recognize, 0, 1);
        grid.SetColumnSpan(recognize, 2);
        grid.Controls.Add(new Label { Text = "サーバーURL", AutoSize = true }, 0, 2);
        grid.Controls.Add(origin, 1, 2);
        grid.Controls.Add(new Label { Text = "モデル（任意）", AutoSize = true }, 0, 3);
        grid.Controls.Add(model, 1, 3);
        var before = Seconds(settings.Steps.PreSeconds);
        var after = Seconds(settings.Steps.PostSeconds);
        var times = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        times.Controls.AddRange([new Label { Text = "操作前（秒）", AutoSize = true }, before,
            new Label { Text = "操作後（秒）", AutoSize = true }, after]);
        grid.Controls.Add(times, 0, 4);
        grid.SetColumnSpan(times, 2);
        var ok = new Button { Text = "次へ", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
        buttons.Controls.AddRange([ok, cancel]);
        grid.Controls.Add(buttons, 1, 5);
        dialog.Controls.Add(grid);
        dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        using var folder = new FolderBrowserDialog { Description = "動画マニュアルを作成する親フォルダー", UseDescriptionForTitle = true };
        if (folder.ShowDialog(this) != DialogResult.OK) return;
        Uri? server;
        try { server = recognize.Checked ? TranscriptionClient.ParseOrigin(origin.Text.Trim()) : null; }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        if (server is not null && MessageBox.Show(this, $"動画全体の先頭音声を {server.GetLeftPart(UriPartial.Authority)} に送信しますか？",
            WindowTitle.Create("音声送信の確認"), MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        string output = Path.Combine(folder.SelectedPath, Path.GetFileNameWithoutExtension(info.Path) + "_動画マニュアル_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
        var options = new VideoManualOptions(rangeStart, rangeEnd, (double)before.Value, (double)after.Value, effects.Checked, keys.Checked);
        string modelId = model.Text.Trim();
        _ = RunAsync("録画から動画マニュアルを作成しています…", async token =>
        {
            int count = await VideoManual.WriteAsync(media, info, events, output, crop, settings, masks, options,
                server is null ? null : VideoManual.Recognizer(media, info.Path, server, modelId), new Progress<string>(Status), token);
            Status($"{count} 手順を保存しました: {output}");
            if (!IsDisposed) MessageBox.Show(this, output, WindowTitle.Create("動画マニュアルを保存しました"));
        });

        static NumericUpDown Seconds(double value) => new()
        {
            Minimum = .05m, Maximum = 10m, Value = (decimal)Math.Clamp(value, .05, 10),
            Increment = .05m, DecimalPlaces = 2, Width = 68
        };
    }
}
