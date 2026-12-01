using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text.Json;
using ChulipVideo.Core;
using ChulipVideo.UI;

namespace ChulipVideo.Tests;

internal static class ReleaseVersionTests
{
    public static async Task RunAsync(string expected, string directory)
    {
        Directory.CreateDirectory(directory);
        var assembly = typeof(WindowTitle).Assembly;
        var numeric = Version.Parse(expected);
        var fileVersion = numeric.Revision < 0 ? new Version(numeric.Major, numeric.Minor, numeric.Build, 0) : numeric;
        Check(assembly.GetName().Version == fileVersion, "製品アセンブリ版");
        Check(Assembly.GetEntryAssembly()!.GetName().Version == fileVersion, "IPCを実行するプロセスの版");
        Check(FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion == fileVersion.ToString(), "DLLのファイル版");
        Check(WindowTitle.Create("設定") == $"設定 - ChulipVideo - ver {expected}", "タイトルの全成分");
        var defaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KotorinToys", "ChulipVideo", "settings.json");
        Check(new SettingsStore().Path == defaultPath, "既存の設定保存先");

        string settingsPath = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(settingsPath);
        if (!File.Exists(settingsPath)) store.Save(new AppSettings { PngCompression = 7, Speed = 1.5 });
        string historyPath = Path.Combine(directory, "sample.chulip.steps.json");
        if (!File.Exists(historyPath)) File.WriteAllText(historyPath, "{\"Description\":\"既存の手順\"}");
        byte[] history = File.ReadAllBytes(historyPath);
        var initial = store.Load();
        Check(initial.PngCompression == 7 && initial.Speed == 1.5, "旧版で保存した設定の読込");

        string id = "chulip-video-correction-" + Guid.NewGuid().ToString("N");
        var endpointType = assembly.GetType("KotorinToys.Integration.ManagementEndpoint", throwOnError: true)!;
        string pipeName = (string)endpointType.GetMethod("PipeName")!.Invoke(null, [id])!;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MainForm? window = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm(store, initial, null);
                window = form;
                var contextType = assembly.GetType("KotorinToys.Integration.ManagedToolContext", throwOnError: true)!;
                using var context = (ApplicationContext)Activator.CreateInstance(contextType,
                    [id, form, true, new Func<string?>(() => null)])!;
                Check(!form.Visible, "管理起動で画面を表示しない");
                Check(form.Text == $"ChulipVideo - ver {expected}", "主画面の版");
                ready.SetResult();
                Application.Run(context);
            }
            catch (Exception error)
            {
                failure = error;
                ready.TrySetException(error);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var status = await RequestAsync(pipeName, "status");
            Check(status.RootElement.GetProperty("version").GetString() == expected, "管理IPCの全成分");
            Check(status.RootElement.GetProperty("ready").GetBoolean(), "管理IPCの準備完了");
            Check(status.RootElement.GetProperty("pid").GetInt32() == Environment.ProcessId, "隔離プロセスのPID");
            using var stopped = await RequestAsync(pipeName, "stop");
            Check(stopped.RootElement.GetProperty("result").GetString() == "accepted", "正常終了の受理");
            Check(thread.Join(TimeSpan.FromSeconds(10)), "正常終了の完了");
            if (failure is not null) throw new Exception("版検証の管理起動に失敗しました。", failure);
        }
        finally
        {
            if (thread.IsAlive && window is { IsDisposed: false, IsHandleCreated: true })
            {
                window.BeginInvoke(new Action(window.Close));
                thread.Join(TimeSpan.FromSeconds(10));
            }
        }
        var saved = store.Load();
        Check(saved.PngCompression == 7 && saved.Speed == 1.5, "正常終了後の設定保持");
        Check(history.SequenceEqual(File.ReadAllBytes(historyPath)), "既存手順の保持");
        File.WriteAllText(Path.Combine(directory, expected + ".json"), JsonSerializer.Serialize(new
        {
            version = expected, assemblyVersion = fileVersion.ToString(), title = WindowTitle.Create(),
            ipc = "status/stop", settingsPreserved = true, historyPreserved = true
        }));
        Console.WriteLine($"PASS 訂正版 {expected}: 実ファイル版・タイトル・隔離IPC・正常終了・設定と手順の保持");
    }

    private static async Task<JsonDocument> RequestAsync(string pipeName, string command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { command, expectedPid = Environment.ProcessId }));
        return JsonDocument.Parse(await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("IPC応答がありません。"));
    }

    private static void Check(bool result, string description)
    {
        if (!result) throw new Exception("訂正版の検証に失敗しました: " + description);
    }
}
