using System.Globalization;
using System.Text;
using System.Text.Json;
using ChulipVideo.Core;
using ChulipVideo.Media;

namespace ChulipVideo.Export;

internal static class ExportCommand
{
    private const string Usage = """
        --export png --video <動画> --at <秒> --crop <X,Y,幅,高さ> --output <新規.png> [--ffmpeg <実行ファイル>]
        --export gif --video <動画> --start <秒> --end <秒> --crop <X,Y,幅,高さ> --output <新規.gif> [--ffmpeg <実行ファイル>]
        """;

    internal static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["--help"]) { Console.WriteLine(Usage); return 0; }
        try
        {
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
            Console.CancelKeyPress += cancel;
            try { RunAsync(args, cancellation.Token).GetAwaiter().GetResult(); }
            finally { Console.CancelKeyPress -= cancel; }
            return 0;
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("出力を中断しました。"); return 1; }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    private static async Task RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is not ("png" or "gif"))
            throw new ArgumentException(Usage);
        bool png = args[0] == "png";
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i += 2)
        {
            string name = args[i];
            if (!(name is "--video" or "--crop" or "--output" or "--ffmpeg" ||
                  (png ? name == "--at" : name is "--start" or "--end")) ||
                i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(name, args[i + 1]))
                throw new ArgumentException("無効または重複した引数: " + name);
        }
        string Required(string name) => options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException("必須の引数がありません: " + name);
        double Seconds(string name) =>
            double.TryParse(Required(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double time) &&
            double.IsFinite(time) && time >= 0 ? time : throw new ArgumentException("秒数が無効です: " + name);

        string video = Path.GetFullPath(Required("--video"));
        string output = Path.GetFullPath(Required("--output"));
        if (!Path.GetExtension(output).Equals("." + args[0], StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("出力ファイルの拡張子を指定形式に合わせてください。");
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("保存先は既に存在します: " + output);
        if (!Directory.Exists(Path.GetDirectoryName(output)))
            throw new DirectoryNotFoundException("保存先フォルダーを作成してください。");
        var parts = Required("--crop").Split(',');
        var bounds = new int[4];
        if (parts.Length != bounds.Length)
            throw new ArgumentException("クロップは X,Y,幅,高さ の順に指定してください。");
        for (int i = 0; i < bounds.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out bounds[i]))
                throw new ArgumentException("クロップには整数を指定してください。");
        var crop = new CropRect(bounds[0], bounds[1], bounds[2], bounds[3]);
        double start = Seconds(png ? "--at" : "--start");
        double end = png ? start : Seconds("--end");
        string executable = options.ContainsKey("--ffmpeg") ? Path.GetFullPath(Required("--ffmpeg")) :
            FfmpegService.FindExecutable() ?? throw new FileNotFoundException("FFmpegを --ffmpeg で指定してください。");
        var media = new FfmpegService(executable);
        var info = await media.ProbeAsync(video, ct).ConfigureAwait(false);
        if (crop != crop.Clamp(info.Width, info.Height, false))
            throw new ArgumentException("クロップを動画内の有効な範囲にしてください。");
        if (start >= info.Duration || (!png && (end <= start || end > info.Duration)))
            throw new ArgumentException("時刻・区間を動画内に指定してください。");

        var service = new ExportService(media);
        var settings = new AppSettings();
        int frameCount;
        if (png)
        {
            using var image = await service.RenderStillAsync(info, new(crop, start, EventLog.Empty, settings.Overlay), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            ExportService.SavePng(image, output, settings.PngCompression);
            frameCount = 1;
        }
        else
        {
            var request = new ExportRequest(info, crop, start, end, output, ExportKind.Gif, settings);
            frameCount = (await service.ExportAsync(request, EventLog.Empty, null, ct).ConfigureAwait(false)).FrameCount;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { output, width = crop.Width, height = crop.Height, frameCount }));
    }
}
