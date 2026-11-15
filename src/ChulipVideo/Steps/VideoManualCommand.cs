using System.Globalization;
using System.Text;
using ChulipVideo.Audio;
using ChulipVideo.Core;
using ChulipVideo.Export;
using ChulipVideo.Media;

namespace ChulipVideo.Steps;

internal static class VideoManualCommand
{
    internal static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        const string usage = "--video-manual --video <録画> --output <新規フォルダー> [--ffmpeg <exe>] [--start <秒>] [--end <秒>] [--before <秒>] [--after <秒>] [--click-effects] [--key-captions] [--transcribe [--server <URL>] [--model <engine/model>]]";
        if (args is ["--help"]) { Console.WriteLine(usage); return 0; }
        try
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                string key = args[i];
                bool flag = key is "--click-effects" or "--key-captions" or "--transcribe";
                if (!flag && key is not ("--video" or "--output" or "--ffmpeg" or "--start" or "--end" or "--before" or "--after" or "--server" or "--model"))
                    throw new ArgumentException(usage);
                if (!flag && (i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)))
                    throw new ArgumentException(usage);
                if (!options.TryAdd(key, flag ? "" : args[++i])) throw new ArgumentException("引数が重複しています: " + key);
            }
            if (!options.TryGetValue("--video", out string? video) || !options.TryGetValue("--output", out string? output) ||
                (!options.ContainsKey("--transcribe") && (options.ContainsKey("--server") || options.ContainsKey("--model"))))
                throw new ArgumentException(usage);
            double Value(string key, double fallback) => !options.TryGetValue(key, out string? raw) ? fallback :
                double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
                    ? value : throw new ArgumentException("秒数が無効です: " + key);

            using var cancel = new CancellationTokenSource();
            ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancel.Cancel(); };
            Console.CancelKeyPress += handler;
            try
            {
                var media = new FfmpegService(options.GetValueOrDefault("--ffmpeg") ?? FfmpegService.FindExecutable() ??
                    throw new IOException("FFmpegを指定してください。"));
                var info = media.ProbeAsync(video, cancel.Token).GetAwaiter().GetResult();
                var settings = new AppSettings();
                var log = EventLog.Load(Path.ChangeExtension(info.Path, ".tsv"));
                var speech = options.ContainsKey("--transcribe") ? VideoManual.Recognizer(media, info.Path,
                    TranscriptionClient.ParseOrigin(options.GetValueOrDefault("--server", TranscriptionClient.DefaultUrl)),
                    options.GetValueOrDefault("--model", "")) : null;
                int count = VideoManual.WriteAsync(media, info, log, output, CropRect.Full(info), settings, [],
                    new(Value("--start", 0), Value("--end", info.Duration), Value("--before", settings.Steps.PreSeconds),
                        Value("--after", settings.Steps.PostSeconds), options.ContainsKey("--click-effects"), options.ContainsKey("--key-captions")),
                    speech, null, cancel.Token).GetAwaiter().GetResult();
                Console.WriteLine($"動画マニュアルを保存しました: {count} 手順");
                return 0;
            }
            finally { Console.CancelKeyPress -= handler; }
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("中断したか応答が時間切れになりました。"); }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        return 1;
    }
}
