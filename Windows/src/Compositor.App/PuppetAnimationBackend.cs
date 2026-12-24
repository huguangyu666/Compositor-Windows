using Compositor.Core;
using System.Diagnostics;
using System.Text.Json;

namespace Compositor.App;

internal sealed record PreparedPuppetAnimation(Surface Background, Surface Foreground, MeshAnimationClip Mesh, double MotionRange = 1);

/// <summary>Calls the existing local Puppet Lab; saved projects use native mesh playback.</summary>
internal static class PuppetAnimationBackend
{
    public static Task<PuppetRig[]> DetectAsync(Surface source, CancellationToken cancellation) =>
        RunAsync(source, null, null, "detect", async folder =>
        {
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "people.json"), cancellation));
            var people = new List<PuppetRig>();
            foreach (var person in json.RootElement.EnumerateArray().Take(16))
            {
                var points = person.GetProperty("keypoints").EnumerateArray().ToArray();
                if (points.Length != 17) continue;
                var rig = new PuppetRig();
                for (int i = 0; i < 17; i++)
                {
                    float x = points[i][0].GetSingle(), y = points[i][1].GetSingle(), confidence = points[i][2].GetSingle();
                    if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(confidence)) continue;
                    rig.Joints[i * 3] = Math.Clamp(x, 0, source.Width - 1); rig.Joints[i * 3 + 1] = Math.Clamp(y, 0, source.Height - 1);
                    rig.Joints[i * 3 + 2] = x >= 0 && x < source.Width && y >= 0 && y < source.Height ? Math.Clamp(confidence, 0, 1) : 0;
                }
                people.Add(rig);
            }
            return people.ToArray();
        }, cancellation);

    public static Task<PreparedPuppetAnimation> PrepareAsync(Surface source, MaskSurface? mask, PuppetRig rig, CancellationToken cancellation)
    {
        if (!rig.IsValidFor(source.Width, source.Height)) throw new ArgumentException(Loc.T("PP_NeedJoints"));
        return RunAsync<PreparedPuppetAnimation>(source, mask, rig, "build", async folder =>
        {
            string path = Path.Combine(folder, "clip.json");
            if (new FileInfo(path).Length > Limits.ManifestMaxBytes) throw new InvalidDataException(Loc.T("CL_InvalidMesh"));
            var mesh = JsonSerializer.Deserialize<MeshAnimationClip>(await File.ReadAllTextAsync(path, cancellation), ManifestJson.Options);
            if (mesh?.Puppet is null || !mesh.IsValid) throw new InvalidDataException(Loc.T("CL_InvalidMesh"));
            var foreground = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(Path.Combine(folder, "foreground.png"), cancellation), cancellation);
            var background = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(Path.Combine(folder, "background.png"), cancellation), cancellation);
            if (foreground.Width != source.Width || foreground.Height != source.Height || background.Width != source.Width || background.Height != source.Height)
                throw new InvalidDataException("The prepared puppet changed its source dimensions.");
            using var result = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "result.json"), cancellation));
            double range = result.RootElement.GetProperty("quality").GetProperty("native_range").GetDouble();
            return new(background, foreground, mesh, range);
        }, cancellation);
    }

    internal static async Task<T> RunAsync<T>(Surface source, MaskSurface? mask, object? rig, string operation,
        Func<string, Task<T>> readResult, CancellationToken cancellation)
    {
        string root = ClothAnimationBackend.FindPuppetRoot() ?? throw new InvalidOperationException(Loc.T("CL_BackendMissing"));
        if (!File.Exists(Path.Combine(root, "studio", "engine.py"))) throw new InvalidOperationException(Loc.T("CL_BackendMissing"));
        string worker = Path.Combine(AppContext.BaseDirectory, "Puppet", operation == "bind" ? "puppet-pins.py" : "puppet-animation.py");
        if (!File.Exists(worker)) throw new FileNotFoundException("The puppet authoring adapter is missing.", worker);
        string python = Environment.GetEnvironmentVariable("COMPOSITOR_PUPPET_PYTHON") ?? "";
        if (string.IsNullOrWhiteSpace(python))
        {
            python = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python", "Python313", "python.exe");
            if (!File.Exists(python)) python = "python";
        }
        string folder = Path.Combine(Path.GetTempPath(), "Compositor", "Puppet", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "source.png"), await WicImaging.EncodePngAsync(source, cancellation), cancellation);
            if (mask is not null) await File.WriteAllBytesAsync(Path.Combine(folder, "mask.png"), await WicImaging.EncodePngAsync(mask, cancellation), cancellation);
            if (rig is not null) await File.WriteAllTextAsync(Path.Combine(folder, "input.json"), JsonSerializer.Serialize(rig, ManifestJson.Options), cancellation);
            var start = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = folder };
            start.Environment["HF_HUB_OFFLINE"] = "1"; start.Environment["TRANSFORMERS_OFFLINE"] = "1";
            start.Environment["OMP_NUM_THREADS"] = "2";
            foreach (string argument in new[] { "-X", "utf8", "-B", worker, folder, root, operation }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException(Loc.T("PP_Failed"));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation); deadline.CancelAfter(TimeSpan.FromMinutes(3));
            var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None); await Task.WhenAll(output, error);
                cancellation.ThrowIfCancellationRequested(); throw new TimeoutException(Loc.T("CL_Timeout"));
            }
            await output; string detail = await error;
            if (process.ExitCode != 0) throw new InvalidOperationException(Loc.T("PP_Failed") + "\n" + detail[^Math.Min(detail.Length, 1400)..]);
            cancellation.ThrowIfCancellationRequested(); return await readResult(folder);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
