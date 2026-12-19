using System.Text.Json;

namespace ChulipVideo.Core;

public sealed class SettingsStore(string? path = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public string Path { get; } = path ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KotorinToys", "ChulipVideo", "settings.json");
    public string? Warning { get; private set; }

    public AppSettings Load()
    {
        if (!File.Exists(Path)) return new();
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), Json) ?? throw new InvalidDataException("設定が空です。");
            SettingsNormalizer.Apply(settings);
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            Warning = $"設定を読み込めませんでした。初期値で開始します: {ex.Message}";
            return new();
        }
    }

    public void Save(AppSettings settings)
    {
        if(Warning is not null && File.Exists(Path))
        {
            File.Copy(Path,Path+".corrupt-"+DateTime.Now.ToString("yyyyMMddHHmmssfff")+".json",false);
            Warning=null;
        }
        WriteAtomic(Path, settings);
    }
    public static string VideoPath(string video) => System.IO.Path.ChangeExtension(video, ".chulip.settings.json");

    public static VideoSettings LoadVideo(MediaInfo media, out string? warning)
    {
        warning = null;
        var settings = new VideoSettings { Crop = CropRect.Full(media), Start = 0, End = media.Duration };
        var target = VideoPath(media.Path);
        if (!File.Exists(target)) target = System.IO.Path.ChangeExtension(media.Path, ".settings.json");
        if (!File.Exists(target)) return settings;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(target));
            var root = doc.RootElement;
            if (root.TryGetProperty("crop_rect", out var crop))
            {
                var x = crop.GetProperty("x1").GetInt32(); var y = crop.GetProperty("y1").GetInt32();
                settings.Crop = new(x,y,crop.GetProperty("x2").GetInt32()-x,crop.GetProperty("y2").GetInt32()-y);
                if(root.TryGetProperty("start_time",out var start)) settings.Start = start.GetDouble();
                if(root.TryGetProperty("end_time",out var end)) settings.End = end.GetDouble();
                if(root.TryGetProperty("current_time",out var pos)) settings.Position = pos.GetDouble();
                if(root.TryGetProperty("allow_oversize",out var outside)) settings.AllowOutside = outside.GetBoolean();
            }
            else settings = root.Deserialize<VideoSettings>(Json) ?? throw new InvalidDataException("動画設定が空です。");
            SettingsNormalizer.Apply(settings, media);
            return settings;
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            warning = $"動画設定を読み込めませんでした: {ex.Message}";
            return new() { Crop = CropRect.Full(media), End = media.Duration };
        }
    }

    public static List<MaskRegion> NormalizeMasks(IEnumerable<MaskRegion?>? masks, MediaInfo media) =>
        SettingsNormalizer.NormalizeMasks(masks, media);

    public static List<ClipRegion> NormalizeClips(IEnumerable<ClipRegion?>? clips, MediaInfo media) =>
        SettingsNormalizer.NormalizeClips(clips, media);

    public static List<Marker> NormalizeMarkers(IEnumerable<Marker?>? markers, MediaInfo media) =>
        SettingsNormalizer.NormalizeMarkers(markers, media);

    public static void SaveVideo(MediaInfo info, VideoSettings settings) => WriteAtomic(VideoPath(info.Path),settings);
    private static void WriteAtomic<T>(string path,T value) => AtomicFile.WriteAllText(path,JsonSerializer.Serialize(value,Json));
}
