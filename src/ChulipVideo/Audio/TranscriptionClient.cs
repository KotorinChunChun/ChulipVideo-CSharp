using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ChulipVideo.Audio;

public sealed class TranscriptionClient(HttpClient http)
{
    public const string DefaultUrl = "http://127.0.0.1:8769";

    public static HttpClient CreateHttpClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false
    }) { Timeout = TimeSpan.FromMinutes(20) };

    public static Uri ParseOrigin(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("接続先はパス・認証情報を含まないHTTP/HTTPSのURLを指定してください。");
        return uri;
    }

    public async Task<IReadOnlyList<(double Start, double End, string Text)>> RecognizeAsync(
        Uri origin, string model, Func<CancellationToken, Task<Stream>> extractAudio, CancellationToken ct)
    {
        var health = await RequestAsync(origin, "/api/health", null, null, ct);
        if (!Version.TryParse(Text(health, "serverVersion"), out var version) || version < new Version(0, 1, 17) ||
            !health.TryGetProperty("protocolVersion", out var protocol) || protocol.ValueKind != JsonValueKind.Number ||
            !protocol.TryGetInt32(out int number) || number != 3)
            throw new IOException("TranscriptionServer v0.1.17以降、プロトコル3が必要です。");
        string? mode = Text(health, "authMode");
        if (mode is not ("local" or "lan"))
            throw new IOException("TranscriptionServerのlocalまたはlan認証にのみ対応しています。");
        if (mode == "local" && !origin.IsLoopback)
            throw new IOException("local認証の接続先にはループバックのURLを指定してください。");
        if (!Flag(health, "ready") || !Flag(health, "acceptingJobs"))
            throw new IOException("TranscriptionServerは受付できません。サーバー側の準備・受付状態を確認してください。");
        string token = Text(health, "token") ?? "";
        if (string.IsNullOrWhiteSpace(token) || token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new IOException("TranscriptionServerの一時トークンを取得できませんでした。");

        var models = await RequestAsync(origin, "/v1/models", token, null, ct);
        if (!models.TryGetProperty("data", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new IOException("TranscriptionServerのモデル一覧の形式が不正です。");
        string selected = SelectModel(entries, model);

        await using var audio = await extractAudio(ct);
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(audio);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "audio.wav");
        form.Add(new StringContent(selected), "model");
        form.Add(new StringContent("verbose_json"), "response_format");
        form.Add(new StringContent("segment"), "timestamp_granularities[]");
        var result = await RequestAsync(origin, "/v1/audio/transcriptions", token, form, ct);
        return ReadSegments(result);
    }

    private static string SelectModel(JsonElement entries, string model)
    {
        var available = entries.EnumerateArray().Where(entry =>
            Text(entry, "id") is string id && id.Split('/') is [ { Length: > 0 }, { Length: > 0 } ] &&
            entry.TryGetProperty("x_meeting", out var detail) && detail.ValueKind == JsonValueKind.Object &&
            Text(detail, "task") != "diarization" && !string.IsNullOrWhiteSpace(Text(detail, "timestampType")) &&
            Flag(detail, "runtimeReady") &&
            Text(detail, "availability") is ("installed" or "download_on_first_use") &&
            id == Text(detail, "engineId") + "/" + Text(detail, "modelId")).ToArray();
        string? selected = string.IsNullOrWhiteSpace(model)
            ? Text(available.FirstOrDefault(entry => Text(entry.GetProperty("x_meeting"), "availability") == "installed"), "id")
            : available.Select(entry => Text(entry, "id")).FirstOrDefault(id => id == model);
        if (selected is null)
            throw new IOException("時刻付き認識に対応するローカルモデルを選べません。サーバーのモデル準備とengine/modelの指定を確認してください。");
        return selected;
    }

    private static IReadOnlyList<(double Start, double End, string Text)> ReadSegments(JsonElement result)
    {
        if (!result.TryGetProperty("segments", out var segments) || segments.ValueKind != JsonValueKind.Array)
            throw new IOException("TranscriptionServerが時刻付きの字幕を返しませんでした。");
        var cues = new List<(double Start, double End, string Text)>();
        foreach (var segment in segments.EnumerateArray())
        {
            if (segment.ValueKind != JsonValueKind.Object ||
                !Seconds(segment, "start", out double start) || !Seconds(segment, "end", out double end) || end <= start)
                throw new IOException("TranscriptionServerが無効な字幕時刻を返しました。");
            string? text = Text(segment, "text");
            if (!string.IsNullOrWhiteSpace(text))
                cues.Add((start, end, string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
        }
        return cues.OrderBy(cue => cue.Start).ToArray();
    }

    private async Task<JsonElement> RequestAsync(Uri origin, string path, string? token, HttpContent? content, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(content is null ? HttpMethod.Get : HttpMethod.Post, new Uri(origin, path));
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = content;
        using var response = await http.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
        {
            string reason = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "認証に失敗しました。",
                HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests => "受付できません。",
                _ => "要求が失敗しました。"
            };
            // 応答本文には利用者の音声由来の情報や認証情報が含まれ得る。
            throw new IOException($"TranscriptionServer: {reason} HTTP {(int)response.StatusCode} ({path})");
        }
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            return json.RootElement.Clone();
        }
        catch (JsonException) { throw new IOException("TranscriptionServerの応答形式が不正です。"); }
    }

    private static string? Text(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
    private static bool Flag(JsonElement e, string key) => e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    private static bool Seconds(JsonElement e, string key, out double x)
    {
        x = 0;
        return e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out x) && double.IsFinite(x) && x >= 0 && x <= TimeSpan.FromDays(30).TotalSeconds;
    }
}
