namespace ChulipVideo;

public static class WindowTitle
{
    public static string Create(string? screen = null)
    {
        var v = typeof(WindowTitle).Assembly.GetName().Version!;
        var title = $"ChulipVideo - ver {v.ToString(v.Revision > 0 ? 4 : 3)}";
        return string.IsNullOrWhiteSpace(screen) ? title : $"{screen} - {title}";
    }
}
