# Audacity noise reduction DSP adaptation

The `AudioNoiseReduction.cs` DSP is a C# adaptation of the spectral classification and gain-smoothing portions of Audacity's `NoiseReductionBase.cpp`, originally by Dominic Mazzoni, with detailed rewriting by Paul Licameli.

Source: [Audacity audacity3, revision e168e5f70b8432efdd53c069b534c829065abcb0](https://github.com/audacity/audacity/blob/e168e5f70b8432efdd53c069b534c829065abcb0/libraries/lib-builtin-effects/NoiseReductionBase.cpp).

The source file has no individual license override; Audacity's accompanying LICENSE.txt specifies GPL-2.0-or-later as the default for these source files. That license notice is retained on the adaptation; the full upstream license text is provided in this directory. No proprietary Audacity/Neat binary code or optional cloud services are used.

Adapted DSP: average windowed power noise profile, second-greatest-of-five temporal classification, sensitivity expressed as a base-10 log probability, exponential 20ms attack / 100ms release and geometric frequency smoothing. The host uses a new radix-2 complex FFT, 2048-sample square-root Hann windows and normalized overlap/add with a 512-sample step, separate 48kHz stereo profiles and float PCM caching. Windowing, stereo profile handling, file I/O and boundary management differ from Audacity's host, so this is not a bit-identical replacement for every Audacity option.

The revised host precomputes FFT twiddles and bit-reversal indices. Frequency
smoothing fills dips without reducing bins already classified as wanted signal;
this deliberate change protects low-level harmonics from excess attenuation.
Preview uses streaming PCM, while export caches bounded source ranges with
250 ms context. The original gain/reduction/profile controls are retained.
