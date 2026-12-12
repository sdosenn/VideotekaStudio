// SPDX-License-Identifier: GPL-2.0-or-later
// DSP adaptation of Audacity NoiseReductionBase.cpp by Dominic Mazzoni and Paul Licameli.
// Source revision and license: third-party/audacity/README.md and LICENSE.txt.
// Uses the mean-power profile, second-greatest-of-five classification, exponential
// attack/release and geometric frequency smoothing. The FFT/streaming host is new C# code.
using System.Numerics;
using System.Runtime.CompilerServices;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

internal static class AudioNoiseReduction
{
    internal const int Rate = 48000, Channels = 2, Size = 2048, Hop = 512, Bins = Size / 2 + 1;
    private static readonly double[] Window = Enumerable.Range(0, Size).Select(i => Math.Sqrt(.5 - .5 * Math.Cos(2 * Math.PI * i / Size))).ToArray();

    private static readonly int[] Reverse = Enumerable.Range(0, Size).Select(value =>
    {
        var reversed = 0;
        for (var bit = Size >> 1; bit > 0; bit >>= 1) { reversed = (reversed << 1) | (value & 1); value >>= 1; }
        return reversed;
    }).ToArray();
    private static readonly Complex[] Roots = Enumerable.Range(0, Size / 2)
        .Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / Size)).ToArray();

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Fft(Complex[] values, bool inverse = false)
    {
        for (var i = 0; i < Size; i++)
            if (i < Reverse[i]) (values[i], values[Reverse[i]]) = (values[Reverse[i]], values[i]);
        for (var length = 2; length <= Size; length <<= 1)
        {
            var half = length / 2;
            var step = Size / length;
            for (var start = 0; start < Size; start += length)
            for (var j = 0; j < half; j++)
            {
                var root = Roots[j * step];
                var wi = inverse ? -root.Imaginary : root.Imaginary;
                var a = values[start + j]; var other = values[start + j + half];
                var br = other.Real * root.Real - other.Imaginary * wi;
                var bi = other.Real * wi + other.Imaginary * root.Real;
                values[start + j] = new Complex(a.Real + br, a.Imaginary + bi);
                values[start + j + half] = new Complex(a.Real - br, a.Imaginary - bi);
            }
        }
        if (inverse) for (var i = 0; i < Size; i++) values[i] = new Complex(values[i].Real / Size, values[i].Imaginary / Size);
    }

    internal static double[] Learn(float[] samples)
    {
        if (samples.Length < Size * Channels * 3) throw new InvalidDataException("Select at least 0.25 seconds containing only noise.");
        var profile = new double[Bins * Channels];
        var fft = new Complex[Size];
        var windows = 0;
        for (var start = 0; start + Size <= samples.Length / Channels; start += Hop)
        {
            for (var channel = 0; channel < Channels; channel++)
            {
                for (var i = 0; i < Size; i++) fft[i] = samples[(start + i) * Channels + channel] * Window[i];
                Fft(fft);
                for (var bin = 0; bin < Bins; bin++) profile[channel * Bins + bin] += (fft[bin].Real * fft[bin].Real + fft[bin].Imaginary * fft[bin].Imaginary);
            }
            windows++;
        }
        for (var i = 0; i < profile.Length; i++) profile[i] /= windows;
        if (profile.Sum() < 1e-8) throw new InvalidDataException("The selected region is digital silence. Choose a region with audible tape noise.");
        return profile;
    }

    private sealed class Frame
    {
        internal readonly Complex[][] Spectrum = [new Complex[Size], new Complex[Size]];
        internal readonly double[][] Power = [new double[Bins], new double[Bins]];
        internal readonly double[][] Gain = [new double[Bins], new double[Bins]];
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Analyze(Frame frame, float[] window, double floor)
    {
        for (var channel = 0; channel < Channels; channel++)
        {
            for (var i = 0; i < Size; i++) frame.Spectrum[channel][i] = window[i * Channels + channel] * Window[i];
            Fft(frame.Spectrum[channel]);
            for (var bin = 0; bin < Bins; bin++)
            {
                var value = frame.Spectrum[channel][bin];
                frame.Power[channel][bin] = value.Real * value.Real + value.Imaginary * value.Imaginary;
                frame.Gain[channel][bin] = floor;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Synthesize(List<Frame> history, int channel, double sensitivity, double[] noisePower,
        double floor, double attack, double release, int smoothing, double[] logs, double[] overlap)
    {
        for (var bin = 0; bin < Bins; bin++)
        {
            double greatest = 0, second = 0;
            foreach (var item in history)
            {
                var power = item.Power[channel][bin];
                if (power >= greatest) { second = greatest; greatest = power; }
                else if (power > second) second = power;
            }
            if (second > sensitivity * noisePower[channel * Bins + bin]) history[2].Gain[channel][bin] = 1;
            for (var i = 1; i >= 0; i--)
                history[i].Gain[channel][bin] = Math.Max(history[i].Gain[channel][bin], history[i + 1].Gain[channel][bin] * attack);
            history[3].Gain[channel][bin] = Math.Max(history[3].Gain[channel][bin], history[2].Gain[channel][bin] * release);
        }
        var gain = history[0].Gain[channel];
        logs[0] = 0;
        for (var bin = 0; bin < Bins; bin++) logs[bin + 1] = logs[bin] + Math.Log(Math.Max(floor, gain[bin]));
        for (var bin = 0; bin < Bins; bin++)
        {
            var lo = Math.Max(0, bin - smoothing); var hi = Math.Min(Bins - 1, bin + smoothing);
            // Smoothing may fill holes in the noise mask, but must never
            // turn a detected wanted harmonic back down toward the noise floor.
            var value = Math.Max(gain[bin], Math.Exp((logs[hi + 1] - logs[lo]) / (hi - lo + 1)));
            history[0].Spectrum[channel][bin] *= value;
            if (bin > 0 && bin < Bins - 1) history[0].Spectrum[channel][Size - bin] *= value;
        }
        Fft(history[0].Spectrum[channel], inverse: true);
        for (var i = 0; i < Size; i++) overlap[i * Channels + channel] += history[0].Spectrum[channel][i].Real * Window[i];
    }

    internal static async Task<long> ProcessAsync(Stream input, Stream output, AudioDenoiseSettings settings,
        CancellationToken token, Action<long>? progress = null)
    {
        if (!settings.HasProfile) throw new InvalidDataException("Learn a noise profile before enabling audio denoise.");
        var reduction = Math.Clamp(settings.ReductionDb, 0, 48);
        var floor = Math.Pow(10, -reduction / 20);
        var sensitivity = Math.Clamp(settings.Sensitivity, 0, 24) * Math.Log(10);
        var smoothing = Math.Clamp(settings.SmoothingBins, 0, 12);
        var attack = Math.Pow(floor, 1d / (1 + (int)(.02 * Rate / Hop)));
        var release = Math.Pow(floor, 1d / (1 + (int)(.1 * Rate / Hop)));
        var window = new float[Size * Channels];
        var overlap = new double[Size * Channels];
        var weights = new double[Size];
        var bytes = new byte[Hop * Channels * sizeof(float)];
        var block = new float[Hop * Channels];
        var outputBytes = new byte[bytes.Length];
        var logs = new double[Bins + 1];
        var history = new List<Frame>(5);
        var pool = new Stack<Frame>();
        long readFrames = 0, outputPosition = -(Size - Hop), written = 0;
        var eof = false; var tail = 7;
        while (!eof || tail-- > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = 0;
            if (!eof)
            {
                while (count < bytes.Length)
                {
                    var received = await input.ReadAsync(bytes.AsMemory(count), token);
                    if (received == 0) { eof = true; break; }
                    count += received;
                }
                if (count % (Channels * sizeof(float)) != 0) throw new InvalidDataException("Incomplete audio sample from decoder.");
                readFrames += count / (Channels * sizeof(float));
            }
            Array.Copy(window, Hop * Channels, window, 0, (Size - Hop) * Channels);
            Array.Clear(block);
            Buffer.BlockCopy(bytes, 0, block, 0, count);
            Array.Copy(block, 0, window, (Size - Hop) * Channels, block.Length);
            var frame = pool.Count > 0 ? pool.Pop() : new Frame();
            Analyze(frame, window, floor);
            history.Add(frame);
            if (history.Count < 5) continue;
            for (var channel = 0; channel < Channels; channel++)
                Synthesize(history, channel, sensitivity, settings.NoisePower!, floor, attack, release, smoothing, logs, overlap);
            for (var i = 0; i < Size; i++) weights[i] += Window[i] * Window[i];
            var emitted = 0;
            for (var i = 0; i < Hop; i++, outputPosition++)
            {
                if (outputPosition < 0 || outputPosition >= readFrames) continue;
                for (var channel = 0; channel < Channels; channel++)
                    block[emitted * Channels + channel] = (float)(overlap[i * Channels + channel] / Math.Max(weights[i], 1e-12));
                emitted++;
            }
            if (emitted > 0)
            {
                Buffer.BlockCopy(block, 0, outputBytes, 0, emitted * Channels * sizeof(float));
                await output.WriteAsync(outputBytes.AsMemory(0, emitted * Channels * sizeof(float)), token);
                written += emitted; progress?.Invoke(written);
            }
            Array.Copy(overlap, Hop * Channels, overlap, 0, (Size - Hop) * Channels);
            Array.Clear(overlap, (Size - Hop) * Channels, Hop * Channels);
            Array.Copy(weights, Hop, weights, 0, Size - Hop); Array.Clear(weights, Size - Hop, Hop);
            pool.Push(history[0]); history.RemoveAt(0);
        }
        if (written != readFrames) throw new InvalidDataException($"Denoise changed audio length ({written}/{readFrames} samples).");
        return written;
    }
}
