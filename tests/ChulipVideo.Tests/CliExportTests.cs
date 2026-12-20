using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChulipVideo.Core;

namespace ChulipVideo.Tests;

internal static class CliExportTests
{
    internal static async Task RunAsync(string ffmpeg, string directory)
    {
        // MediaTestsが生成した、前半が赤・後半が青の10fps動画を使う。
        string video = Path.GetFullPath(Path.Combine(directory, "色変化 日本語.mp4"));
        string output = Path.GetFullPath(Path.Combine(directory, "CLI 出力"));
        Directory.CreateDirectory(output);
        string png = Path.Combine(output, "単一.png");
        string gif = Path.Combine(output, "区間.gif");
        ffmpeg = Path.GetFullPath(ffmpeg);
        string assembly = typeof(MediaInfo).Assembly.Location;
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        Task<(int Code, string Output, string Error)> Export(string format, string path, string crop, params string[] times) =>
            RunProcess(dotnet, [assembly, "--export", format, "--video", video, "--ffmpeg", ffmpeg,
                "--crop", crop, "--output", path, ..times]);

        foreach (var (arguments, error) in new (string[], string)[]
        {
            (["--export", "png", "--at", "0", "--at", "1"], "無効または重複した引数: --at"),
            (["--transcribe", "--video", " ", "--output", png], "--transcribe --video"),
            (["--video-manual", "--click-effects", "--click-effects"], "引数が重複しています: --click-effects"),
            (["--video-manual", "--video", video, "--output", output, "--model", "test/test"], "--video-manual --video")
        })
        {
            var failure = await RunProcess(dotnet, [assembly, ..arguments]);
            Check(failure.Code == 1 && failure.Error.Contains(error), "CLI引数エラー: " + error);
        }

        var still = await Export("png", png, "8,10,48,32", "--at", "1.25");
        CheckResult(still, png, 1);
        using (var image = new Bitmap(png))
        {
            Check(image.Size == new Size(48, 32), "PNGの実寸");
            Color pixel = image.GetPixel(24, 16);
            Check(pixel.B > 200 && pixel.R < 40, "指定時刻の青いフレームを取得");
        }

        var clip = await Export("gif", gif, "8,10,48,32", "--start", "0.95", "--end", "1.16");
        CheckResult(clip, gif, 3);
        // CLIの自己申告とは別に、出力GIFを実際にデコードして寸法と枚数を測る。
        var decoded = await RunProcess(ffmpeg, ["-hide_banner", "-loglevel", "error", "-nostdin",
            "-i", gif, "-map", "0:v:0", "-f", "framemd5", "pipe:1"]);
        Check(decoded.Code == 0, "GIFのデコード: " + decoded.Error);
        Check(Regex.IsMatch(decoded.Output, @"(?m)^#dimensions 0: 48x32\r?$"), "GIFの実寸");
        Check(Regex.Matches(decoded.Output, @"(?m)^\s*0,").Count == 3, "GIFの実デコード枚数");

        byte[] original = File.ReadAllBytes(png);
        var duplicate = await Export("png", png, "8,10,48,32", "--at", "0.1");
        Check(duplicate.Code != 0 && duplicate.Error.Contains("既に存在") &&
            original.AsSpan().SequenceEqual(File.ReadAllBytes(png)), "既存のPNGを変更しない");
        string invalid = Path.Combine(output, "範囲外.gif");
        var rejected = await Export("gif", invalid, "140,10,48,32", "--start", "0.95", "--end", "1.16");
        Check(rejected.Code != 0 && rejected.Error.Contains("クロップ") && !File.Exists(invalid), "枠外クロップを拒否");
        var invalidTime = await Export("gif", invalid, "8,10,48,32", "--start", "1.16", "--end", "0.95");
        Check(invalidTime.Code != 0 && invalidTime.Error.Contains("時刻・区間") && !File.Exists(invalid), "逆順の区間を拒否");
        Check(Directory.GetFiles(output).Length == 2, "出力は指定した2ファイルだけ");
        Console.WriteLine("CLI出力検証: 成功（PNG 48×32・1枚・青、GIF 48×32・3フレーム、既存保護、枠外と逆順区間の拒否）");
    }

    private static void CheckResult((int Code, string Output, string Error) result, string path, int count)
    {
        Check(result.Code == 0, "出力コマンド: " + result.Error);
        using var json = JsonDocument.Parse(result.Output);
        var value = json.RootElement;
        Check(value.GetProperty("output").GetString() == path && value.GetProperty("width").GetInt32() == 48 &&
            value.GetProperty("height").GetInt32() == 32 && value.GetProperty("frameCount").GetInt32() == count,
            "JSON出力の寸法と枚数");
    }

    private static async Task<(int Code, string Output, string Error)> RunProcess(string executable, string[] args)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("CLI試験プロセスを起動できませんでした。");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // 1回のCLI呼び出しには複数のFFmpeg起動と出力の検査が含まれる。
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3)); }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        return (process.ExitCode, await output, await error);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("CLI出力検証失敗: " + message);
    }
}
