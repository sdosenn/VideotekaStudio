using System.Diagnostics;

using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed record AudioAnalysis(float[] Waveform, float[] LeftLevels, float[] RightLevels);

public sealed class AudioWaveformService
{
    public Task<AudioAnalysis> BuildAsync(string path, double durationSeconds, int pointCount = 6000, CancellationToken cancellationToken = default) =>
        Task.Run(() => BuildCoreAsync(path, durationSeconds, pointCount, cancellationToken), cancellationToken);

    private static async Task<AudioAnalysis> BuildCoreAsync(string path, double durationSeconds, int pointCount, CancellationToken cancellationToken)
    {
        const int sampleRate = 48000;
        var expectedSamples = Math.Max(1L, (long)Math.Ceiling(durationSeconds * sampleRate));
        var points = new float[Math.Max(100, pointCount)];
        var leftLevels = new float[points.Length];
        var rightLevels = new float[points.Length];
        var info = new ProcessStartInfo(ExportToolPaths.Ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-i", path, "-map", "0:a:0?", "-vn",
            "-ac", "2", "-ar", sampleRate.ToString(), "-f", "f32le", "pipe:1"
        }) info.ArgumentList.Add(argument);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg waveform analysis could not be started.");
        using var registration = cancellationToken.Register(() => TryKill(process));
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var buffer = new byte[65539];
        var carry = 0;
        long sampleIndex = 0;

        while (true)
        {
            var read = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(carry, buffer.Length - carry), cancellationToken);
            if (read == 0) break;
            var total = carry + read;
            var usable = total - total % (sizeof(float) * 2);
            for (var offset = 0; offset < usable; offset += sizeof(float) * 2)
            {
                var left = Math.Abs(BitConverter.ToSingle(buffer, offset));
                var right = Math.Abs(BitConverter.ToSingle(buffer, offset + sizeof(float)));
                var amplitude = Math.Max(left, right);
                var point = Math.Min(points.Length - 1, (int)(sampleIndex * points.Length / expectedSamples));
                if (amplitude > points[point]) points[point] = amplitude;
                if (left > leftLevels[point]) leftLevels[point] = left;
                if (right > rightLevels[point]) rightLevels[point] = right;
                sampleIndex++;
            }
            carry = total - usable;
            if (carry > 0) Buffer.BlockCopy(buffer, usable, buffer, 0, carry);
        }

        await process.WaitForExitAsync(cancellationToken);
        var error = await errorTask;
        if (process.ExitCode != 0) throw new InvalidOperationException($"Waveform analysis failed: {error}");
        var maximum = Math.Max(0.001f, points.Max());
        for (var i = 0; i < points.Length; i++)
        {
            points[i] = MathF.Sqrt(Math.Clamp(points[i] / maximum, 0, 1));
            // Only the drawn waveform is normalized. Meter peaks must remain absolute dBFS amplitudes.
            leftLevels[i] = float.IsFinite(leftLevels[i]) ? Math.Max(0, leftLevels[i]) : 0;
            rightLevels[i] = float.IsFinite(rightLevels[i]) ? Math.Max(0, rightLevels[i]) : 0;
        }
        return new AudioAnalysis(points, leftLevels, rightLevels);
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
    }
}
