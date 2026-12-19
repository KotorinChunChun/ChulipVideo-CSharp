using System.Net.Http;
using System.Text;
using ChulipVideo.Core;
using ChulipVideo.Media;

namespace ChulipVideo.Audio;

internal static class TranscriptionCommand
{
    internal static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        const string usage = "--transcribe --video <動画> --output <新規.srt/.vtt> [--server <URL>] [--model <engine/model>] [--ffmpeg <実行ファイル>]";
        if (args is ["--help"]) { Console.WriteLine(usage); return 0; }
        try
        {
            var options = new Dictionary<string, string>();
            for (int i = 0; i < args.Length; i += 2)
            {
                if (i + 1 == args.Length || args[i] is not ("--video" or "--output" or "--server" or "--model" or "--ffmpeg") ||
                    string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                    !options.TryAdd(args[i], args[i + 1])) throw new ArgumentException(usage);
            }
            if (!options.TryGetValue("--video", out var video) || !options.TryGetValue("--output", out var output)) throw new ArgumentException(usage);
            var origin = TranscriptionClient.ParseOrigin(options.GetValueOrDefault("--server", TranscriptionClient.DefaultUrl));
            using var http = TranscriptionClient.CreateHttpClient();
            string ffmpeg = options.GetValueOrDefault("--ffmpeg") ?? FfmpegService.FindExecutable() ??
                throw new IOException("FFmpegを --ffmpeg で指定してください。");
            using var cancel = new ConsoleCancellation();
            int count = new SubtitleTranscription(new(http), new(ffmpeg)).WriteAsync(video, output, origin,
                options.GetValueOrDefault("--model", ""), cancel.Token).GetAwaiter().GetResult();
            Console.WriteLine($"字幕を保存しました: {count} 件");
            return 0;
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("字幕生成を中止したか、応答待ちが時間切れになりました。"); }
        catch (HttpRequestException) { Console.Error.WriteLine("TranscriptionServerに接続できません。URLと通信状態を確認してください。"); }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        return 1;
    }
}
