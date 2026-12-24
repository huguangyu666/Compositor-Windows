using Compositor.Core;
using System.Diagnostics;
using System.Text.Json;

namespace Compositor.App;

internal sealed record PreparedClothAnimation(Surface Background, Surface Foreground, MeshAnimationClip Mesh);

/// <summary>Optional authoring process; the saved mesh uses the native Core renderer.</summary>
internal static class ClothAnimationBackend
{
    public static string? FindPuppetRoot()
    {
        string? configured = Environment.GetEnvironmentVariable("COMPOSITOR_PUPPET_ROOT");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(Path.Combine(configured, "cape", "cloth.py"))) return Path.GetFullPath(configured);
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            string path = Path.Combine(folder.FullName, "Windows", "prototypes", "puppet");
            if (File.Exists(Path.Combine(path, "cape", "cloth.py"))) return path;
        }
        return null;
    }

    public static async Task<PreparedClothAnimation> PrepareAsync(Surface source, MaskSurface mask, PointD point,
        double radius, double strength, double period, CancellationToken cancellation)
    {
        string puppet = FindPuppetRoot() ?? throw new InvalidOperationException(Loc.T("CL_BackendMissing"));
        string worker = Path.Combine(AppContext.BaseDirectory, "Cloth", "cloth-animation.py");
        if (!File.Exists(worker)) throw new FileNotFoundException("The cloth authoring adapter is missing.", worker);
        string python = Environment.GetEnvironmentVariable("COMPOSITOR_PUPPET_PYTHON") ?? "";
        if (string.IsNullOrWhiteSpace(python))
        {
            python = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python", "Python313", "python.exe");
            if (!File.Exists(python)) python = "python";
        }
        string temporary = Path.Combine(Path.GetTempPath(), "Compositor", "Cloth", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(temporary, "source.png"), await WicImaging.EncodePngAsync(source, cancellation), cancellation);
            await File.WriteAllBytesAsync(Path.Combine(temporary, "mask.png"), await WicImaging.EncodePngAsync(mask, cancellation), cancellation);
            await File.WriteAllTextAsync(Path.Combine(temporary, "input.json"), JsonSerializer.Serialize(new { attachment = new[] { point.X, point.Y }, radius, strength, period }), cancellation);
            var start = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = temporary };
            foreach (string argument in new[] { "-X", "utf8", "-B", worker, temporary, puppet }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("The cloth backend did not start.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
            try { await process.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                if (cancellation.IsCancellationRequested) throw;
                throw new TimeoutException(Loc.T("CL_Timeout"));
            }
            await stdout; string error = await stderr;
            if (process.ExitCode != 0) throw new InvalidOperationException(Loc.T("CL_Failed") + "\n" + error[^Math.Min(error.Length, 1200)..]);
            string clipPath = Path.Combine(temporary, "clip.json");
            if (new FileInfo(clipPath).Length > Limits.ManifestMaxBytes) throw new InvalidDataException("The prepared mesh exceeds the project budget.");
            var mesh = JsonSerializer.Deserialize<MeshAnimationClip>(await File.ReadAllTextAsync(clipPath, cancellation), ManifestJson.Options);
            if (mesh is null || !mesh.IsValid) throw new InvalidDataException(Loc.T("CL_InvalidMesh"));
            var foreground = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(Path.Combine(temporary, "foreground.png"), cancellation), cancellation);
            var background = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(Path.Combine(temporary, "background.png"), cancellation), cancellation);
            return new(background, foreground, mesh);
        }
        finally
        {
            try { Directory.Delete(temporary, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
