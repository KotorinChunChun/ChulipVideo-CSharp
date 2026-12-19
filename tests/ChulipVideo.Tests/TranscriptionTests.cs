using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using ChulipVideo.Audio;
using ChulipVideo.Media;

namespace ChulipVideo.Tests;

internal static class TranscriptionTests
{
    private const string Health = """{"serverVersion":"0.1.17","protocolVersion":3,"ready":true,"acceptingJobs":true,"authMode":"local","token":"synthetic-token"}""";
    private const string Models = """
        {"data":[{"id":"haas/test","x_meeting":{"engineId":"haas","modelId":"test","runtimeReady":true,"availability":"installed","timestampType":"vad_utterance"}},
                 {"id":"external/test","x_meeting":{"engineId":"external","modelId":"test","runtimeReady":true,"availability":"provider","timestampType":"api_segment"}}]}
        """;

    public static async Task RunAsync(string ffmpeg, string outputDirectory)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = budget.Token;
        string folder = Path.GetFullPath(Path.Combine(outputDirectory, "音声字幕試験"));
        Directory.CreateDirectory(folder);
        string wav = Path.Combine(folder, "合成音声.wav");
        string video = Path.Combine(folder, "合成動画.mp4");
        await File.WriteAllBytesAsync(wav, await NarrationService.SynthesizeAsync("保存ボタンをクリックします。", null, 1, ct), ct);
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-n",
                     "-f", "lavfi", "-i", "color=c=blue:s=160x90:r=10", "-i", wav,
                     "-shortest", "-c:v", "libx264", "-c:a", "aac", video }) start.ArgumentList.Add(arg);
        using (var process = Process.Start(start) ?? throw new IOException("動画素材を作れません。"))
        {
            var errors = process.StandardError.ReadToEndAsync(ct);
            try { await process.WaitForExitAsync(ct); } catch { if (!process.HasExited) process.Kill(true); throw; }
            Check(process.ExitCode == 0, await errors);
        }

        var media = new FfmpegService(ffmpeg);
        Uri origin = TranscriptionClient.ParseOrigin(TranscriptionClient.DefaultUrl);
        string existing = Path.Combine(folder, "合成動画.srt");
        await File.WriteAllTextAsync(existing, "既存字幕", ct);
        string output = Path.Combine(folder, "合成動画.speech.vtt");
        using var http = new HttpClient(new MockHandler(async (request, token) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/health":
                    Check(request.Headers.Authorization is null, "healthにはトークンを送らない");
                    return Json(Health);
                case "/v1/models":
                    Check(request.Headers.Authorization?.ToString() == "Bearer synthetic-token", "モデル取得のBearer認証");
                    return Json(Models);
                case "/v1/audio/transcriptions":
                    Check(request.Method == HttpMethod.Post && request.Headers.Authorization?.ToString() == "Bearer synthetic-token", "認識のBearer認証");
                    Check(request.Headers.TransferEncodingChunked != true && request.Content!.Headers.ContentLength > 44, "Content-Length付きmultipart");
                    var parts = ((MultipartFormDataContent)request.Content!).ToDictionary(x => x.Headers.ContentDisposition!.Name!.Trim('"'));
                    Check(await parts["model"].ReadAsStringAsync(token) == "haas/test", "engine/modelをそのまま渡す");
                    Check(await parts["response_format"].ReadAsStringAsync(token) == "verbose_json", "時刻付き応答の形式");
                    Check(await parts["timestamp_granularities[]"].ReadAsStringAsync(token) == "segment", "区間時刻");
                    Check(parts["file"].Headers.ContentDisposition!.FileName!.Trim('"') == "audio.wav", "元のファイル名は送らない");
                    var wave = PcmWave.Parse(await parts["file"].ReadAsByteArrayAsync(token));
                    Check(wave is { SampleRate: 16000, Channels: 1, BitsPerSample: 16 } && wave.Duration > .5 && wave.Data.Any(b => b != 0), "抽出した音声だけを送る");
                    return Json("""{"segments":[{"start":0.123,"end":1.25,"text":"保存ボタンをクリックします。"}]}""");
                default: throw new InvalidOperationException("想定外のAPIです。");
            }
        }));
        // 指定IDは完全一致。別の利用可能なモデルへ切り替えて音声を送らない。
        bool missingModelExtracted = false;
        await Reject(() => new TranscriptionClient(http).RecognizeAsync(origin, "haas/missing",
            _ => { missingModelExtracted = true; return Task.FromResult<Stream>(new MemoryStream()); }, ct), "選べません");
        Check(!missingModelExtracted, "未登録モデルでは音声を抽出しない");

        var service = new SubtitleTranscription(new(http), media);
        Check(await service.WriteAsync(video, output, origin, "", ct) == 1, "字幕件数");
        string result = await File.ReadAllTextAsync(output, ct);
        Check(result == "WEBVTT\n\n00:00:00.123 --> 00:00:01.250\n保存ボタンをクリックします。\n\n", "VTT時刻と認識文");
        await Reject(() => service.WriteAsync(video, existing, origin, "", ct), "既に存在");
        Check(await File.ReadAllTextAsync(existing, ct) == "既存字幕", "既存字幕を保持");
        await Reject(() => service.WriteAsync(video, Path.Combine(folder, "外部.srt"), origin, "external/test", ct), "選べません");

        await FailureCase(Health.Replace("\"acceptingJobs\":true", "\"acceptingJobs\":false"), HttpStatusCode.OK, "受付できません", false);
        await FailureCase(Health.Replace("\"protocolVersion\":3", "\"protocolVersion\":2"), HttpStatusCode.OK, "プロトコル3", false);
        await FailureCase(Health, HttpStatusCode.Unauthorized, "認証", false);
        await FailureCase(Health.Replace("\"authMode\":\"local\"", "\"authMode\":\"lan\""), HttpStatusCode.OK, "時刻付き", true);
        Console.WriteLine("PASS 音声字幕: 合成動画→PCM→認証付き認識→VTT、既存字幕保持、受付・プロトコル・認証・時刻なし応答の拒否");

        async Task FailureCase(string health, HttpStatusCode modelStatus, string message, bool send)
        {
            using var failing = new HttpClient(new MockHandler((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath switch
            {
                "/api/health" => Json(health),
                "/v1/models" => new HttpResponseMessage(modelStatus) { Content = new StringContent(Models) },
                "/v1/audio/transcriptions" when send && r.Headers.Authorization?.ToString() == "Bearer synthetic-token" => Json("""{"text":"時刻なし"}"""),
                _ => throw new InvalidOperationException("想定外の送信です。")
            })));
            bool extracted = false;
            await Reject(() => new TranscriptionClient(failing).RecognizeAsync(origin, "haas/test",
                _ => { extracted = true; return Task.FromResult<Stream>(new MemoryStream([1])); }, ct), message);
            Check(extracted == send, "準備・認証・モデル確認に失敗したら抽出しない");
        }
    }

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    private static async Task Reject(Func<Task> action, string expected)
    {
        try { await action(); }
        catch (IOException ex) when (ex.Message.Contains(expected, StringComparison.Ordinal) && !ex.Message.Contains("synthetic-token")) { return; }
        throw new InvalidOperationException("想定した失敗にならなかった: " + expected);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class MockHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }
}
