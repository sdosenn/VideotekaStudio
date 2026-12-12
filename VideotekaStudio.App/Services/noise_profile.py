"""Noise profile denoise: measure the tape's noise on flat areas, then filter with that measurement.

measure: the flattest blocks of each plane, at full, half and quarter size (VHS chroma noise is mostly
low-frequency), kept as samples. denoise: DFTTest takes each plane's noise spectrum from those samples
(nlocation), filtering every frequency range by how much noise it holds; MDegrain averages motion-aligned
fields with a threshold computed from the measured noise level.
Interlaced pictures are filtered per field parity, so lines of opposite fields are never mixed.
"""
import base64
import json
import sys

import numpy as np
import vapoursynth as vs

core = vs.core
VERSION = 1
# (downscale factor, DFTTest block) per pyramid level: luma, chroma.
LEVELS = ([(1, 16), (2, 16)], [(1, 16), (2, 16), (4, 16)])
SAMPLES = 32
RADIUS = 3
# Degrain threshold as a multiple of the expected SAD of pure noise; spectral strength (DFTTest alpha)
# for the motion-search prefilter and the final pass; share of the original luma grain kept.
STRENGTH = 1.5
PREFILTER = (3.0, 4.0, 4.0)
SPATIAL = (0.3, 1.0, 1.0)
COARSE = 0.6
GRAIN = 0.2


def gray(clip, p):
    return core.std.ShufflePlanes(clip, p, vs.GRAY)


def down(clip, s):
    return clip if s == 1 else core.resize.Bicubic(clip, clip.width // s, clip.height // s, filter_param_a=1 / 3, filter_param_b=1 / 3)


def fields(clip, field_order):
    return clip if field_order == "prog" else core.std.SeparateFields(clip, tff=field_order == "tff")


def measure_plane(clip, frames, block, luma):
    """The flattest blocks (after removing a planar gradient) of a GRAY clip, as noise samples."""
    peak = (1 << clip.format.bits_per_sample) - 1
    count = min(SAMPLES, (clip.width // block) * (clip.height // block))  # they must fit in one sample frame
    yy, xx = np.mgrid[0:block, 0:block]
    design = np.stack([np.ones(block * block), yy.ravel(), xx.ravel()], 1)
    pinv = np.linalg.pinv(design)
    arrays = {n: np.asarray(clip.get_frame(n)[0]).astype(np.float64) for n in frames}
    candidates = []
    for n, a in arrays.items():
        h, w = a.shape
        # Skip the borders: head switching, overscan and blanking are not picture noise.
        my, mx = max(1, h // 24), max(1, w // 24)
        for y in range(my, h - block - my + 1, max(1, block // 2)):
            for x in range(mx, w - block - mx + 1, max(1, block // 2)):
                b = a[y:y + block, x:x + block]
                if luma and not (.1 * peak < b.mean() < .85 * peak):
                    continue  # clipped blacks and whites hide the noise
                residual = b.ravel() - design @ (pinv @ b.ravel())
                candidates.append((residual.var(), n, y, x))
    if not candidates:
        raise vs.Error("The picture is too small to measure noise.")
    candidates.sort()
    pool = candidates[:max(count, len(candidates) // 10)]
    median = pool[len(pool) // 2][0]
    picked = []
    for c in pool:
        if c[0] > 1.5 * median:
            break
        if all(c[1] != q[1] or abs(c[2] - q[2]) >= block or abs(c[3] - q[3]) >= block for q in picked):
            picked.append(c)
        if len(picked) == count:
            break
    patches = np.stack([arrays[n][y:y + block, x:x + block] for _, n, y, x in picked]).astype("<u2")
    # Raw variance around the mean: a plane fit would hide the low-frequency chroma noise.
    sigma = float(np.sqrt(np.mean(patches.astype(np.float64).var(axis=(1, 2))))) / (peak / 255)
    return {"scale": 0, "block": block, "sigma": round(sigma, 3), "count": len(picked),
            "patches": base64.b64encode(patches.tobytes()).decode("ascii")}


def measure(clip, field_order):
    """Profile of an integer YUV/GRAY clip: per plane and pyramid level, flat-area samples and sigma (8-bit scale)."""
    clip = fields(clip, field_order)
    frames = list(range(clip.num_frames))
    planes = []
    for p in range(clip.format.num_planes):
        levels = []
        for s, b in LEVELS[min(p, 1)]:
            level = measure_plane(down(gray(clip, p), s), frames, b, p == 0)
            level["scale"] = s
            levels.append(level)
        planes.append(levels)
    return {"version": VERSION, "bits": clip.format.bits_per_sample, "planes": planes}


def samples(level, bits, profile_bits):
    b = level["block"]
    patches = np.frombuffer(base64.b64decode(level["patches"]), dtype="<u2").reshape(-1, b, b).astype(np.int64)
    shift = bits - profile_bits
    patches = patches << shift if shift >= 0 else patches >> -shift
    return patches.astype(np.uint16 if bits > 8 else np.uint8)


def sample_frame(clip, patches, block):
    """A GRAY frame holding the samples, prepended so DFTTest's nlocation can read them."""
    cols = clip.width // block
    blank = core.std.BlankClip(clip, length=1, color=[1 << (clip.format.bits_per_sample - 1)])

    def fill(n, f):
        out = f.copy()
        a = np.asarray(out[0])
        for i, patch in enumerate(patches):
            y, x = (i // cols) * block, (i % cols) * block
            a[y:y + block, x:x + block] = patch
        return out

    nloc = [v for i in range(len(patches)) for v in (0, 0, (i // cols) * block, (i % cols) * block)]
    return core.std.ModifyFrame(blank, blank, fill), nloc


def spectral_plane(clip, levels, alpha, dfttest):
    """Filter the finest frequency range, then correct coarser ranges on downscaled copies (Laplacian pyramid)."""
    out = clip
    for level in levels:
        s, b = level["scale"], level["block"]
        small = down(out, s)
        frame, nloc = sample_frame(small, level["samples"], b)
        strength = alpha * (COARSE if s >= 4 else 1)
        fixed = dfttest(frame + small, ftype=0, sbsize=b, sosize=b * 3 // 4, tbsize=1, nlocation=nloc, alpha=strength)[1:]
        if s == 1:
            out = fixed
        else:
            delta = core.resize.Bicubic(core.std.MakeDiff(fixed, small), clip.width, clip.height)
            out = core.std.MergeDiff(out, delta)
    return out


def spectral(clip, planes, alpha, dfttest):
    out = [spectral_plane(gray(clip, p), planes[p], alpha[min(p, 2)], dfttest) for p in range(clip.format.num_planes)]
    return out[0] if len(out) == 1 else core.std.ShufflePlanes(out, [0, 0, 0], clip.format.color_family)


def degrain(clip, search, sigma):
    # Expected 8x8 SAD (8-bit scale) between two aligned noisy blocks: 64 * E|n1 - n2| = 72.2 * sigma,
    # luma plus both chroma planes (MVTools sums them with chroma=True).
    chroma = len(sigma) > 1
    thsad = int(STRENGTH * 72.2 * (sigma[0] + (float(np.mean(sigma[1:])) if chroma else 0)))
    search_super = core.mv.Super(search, pel=2, sharp=2, rfilter=4, hpad=16, vpad=16)
    source_super = core.mv.Super(clip, pel=2, sharp=2, levels=1, hpad=16, vpad=16)
    vectors = []
    for delta in range(1, RADIUS + 1):
        for backward in (True, False):
            # Hexagon search: as accurate as UMH on tape footage, a fifth faster.
            v = core.mv.Analyse(search_super, isb=backward, delta=delta, blksize=16, overlap=8, search=4, searchparam=2,
                                truemotion=False, chroma=chroma)
            # 8x8 vectors with the SAD of the real (noisy) pictures: the threshold is calibrated to their noise.
            # A refining Recalculate on the prefiltered clip first gave identical output.
            v = core.mv.Recalculate(source_super, v, blksize=8, overlap=4, thsad=10000, search=0, searchparam=0, chroma=chroma)
            vectors.append(v)
    return getattr(core.mv, f"Degrain{RADIUS}")(clip, source_super, *vectors, thsad=thsad, thsadc=thsad,
                                                thscd1=10000, thscd2=255)


def denoise_part(clip, planes, sigma, dfttest):
    search = spectral(clip, planes, PREFILTER, dfttest)
    out = spectral(degrain(clip, search, sigma), planes, SPATIAL, dfttest)
    # Keep a little of the original luma grain: fully clean tape pictures look waxy.
    return core.std.Merge(out, clip, weight=[GRAIN, 0] if clip.format.num_planes > 1 else GRAIN)


def denoise(clip, profile_path, field_order, dfttest=None):
    """Integer YUV/GRAY clip in, same format out. field_order: tff, bff or prog."""
    dfttest = dfttest or getattr(getattr(core, "stax_dfttest", None) or getattr(core, "dfttest", None), "DFTTest", None)
    if dfttest is None:
        raise vs.Error("Noise profile denoise requires DFTTest. Run tools/install-dfttest-threadsafe.sh.")
    with open(profile_path, encoding="utf-8") as stream:
        profile = json.load(stream)
    if profile.get("version") != VERSION:
        raise vs.Error("Unsupported noise profile. Measure the noise again.")
    if len(profile["planes"]) != clip.format.num_planes:
        raise vs.Error("The noise profile was measured on a different picture format. Measure the noise again.")
    bits = clip.format.bits_per_sample
    planes = [[dict(level, samples=samples(level, bits, profile["bits"])) for level in levels] for levels in profile["planes"]]
    sigma = [levels[0]["sigma"] for levels in planes]
    if field_order == "prog":
        return denoise_part(clip, planes, sigma, dfttest)
    tff = field_order == "tff"
    separated = core.std.SeparateFields(core.std.SetFieldBased(clip, 2 if tff else 1), tff=tff)
    parities = [denoise_part(core.std.SelectEvery(separated, 2, parity), planes, sigma, dfttest) for parity in (0, 1)]
    woven = core.std.DoubleWeave(core.std.Interleave(parities), tff=tff)[::2]
    return core.std.SetFieldBased(woven, 2 if tff else 1)


if __name__ == "__main__":
    # python3 noise_profile.py measure <video> <tff|bff|prog>: prints the profile JSON.
    if len(sys.argv) != 4 or sys.argv[1] != "measure":
        sys.exit("usage: noise_profile.py measure <video> <tff|bff|prog>")
    source = core.bs.VideoSource(source=sys.argv[2], cachemode=0)
    if source.format.color_family == vs.RGB or source.format.sample_type == vs.FLOAT:
        sys.exit("Noise profiles need integer YUV video.")
    json.dump(measure(source, sys.argv[3]), sys.stdout, separators=(",", ":"))
