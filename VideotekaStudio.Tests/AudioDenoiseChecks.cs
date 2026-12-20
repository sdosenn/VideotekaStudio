using System.Diagnostics;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class AudioDenoiseChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static byte[] Bytes(float[] samples)
    {
        var result = new byte[samples.Length * 4]; Buffer.BlockCopy(samples, 0, result, 0, result.Length); return result;
    }
    private static async Task<float[]> Filter(float[] source, AudioDenoiseSettings settings)
    {
        using var input = new MemoryStream(Bytes(source)); using var output = new MemoryStream();
        await AudioNoiseReduction.ProcessAsync(input, output, settings, CancellationToken.None);
        var bytes = output.ToArray(); var result = new float[bytes.Length / 4]; Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length); return result;
    }
    private sealed class BlockAfterFirstWrite : MemoryStream
    {
        internal readonly TaskCompletionSource FirstWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            FirstWrite.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        }
    }

    public static async Task RunBenchmarkAsync(int seconds = 30)
    {
        const int rate = 48000;
        var source = new float[rate * seconds * 2];
        var clean = new float[source.Length];
        var random = new Random(862);
        for (var i = 0; i < rate * seconds; i++)
        {
            var t = i / (double)rate;
            double signal = 0;
            if (t >= 2)
                for (var harmonic = 1; harmonic <= 16; harmonic++)
                    signal += .016 / Math.Sqrt(harmonic) * Math.Sin(2 * Math.PI * 137 * harmonic * t) * (.6 + .4 * Math.Sin(2 * Math.PI * 2.3 * t));
            for (var channel = 0; channel < 2; channel++)
            {
                clean[i * 2 + channel] = (float)signal;
                source[i * 2 + channel] = (float)(signal + (random.NextDouble() * 2 - 1) * .025);
            }
        }
        var settings = new AudioDenoiseSettings { Enabled = true, NoisePower = AudioNoiseReduction.Learn(source[..(rate * 2)]), ProfileDuration = 1 };
        var watch = Stopwatch.StartNew();
        var output = await Filter(source, settings);
        watch.Stop();
        double projection = 0, signalEnergy = 0, noiseBefore = 0, noiseAfter = 0;
        for (var i = rate * 6; i < clean.Length; i++) { projection += output[i] * clean[i]; signalEnergy += clean[i] * clean[i]; }
        for (var i = rate / 2; i < rate * 2; i++) { noiseBefore += source[i] * source[i]; noiseAfter += output[i] * output[i]; }
        var gainDb = 20 * Math.Log10(projection / signalEnergy);
        var noiseDb = 10 * Math.Log10(noiseAfter / noiseBefore);
        Console.WriteLine($"AUDIO BENCHMARK: {seconds}s stereo in {watch.Elapsed.TotalSeconds:0.000}s ({seconds / watch.Elapsed.TotalSeconds:0.0}x realtime), harmonic signal gain {gainDb:0.00} dB, noise change {noiseDb:0.00} dB");
        Check(output.Length == source.Length, "Long audio denoise must preserve all samples.");
        Check(gainDb > -1 && gainDb < .5 && noiseDb < -8,
            "Denoise must retain quiet harmonics within 1 dB while suppressing tape noise.");
    }

    public static async Task RunAsync()
    {
        const int rate = 48000;
        var count = rate * 3 + 123;
        var source = new float[count * 2]; var clean = new float[source.Length];
        var random = new Random(3419);
        for (var i = 0; i < count; i++)
        {
            var time = i / (double)rate;
            for (var channel = 0; channel < 2; channel++)
            {
                var noise = (random.NextDouble() * 2 - 1) * (channel == 0 ? .035 : .06);
                var signal = time < 1 ? 0 : .25 * Math.Sin(2 * Math.PI * (channel == 0 ? 440 : 750) * time) * Math.Min(1, (time - 1) / .02);
                clean[i * 2 + channel] = (float)signal;
                source[i * 2 + channel] = (float)(signal + noise + .008 * Math.Sin(2 * Math.PI * 60 * time));
            }
        }
        var settings = new AudioDenoiseSettings { Enabled = true, NoisePower = AudioNoiseReduction.Learn(source[..(rate * 2)]), ProfileDuration = 1 };
        var identity = await Filter(source, settings with { ReductionDb = 0 });
        Check(identity.Length == source.Length && identity.Zip(source).Max(pair => Math.Abs(pair.First - pair.Second)) < 1e-6,
            "FFT overlap/add must preserve exact sample count, stereo alignment and boundary samples at zero reduction.");
        var filtered = await Filter(source, settings);
        double Energy(float[] data, int first, int last, int channel) => Enumerable.Range(first, last - first).Average(i => Math.Pow(data[i * 2 + channel], 2));
        double Amplitude(float[] data, int channel, double frequency) => Math.Abs(Enumerable.Range(rate * 2, rate)
            .Average(i => data[i * 2 + channel] * Math.Sin(2 * Math.PI * frequency * i / rate)) * 2);
        foreach (var channel in new[] { 0, 1 })
        {
            var db = 10 * Math.Log10(Energy(filtered, rate / 4, rate * 3 / 4, channel) / Energy(source, rate / 4, rate * 3 / 4, channel));
            var amplitude = Amplitude(filtered, channel, channel == 0 ? 440 : 750);
            Console.WriteLine($"Audio channel {channel}: noise change {db:0.0}dB; retained tone amplitude {amplitude:0.000} (original 0.25)");
            Check(db < -8 && amplitude > .22 && amplitude < .26, "Denoise must reduce hiss/hum while retaining each channel's clean signal.");
        }
        var originalError = source.Zip(clean).Average(pair => Math.Pow(pair.First - pair.Second, 2));
        var filteredError = filtered.Zip(clean).Average(pair => Math.Pow(pair.First - pair.Second, 2));
        Check(filteredError < originalError * .5, "Audio denoise must improve reconstruction, rather than merely lower all sound.");
        Check(Amplitude(filtered, 0, 750) < .005 && Amplitude(filtered, 1, 440) < .005, "Stereo channels must not leak into one another.");
        var saved = JsonSerializer.Deserialize<ProjectClipState>(JsonSerializer.Serialize(new ProjectClipState { AudioDenoise = settings }))!;
        Check(saved.AudioDenoise.HasProfile && saved.AudioDenoise.NoisePower!.SequenceEqual(settings.NoisePower!) &&
              !JsonSerializer.Deserialize<ProjectClipState>("{}")!.AudioDenoise.Enabled,
            "Noise profile and controls must survive project/history snapshots; legacy projects must default to Off.");

        var directory = Path.Combine(Path.GetTempPath(), "videoteka-audio-noise-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string? cache = null;
        var rangeCaches = new List<string>();
        try
        {
            var raw = Path.Combine(directory, "source.raw"); await File.WriteAllBytesAsync(raw, Bytes(source));
            var path = Path.Combine(directory, "source.wav");
            var info = new ProcessStartInfo(VideotekaStudio.App.Models.ExportToolPaths.Ffmpeg) { RedirectStandardError = true };
            foreach (var arg in new[] { "-v", "error", "-f", "f32le", "-ar", "48000", "-ac", "2", "-i", raw, "-c:a", "pcm_f32le", path }) info.ArgumentList.Add(arg);
            using (var process = Process.Start(info)!)
            {
                var error = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); Check(process.ExitCode == 0, await error);
            }
            var learned = await AudioDenoiseService.LearnAsync(path, 0, 1, new(), CancellationToken.None);
            cache = await AudioDenoiseService.GetProcessedPathAsync(path, count / (double)rate, learned with { Enabled = true }, CancellationToken.None);
            Check(File.Exists(cache) && new FileInfo(cache).Length > source.Length * 4,
                "Prepared cache must contain lossless float PCM including all samples.");
            var reused = await AudioDenoiseService.GetProcessedPathAsync(path, count / (double)rate, learned with { Enabled = true }, CancellationToken.None);
            Check(reused == cache, "Preview and export must reuse the same cache for identical source/profile/settings.");
            using var previewPcm = new MemoryStream();
            await AudioDenoiseService.ProcessPreviewAsync(path, .5, 1.25, learned with { Enabled = true }, previewPcm, CancellationToken.None);
            Check(previewPcm.Length == 60000 * 2 * sizeof(float), "Streaming preview must process exactly its requested range, with no full-file preparation.");
            using (var blocked = new BlockAfterFirstWrite())
            using (var playbackStop = new CancellationTokenSource())
            {
                var latency = Stopwatch.StartNew();
                var streaming = AudioDenoiseService.ProcessPreviewAsync(path, 0, 3, learned with { Enabled = true }, blocked, playbackStop.Token);
                await blocked.FirstWrite.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Console.WriteLine($"Audio preview first PCM block: {latency.Elapsed.TotalMilliseconds:0} ms; full-source preparation bypassed.");
                playbackStop.Cancel();
                try { await streaming.WaitAsync(TimeSpan.FromSeconds(3)); throw new Exception("Streaming preview ignored Stop."); }
                catch (OperationCanceledException) { }
            }
            var range = await AudioDenoiseService.GetProcessedRangeAsync(path, 3, 1.5, .25, learned with { Enabled = true }, CancellationToken.None);
            rangeCaches.Add(range.Path);
            var probeInfo = new ProcessStartInfo(VideotekaStudio.App.Models.ExportToolPaths.Ffprobe) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "json", range.Path }) probeInfo.ArgumentList.Add(argument);
            using var probe = Process.Start(probeInfo)!;
            var probeErrors = probe.StandardError.ReadToEndAsync();
            using var rangeInfo = JsonDocument.Parse(await probe.StandardOutput.ReadToEndAsync());
            await probe.WaitForExitAsync(); Check(probe.ExitCode == 0, await probeErrors);
            var rangeDuration = double.Parse(rangeInfo.RootElement.GetProperty("format").GetProperty("duration").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            Check(Math.Abs(range.SourceOffset - 1.25) < 1e-6 && Math.Abs(rangeDuration - .75) < 1e-4 &&
                  new FileInfo(range.Path).Length < new FileInfo(cache).Length / 2,
                "Export denoise must prepare only the used source range plus temporal context and expose its original source offset.");
            Check((await AudioDenoiseService.GetProcessedRangeAsync(path, 3, 1.5, .25, learned with { Enabled = true }, CancellationToken.None)).Path == range.Path,
                "Repeated exports of an identical range must reuse the bounded cache.");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            try
            {
                await FilterCanceled(source, settings, cancel.Token); throw new Exception("Canceled DSP continued.");
            }
            catch (OperationCanceledException) { }
        }
        finally { Directory.Delete(directory, recursive: true); if (cache is not null) File.Delete(cache); foreach (var range in rangeCaches) File.Delete(range); }
        Console.WriteLine("PASS: profiled stereo audio denoise, hiss/hum reduction, tone preservation, FFT identity, exact boundaries/duration, saved profile, real FFmpeg preparation/cache and cancellation.");
    }
    private static async Task FilterCanceled(float[] samples, AudioDenoiseSettings settings, CancellationToken token)
    {
        using var input = new MemoryStream(Bytes(samples)); using var output = new MemoryStream();
        await AudioNoiseReduction.ProcessAsync(input, output, settings, token);
    }
}
