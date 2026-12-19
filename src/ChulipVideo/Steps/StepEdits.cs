using ChulipVideo.Core;

namespace ChulipVideo.Steps;

/// <summary>一覧から受け取る複数のインデックスは昇順。選択と再描画は画面側で行う。</summary>
internal static class StepEdits
{
    internal static int Insert(List<StepItem> steps, double time, CropRect crop)
    {
        var step = new StepItem
        {
            Time = time, FrameTime = time, DescriptionSource = "Manual",
            X = crop.X + crop.Width / 2, Y = crop.Y + crop.Height / 2
        };
        int index = steps.FindIndex(item => item.Time > time);
        if (index < 0) index = steps.Count;
        steps.Insert(index, step);
        return index;
    }

    internal static void Remove(List<StepItem> steps, ReadOnlySpan<int> indices)
    {
        for (int i = indices.Length - 1; i >= 0; i--) steps.RemoveAt(indices[i]);
    }

    internal static void Merge(List<StepItem> steps, int[] indices)
    {
        var first = steps[indices[0]];
        first.Description = string.Join("\n", indices.Select(i => steps[i].Description).Where(d => d.Length > 0));
        first.DescriptionSource = "Manual";
        Remove(steps, indices.AsSpan(1));
    }

    internal static bool Move(List<StepItem> steps, int index, int direction)
    {
        int target = index + direction;
        if (target < 0 || target >= steps.Count) return false;
        (steps[index], steps[target]) = (steps[target], steps[index]);
        return true;
    }
}
