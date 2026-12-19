using ChulipVideo.Core;
if (args is ["--steps", var ffmpeg, var output])
{
    ChulipVideo.Tests.StepTests.Run(Path.Combine(output, "steps"));
    ChulipVideo.Tests.DocumentTests.Run(Path.Combine(output, "documents"));
    await ChulipVideo.Tests.StepTests.RunMediaAsync(ffmpeg, output);
    await ChulipVideo.Tests.DocumentTests.RunMediaAsync(ffmpeg, output);
    return;
}
if (args is ["--release-version", var expected, var directory])
{
    await ChulipVideo.Tests.ReleaseVersionTests.RunAsync(expected, directory);
    return;
}
if (new CropRect(-3, 20, 800, 600).Clamp(640,480,false) != new CropRect(0,0,640,480)) throw new Exception("クロップ境界が不正です。");
Console.WriteLine("初期モデル検証: 成功");
ChulipVideo.Tests.CanvasTests.Run();
ChulipVideo.Tests.EditingControlTests.Run();
ChulipVideo.Tests.ManagementTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-management-tests"));
ChulipVideo.Tests.SafetyTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-safety-tests"));
ChulipVideo.Tests.FoundationTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-foundation-tests"));
ChulipVideo.Tests.StepTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-step-tests"));
ChulipVideo.Tests.MaskTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-mask-tests"));
ChulipVideo.Tests.DocumentTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-document-tests"));
ChulipVideo.Tests.EffectsTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-effects-tests"));
ChulipVideo.Tests.IdleTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-idle-tests"));
ChulipVideo.Tests.ClipTests.Run(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-clip-tests"));
await ChulipVideo.Tests.RecognitionTests.RunAsync(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-recognition-tests"));
await ChulipVideo.Tests.AiTests.RunAsync(Path.Combine(args.Length >= 2 ? args[1] : Path.GetTempPath(), "chulip-ai-tests"));
if(args.Length>=2)
{
    Directory.CreateDirectory(args[1]);
    ChulipVideo.Tests.SettingsTests.Run(args[1]);
    await ChulipVideo.Tests.MediaTests.RunAsync(args[0],args[1]);
    await ChulipVideo.Tests.CliExportTests.RunAsync(args[0],args[1]);
    await ChulipVideo.Tests.TranscriptionTests.RunAsync(args[0],args[1]);
    await ChulipVideo.Tests.ExportTests.RunAsync(args[0],args[1]);
    await ChulipVideo.Tests.FoundationTests.RunMediaAsync(args[0],args[1]);
    await ChulipVideo.Tests.StepTests.RunMediaAsync(args[0],args[1]);
    await ChulipVideo.Tests.MaskTests.RunMediaAsync(args[0],args[1]);
    await ChulipVideo.Tests.DocumentTests.RunMediaAsync(args[0],args[1]);
    await ChulipVideo.Tests.EffectsTests.RunMediaAsync(args[0],args[1]);
    await ChulipVideo.Tests.IdleTests.RunMediaAsync(args[0],args[1]);
    await ChulipVideo.Tests.ClipTests.RunMediaAsync(args[0],args[1]);
    await ChulipVideo.Tests.RecognitionTests.RunMediaAsync(args[0],args[1]);
    await ChulipVideo.Tests.AiTests.RunMediaAsync(args[0],args[1]);
}
