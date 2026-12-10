#!/usr/bin/env python3
"""
ClearVision CaliperToolOperator Industrial Degradation Benchmark
Compares:
  1. Legacy CaliperToolOperator (6x oversampling, 3-9px mean band, sample-space sigma=1.2,
     per-sample derivative, greedy adjacent pairing, +0.5 sample offset bias)
  2. Improved Industrial Caliper (Halcon Steger 1D Gaussian-Derivative in physical pixel space,
     alpha-trimmed robust band projection, Cognex-style non-adjacent width-scored pairing)
"""

import os
import time
import numpy as np
import cv2
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

OUT_DIR = os.path.dirname(os.path.abspath(__file__))


def render_subpixel_stripe(width=240, height=120, x_left=88.35, x_right=148.65,
                           bg=60.0, fg=160.0, psf_sigma=1.0):
    """Render an anti-aliased 16x supersampled vertical stripe with exact subpixel edges."""
    ss = 16
    xs = (np.arange(width * ss, dtype=np.float64) + 0.5) / ss - 0.5
    # Pixel centers are at 0, 1, ..., width-1; subpixel bins cover [x-0.5, x+0.5]
    row_hr = np.where((xs >= x_left) & (xs <= x_right), fg, bg)
    row = row_hr.reshape(width, ss).mean(axis=1)
    img = np.tile(row[None, :], (height, 1))
    if psf_sigma > 0:
        ksize = int(2 * np.ceil(3.0 * psf_sigma) + 1)
        img = cv2.GaussianBlur(img, (ksize, 1), psf_sigma, borderType=cv2.BORDER_REPLICATE)
    return img


def build_scenarios(rng):
    x_l, x_r = 88.35, 148.65
    true_w = x_r - x_l  # 60.30 px
    roi = (40, 16, 160, 88)  # x, y, w, h

    scenarios = []

    # Scenario A: Clean subpixel metal edge (contrast 100, PSF sigma=1.0)
    img_a = np.clip(np.round(render_subpixel_stripe(x_left=x_l, x_right=x_r, bg=60, fg=160, psf_sigma=1.0)), 0, 255).astype(np.uint8)
    scenarios.append(("A: Clean Subpixel\n(Contrast=100, PSF=1.0)", img_a, roi, x_l, x_r, true_w))

    # Scenario B: Localized specular glare (25% band height) + internal scratch at x=112
    img_b = render_subpixel_stripe(x_left=x_l, x_right=x_r, bg=55, fg=165, psf_sigma=1.0)
    # Full-height thin dark scratch inside the part at x=112..115
    img_b[:, 112:115] = 85.0
    # Localized intense specular glare patch in middle-upper band (y=46..68, x=60..102)
    img_b[46:68, 60:102] = 252.0
    img_b = cv2.GaussianBlur(img_b, (3, 3), 0.7)
    img_b = np.clip(np.round(img_b), 0, 255).astype(np.uint8)
    scenarios.append(("B: Glare + Scratch\n(Localized Specular & Burr)", img_b, roi, x_l, x_r, true_w))

    # Scenario C: Low contrast (35 gray) + heavy Gaussian sensor noise (sigma=12)
    img_c = render_subpixel_stripe(x_left=x_l, x_right=x_r, bg=90, fg=125, psf_sigma=1.2)
    img_c += rng.normal(0.0, 12.0, size=img_c.shape)
    img_c = np.clip(np.round(img_c), 0, 255).astype(np.uint8)
    scenarios.append(("C: Low Contrast + Noise\n(DeltaI=35, Noise=12)", img_c, roi, x_l, x_r, true_w))

    # Scenario D: Strong illumination ramp (+65 across ROI) + weak outer reflection ghost
    img_d = render_subpixel_stripe(x_left=x_l, x_right=x_r, bg=55, fg=145, psf_sigma=1.1)
    # Weak ghost reflection bar at x=64..70 (+32 gray)
    img_d[:, 64:70] += 32.0
    # Horizontal illumination ramp
    ramp = np.linspace(-25.0, 40.0, img_d.shape[1])[None, :]
    img_d += ramp
    img_d += rng.normal(0.0, 4.0, size=img_d.shape)
    img_d = np.clip(np.round(img_d), 0, 255).astype(np.uint8)
    scenarios.append(("D: Illumination Ramp\n+ Outer Ghost Reflection", img_d, roi, x_l, x_r, true_w))

    return scenarios


def sample_gray_bilinear(gray, xs, ys):
    h, w = gray.shape
    xs = np.clip(xs, 0.0, w - 1.0)
    ys = np.clip(ys, 0.0, h - 1.0)
    x0 = np.floor(xs).astype(np.int32)
    y0 = np.floor(ys).astype(np.int32)
    x1 = np.minimum(x0 + 1, w - 1)
    y1 = np.minimum(y0 + 1, h - 1)
    fx = xs - x0
    fy = ys - y0
    v00 = gray[y0, x0].astype(np.float64)
    v10 = gray[y0, x1].astype(np.float64)
    v01 = gray[y1, x0].astype(np.float64)
    v11 = gray[y1, x1].astype(np.float64)
    top = v00 + (v10 - v00) * fx
    bot = v01 + (v11 - v01) * fx
    return top + (bot - top) * fy


def gaussian_smooth_reflect101(profile, sigma):
    if sigma <= 1e-6 or len(profile) <= 1:
        return profile.copy()
    radius = max(1, int(np.ceil(sigma * 3.0)))
    ks = np.arange(-radius, radius + 1, dtype=np.float64)
    kernel = np.exp(-(ks ** 2) / (2.0 * sigma * sigma))
    kernel /= kernel.sum()
    padded = np.pad(profile, radius, mode="reflect")
    return np.convolve(padded, kernel, mode="valid")


def legacy_caliper(gray, roi, edge_threshold=18.0, pair_direction="positive_to_negative", subpixel=True):
    """Faithful reproduction of current CaliperToolOperator.cs + IndustrialCaliperKernel.cs."""
    rx, ry, rw, rh = roi
    start_x, end_x = float(rx), float(rx + rw - 1)
    cy = ry + rh / 2.0
    scan_len = end_x - start_x

    oversample = 6.0 if subpixel else 2.5
    sample_count = int(np.clip(max(int(np.ceil(max(scan_len, 1.0) * oversample)), 48), 48, 4096))
    avg_thickness = float(np.clip(min(rw, rh) / 6.0, 3.0, 9.0))
    across_count = max(1, int(np.ceil(max(1.0, avg_thickness))))

    ts = np.linspace(0.0, 1.0, sample_count)
    cx_arr = start_x + scan_len * ts
    offsets = np.linspace(-avg_thickness / 2.0, avg_thickness / 2.0, across_count) if across_count > 1 else np.array([0.0])

    # Band mean profile
    grid_x = np.broadcast_to(cx_arr[:, None], (sample_count, across_count))
    grid_y = np.broadcast_to((cy + offsets)[None, :], (sample_count, across_count))
    profile = sample_gray_bilinear(gray, grid_x, grid_y).mean(axis=1)

    # EstimateEdgeThreshold
    sm1 = gaussian_smooth_reflect101(profile, 1.0)
    d1 = np.empty_like(sm1)
    d1[0] = sm1[1] - sm1[0]
    d1[-1] = sm1[-1] - sm1[-2]
    d1[1:-1] = 0.5 * (sm1[2:] - sm1[:-2])
    mags = np.abs(d1)
    med = np.median(mags)
    mad = np.median(np.abs(mags - med)) * 1.4826
    est_thr = max(3.0, med * 0.75) if mad <= 1e-6 else max(3.0, med + mad * 2.0)
    adaptive_thr = max(edge_threshold, est_thr)

    # DetectEdges (sigma=1.2 samples!)
    sm = gaussian_smooth_reflect101(profile, 1.2)
    deriv = np.empty_like(sm)
    deriv[0] = sm[1] - sm[0]
    deriv[-1] = sm[-1] - sm[-2]
    deriv[1:-1] = 0.5 * (sm[2:] - sm[:-2])
    min_sep = max(1, sample_count // 128)

    edges = []
    for i in range(1, len(deriv) - 1):
        cur = deriv[i]
        cmag = abs(cur)
        if cmag < adaptive_thr:
            continue
        if cmag < abs(deriv[i - 1]) or cmag < abs(deriv[i + 1]):
            continue
        pol = 1 if cur >= 0 else -1
        denom = abs(deriv[i - 1]) - 2.0 * cmag + abs(deriv[i + 1])
        off = 0.0 if abs(denom) <= 1e-9 else float(np.clip(0.5 * (abs(deriv[i - 1]) - abs(deriv[i + 1])) / denom, -0.5, 0.5))
        pos = float(np.clip(i + off, 0.0, sample_count - 1.0))
        if edges and pos - edges[-1][0] < min_sep:
            if cmag > edges[-1][1]:
                edges[-1] = (pos, cmag, pol)
            continue
        edges.append((pos, cmag, pol))

    # Subpixel refinement (mirrors RefineSubpixel fallback + centroid +1 bias)
    refined_edges = []
    for pos, mag, pol in edges:
        idx = int(round(pos))
        if subpixel and 0 < idx < sample_count - 1:
            # TryBuildGradientWindow
            win_r = int(np.clip(sample_count // 20, 2, 6))
            g_idx = idx - 1
            s = max(0, g_idx - win_r)
            e = min(sample_count - 2, g_idx + win_r)
            win = np.diff(profile[s:e + 2])
            win = np.maximum(0.0, win if pol > 0 else -win)
            mask = win >= adaptive_thr
            if np.any(mask):
                c = np.sum(np.arange(len(win))[mask] * win[mask]) / np.sum(win[mask])
                ref_pos = s + c + 1.0  # Legacy +1 bug (gradient is centered at k+0.5)
            else:
                g0 = profile[idx] - profile[idx - 1]
                g1 = profile[idx + 1] - profile[idx]
                denom = g0 - g1
                ref_pos = pos if abs(denom) < 1e-6 else idx + 0.5 * (g0 + g1) / denom
        else:
            ref_pos = round(pos)
        x_phys = start_x + scan_len * np.clip(ref_pos / (sample_count - 1), 0.0, 1.0)
        refined_edges.append((x_phys, mag, pol))

    # Greedy adjacent pairing
    pairs = []
    i = 0
    while i < len(refined_edges) - 1 and len(pairs) < 1:
        e1, e2 = refined_edges[i], refined_edges[i + 1]
        if e1[2] != e2[2]:
            if pair_direction == "positive_to_negative" and not (e1[2] > 0 and e2[2] < 0):
                i += 1
                continue
            pairs.append((e1[0], e2[0], abs(e2[0] - e1[0])))
            i += 2
            continue
        i += 1

    return pairs, refined_edges, profile, cx_arr


def improved_caliper(gray, roi, edge_threshold=18.0, sigma_px=1.5,
                     trim_ratio=0.2, expected_width=60.0, min_width=20.0, max_width=100.0,
                     pair_direction="positive_to_negative"):
    """
    Industrial Caliper:
      1. Full-ROI Alpha-Trimmed Mean Band Projection (rejects localized glare/dust)
      2. Physical-Space Steger 1D Gaussian-Derivative (step-gain normalized so response == DeltaI)
      3. Parabolic subpixel peak on signed Gaussian derivative (unbiased)
      4. Cognex/Halcon non-adjacent width-scored pairing
    """
    rx, ry, rw, rh = roi
    start_x, end_x = float(rx), float(rx + rw - 1)
    scan_len = end_x - start_x
    sample_count = max(8, int(round(scan_len)) + 1)  # 1.0 px physical pitch
    pitch = scan_len / (sample_count - 1)

    # Full ROI projection width (clamped to ROI height)
    proj_width = float(rh)
    across_count = max(1, int(round(proj_width)))
    cy = ry + rh / 2.0
    ts = np.linspace(0.0, 1.0, sample_count)
    cx_arr = start_x + scan_len * ts
    offsets = np.linspace(-proj_width / 2.0 + 0.5, proj_width / 2.0 - 0.5, across_count) if across_count > 1 else np.array([0.0])

    grid_x = np.broadcast_to(cx_arr[:, None], (sample_count, across_count))
    grid_y = np.broadcast_to((cy + offsets)[None, :], (sample_count, across_count))
    band = sample_gray_bilinear(gray, grid_x, grid_y)

    # Alpha-trimmed mean across perpendicular band
    if across_count >= 5 and trim_ratio > 0:
        band_sorted = np.sort(band, axis=1)
        k = int(np.floor(across_count * trim_ratio))
        if 2 * k < across_count:
            profile = band_sorted[:, k:across_count - k].mean(axis=1)
        else:
            profile = band_sorted.mean(axis=1)
    else:
        profile = band.mean(axis=1)

    # Physical-space 1D Derivative of Gaussian kernel:
    # For a unit step edge u(x), (u * g'_sigma)(0) = sum_{k>0} (-g'_sigma(-k)) = sum_{k>0} |g'_sigma(k)|
    # Note: convolution with kernel h[k] = +k/sigma^2 * exp(-k^2/(2*sigma^2)) gives positive peak on DarkToLight!
    sigma_s = sigma_px / pitch
    radius = max(2, int(np.ceil(3.0 * sigma_s)))
    ks = np.arange(-radius, radius + 1, dtype=np.float64)
    # For convolution: (f * h)[i] = sum_k f[i - k] h[k].
    # We want DarkToLight (f increases with i) to give POSITIVE response:
    # f[i + m] - f[i - m] > 0 => weight on f[i + m] (which is k = -m) must be POSITIVE!
    # So h[k] = -k * exp(-k^2 / (2*sigma^2)), where k = -m gives +m > 0.
    h = -ks * np.exp(-(ks ** 2) / (2.0 * sigma_s * sigma_s))
    step_gain = np.sum(np.abs(h[ks < 0]))  # exact response to a unit step edge of height 1
    if step_gain > 1e-12:
        h /= step_gain

    padded = np.pad(profile, radius, mode="edge")
    response = np.convolve(padded, h, mode="valid")

    # Non-maximum suppression on |response| in physical space (min_sep = max(2, 1.5*sigma_s))
    min_sep = max(2.0, 1.5 * sigma_s)
    edges = []
    for i in range(1, len(response) - 1):
        val = response[i]
        mag = abs(val)
        if mag < edge_threshold:
            continue
        pol = 1 if val >= 0 else -1
        left = response[i - 1] * pol
        right = response[i + 1] * pol
        if mag < left or mag < right or (mag == left and mag == right):
            continue
        denom = left - 2.0 * mag + right
        off = 0.0 if abs(denom) <= 1e-12 else float(np.clip(0.5 * (left - right) / denom, -0.5, 0.5))
        pos = i + off
        if edges and pos - edges[-1][0] < min_sep:
            if mag > edges[-1][1]:
                edges[-1] = (pos, mag, pol)
            continue
        edges.append((pos, mag, pol))

    phys_edges = [(start_x + pos * pitch, mag, pol) for pos, mag, pol in edges]

    # Cognex/Halcon non-adjacent width-scored pairing
    candidates = []
    width_tol = max(expected_width * 0.25, 5.0)
    for i in range(len(phys_edges)):
        for j in range(i + 1, len(phys_edges)):
            e1, e2 = phys_edges[i], phys_edges[j]
            if e1[2] == e2[2]:
                continue
            if pair_direction == "positive_to_negative" and not (e1[2] > 0 and e2[2] < 0):
                continue
            w = e2[0] - e1[0]
            if w < min_width or w > max_width:
                continue
            contrast_score = 0.5 * (e1[1] + e2[1])
            width_score = np.exp(-0.5 * ((w - expected_width) / width_tol) ** 2) if expected_width > 0 else 1.0
            score = contrast_score * (0.3 + 0.7 * width_score)
            candidates.append((score, i, j, e1[0], e2[0], w))

    candidates.sort(key=lambda item: item[0], reverse=True)
    used = set()
    pairs = []
    for score, i, j, x1, x2, w in candidates:
        if i in used or j in used:
            continue
        pairs.append((x1, x2, w))
        used.add(i)
        used.add(j)
        if len(pairs) >= 1:
            break

    return pairs, phys_edges, profile, response, cx_arr


def main():
    rng = np.random.default_rng(20261210)
    scenarios = build_scenarios(rng)

    print(f"{'Scenario':<34} | {'Legacy(T=18)':<16} | {'Legacy(T=3)':<16} | {'Improved(T=18)':<16} | {'Speedup':<8}")
    print("-" * 102)

    fig, axes = plt.subplots(4, 2, figsize=(13, 12), gridspec_kw={"width_ratios": [1.0, 1.35]})
    fig.suptitle("ClearVision CaliperToolOperator: Legacy vs. Industrial Steger-DoG + Robust Projection + Scored Pairing",
                 fontsize=13, fontweight="bold", y=0.99)

    summary_rows = []
    for row_idx, (name, img, roi, x_l, x_r, true_w) in enumerate(scenarios):
        # Benchmark timing (50 runs)
        t0 = time.perf_counter()
        for _ in range(50):
            leg18_pairs, leg18_edges, leg_prof, leg_x = legacy_caliper(img, roi, edge_threshold=18.0)
        t_leg = (time.perf_counter() - t0) / 50.0 * 1000.0

        leg3_pairs, leg3_edges, _, _ = legacy_caliper(img, roi, edge_threshold=3.0)

        t0 = time.perf_counter()
        for _ in range(50):
            imp_pairs, imp_edges, imp_prof, imp_resp, imp_x = improved_caliper(
                img, roi, edge_threshold=18.0, sigma_px=1.5, trim_ratio=0.2,
                expected_width=60.0, min_width=25.0, max_width=95.0)
        t_imp = (time.perf_counter() - t0) / 50.0 * 1000.0

        def fmt(pairs):
            if not pairs:
                return "FAIL (0 pairs)"
            err = pairs[0][2] - true_w
            return f"{pairs[0][2]:.2f} ({err:+.2f})"

        short_name = name.replace("\n", " ")
        print(f"{short_name:<34} | {fmt(leg18_pairs):<16} | {fmt(leg3_pairs):<16} | {fmt(imp_pairs):<16} | {t_leg/max(t_imp,1e-6):.1f}x")
        summary_rows.append((short_name, fmt(leg18_pairs), fmt(leg3_pairs), fmt(imp_pairs), t_leg, t_imp))

        # Left subplot: Image with ROI and detected edges
        ax_img = axes[row_idx, 0]
        ax_img.imshow(img, cmap="gray", vmin=0, vmax=255)
        rx, ry, rw, rh = roi
        ax_img.add_patch(plt.Rectangle((rx, ry), rw, rh, edgecolor="cyan", facecolor="none", lw=1.2, ls="--"))
        # Ground truth lines
        ax_img.axvline(x_l, color="lime", lw=1.0, ls=":", alpha=0.8, label="GT" if row_idx == 0 else None)
        ax_img.axvline(x_r, color="lime", lw=1.0, ls=":", alpha=0.8)
        # Legacy(T=3) detected pair
        if leg3_pairs:
            ax_img.plot([leg3_pairs[0][0], leg3_pairs[0][1]], [ry + rh * 0.35, ry + rh * 0.35],
                        "r-o", lw=1.8, ms=4, label="Legacy (T=3)" if row_idx == 0 else None)
        # Improved detected pair
        if imp_pairs:
            ax_img.plot([imp_pairs[0][0], imp_pairs[0][1]], [ry + rh * 0.65, ry + rh * 0.65],
                        "b-s", lw=1.8, ms=4, label="Improved (T=18)" if row_idx == 0 else None)
        ax_img.set_title(name, fontsize=9.5, fontweight="bold")
        ax_img.set_xticks([])
        ax_img.set_yticks([])
        if row_idx == 0:
            ax_img.legend(loc="upper right", fontsize=7.5, framealpha=0.85)

        # Right subplot: 1D Profile + Steger DoG Response
        ax_prof = axes[row_idx, 1]
        ax_prof.plot(leg_x, leg_prof, color="#d62728", alpha=0.55, lw=1.2, label="Legacy 9px Mean Profile")
        ax_prof.plot(imp_x, imp_prof, color="#1f77b4", lw=1.6, label="Improved Full-ROI Trimmed Profile")
        ax_prof.axvline(x_l, color="green", ls=":", lw=1.1)
        ax_prof.axvline(x_r, color="green", ls=":", lw=1.1)
        ax_resp = ax_prof.twinx()
        ax_resp.plot(imp_x, imp_resp, color="#ff7f0e", lw=1.2, alpha=0.85, label="Steger DoG Response (DeltaI)")
        ax_resp.axhline(18.0, color="#ff7f0e", ls="--", lw=0.8, alpha=0.6)
        ax_resp.axhline(-18.0, color="#ff7f0e", ls="--", lw=0.8, alpha=0.6)
        ax_resp.set_ylabel("DoG (gray)", fontsize=8, color="#ff7f0e")
        ax_prof.set_ylabel("Intensity", fontsize=8)
        status_txt = (f"GT={true_w:.2f}px | Legacy(T=18): {fmt(leg18_pairs)} | "
                      f"Legacy(T=3): {fmt(leg3_pairs)} | Improved: {fmt(imp_pairs)}")
        ax_prof.set_title(status_txt, fontsize=8.5)
        if row_idx == 0:
            h1, l1 = ax_prof.get_legend_handles_labels()
            h2, l2 = ax_resp.get_legend_handles_labels()
            ax_prof.legend(h1 + h2, l1 + l2, loc="upper right", fontsize=7, framealpha=0.85)
        if row_idx == 3:
            ax_prof.set_xlabel("X position (px)", fontsize=8.5)

    plt.tight_layout(rect=[0, 0, 1, 0.96])
    out_png = os.path.join(OUT_DIR, "comparison_results.png")
    plt.savefig(out_png, dpi=150)
    print(f"\nSaved comparison chart to {out_png}")
    print(f"Average latency: Legacy={np.mean([r[4] for r in summary_rows]):.3f} ms vs Improved={np.mean([r[5] for r in summary_rows]):.3f} ms")


if __name__ == "__main__":
    main()
