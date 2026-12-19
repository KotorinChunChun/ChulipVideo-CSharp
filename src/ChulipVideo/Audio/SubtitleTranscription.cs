using System.Text;
using ChulipVideo.Export;
using ChulipVideo.Media;

namespace ChulipVideo.Audio;

public sealed class SubtitleTranscription(TranscriptionClient client, FfmpegService media)
{
    public Task<IReadOnlyList<(double Start, double End, string Text)>> RecognizeVideoAsync(
        string video, Uri origin, string model, CancellationToken ct) =>
        client.RecognizeAsync(origin, model, token => ExtractAsync(Path.GetFullPath(video), token), ct);

    public async Task<int> WriteAsync(string video, string output, Uri origin, string model, CancellationToken ct)
    {
        video = Path.GetFullPath(video);
        output = Path.GetFullPath(output);
        string extension = Path.GetExtension(output).ToLowerInvariant();
        if (extension is not (".vtt" or ".srt")) throw new ArgumentException("保存先には.srtか.vttを指定してください。");
        if (!File.Exists(video)) throw new FileNotFoundException("入力動画が見つかりません。");
        if (!Directory.Exists(Path.GetDirectoryName(output))) throw new DirectoryNotFoundException("保存先フォルダーがありません。");
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException("字幕の保存先は既に存在します。");

        var cues = await RecognizeVideoAsync(video, origin, model, ct);
        var usable = cues.Where(cue => Math.Round(cue.End * 1000) - Math.Round(cue.Start * 1000) >= 1 && cue.End - cue.Start >= .001)
            .Select(cue => (cue.Start, cue.End, cue.Text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"))).ToArray();
        if (usable.Length == 0) throw new IOException("時刻付きの発話を認識できませんでした。字幕は作成していません。");
        string stage = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(stage, EventLog.FormatSubtitles(usable, extension == ".vtt"), new UTF8Encoding(false), ct);
            ct.ThrowIfCancellationRequested();
            File.Move(stage, output, overwrite: false);
        }
        finally { File.Delete(stage); }
        return usable.Length;
    }

    private async Task<Stream> ExtractAsync(string video, CancellationToken ct)
    {
        string path = Path.Combine(Path.GetTempPath(), "chulip-audio-" + Guid.NewGuid().ToString("N") + ".wav");
        // ファイルは所有ハンドルの終了時に削除する。FFmpegにはパスでなく標準出力への書き出しを指示する。
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            await using var ffmpeg = FfmpegProcess.Start(media.Executable,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-copyts", "-start_at_zero", "-i", video,
                 "-map", "0:a:0", "-vn", "-sn", "-dn", "-af", "aresample=async=1:first_pts=0",
                 "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1"]);
            // WAVの長さを確定してから送るため、抽出中はPCMを書き溜め、最後にヘッダーを設定する。
            stream.Position = 44;
            byte[] buffer = new byte[65536];
            int count;
            while ((count = await ffmpeg.Output.ReadAsync(buffer, deadline.Token)) > 0)
            {
                if (stream.Position + count > 44L + 16000 * 2 * 3600)
                    throw new IOException("字幕生成に送信できる音声は60分までです。");
                await stream.WriteAsync(buffer.AsMemory(0, count), deadline.Token);
            }
            await ffmpeg.WaitForSuccessAsync(deadline.Token);
            int length = checked((int)stream.Length - 44);
            if (length <= 0 || length % 2 != 0) throw new IOException("動画に有効な音声がありません。");
            var header = new PcmWave(1, 16000, 16, []).ToBytes();
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), length + 36);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), length);
            stream.Position = 0;
            await stream.WriteAsync(header, deadline.Token);
            stream.Position = 0;
            return stream;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await stream.DisposeAsync();
            throw new TimeoutException("動画の音声抽出が制限時間内に完了しませんでした。");
        }
        catch { await stream.DisposeAsync(); throw; }
    }
}
