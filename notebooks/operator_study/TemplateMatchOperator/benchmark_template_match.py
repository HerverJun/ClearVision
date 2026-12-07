#!/usr/bin/env python3
"""
ClearVision TemplateMatchOperator Benchmark
Reproduces ClearVision's current TemplateMatchOperator.cs logic:
  1. Current Gray (CCoeffNormed / ZNCC)
  2. Current Gradient (Sobel Mag -> MinMax 0..255 CV_8UC1 -> CCoeffNormed)
  3. Current Edge (Gaussian 5x5 -> Otsu -> Canny -> CCoeffNormed)
And compares against the industrial-grade improvement:
  4. Improved NGVC (Normalized Gradient Vector Cross-Correlation, Steger/HALCON style)
     computed via 2x FFT-accelerated cv2.matchTemplate(TM_CCORR) on unit gradient fields.

Also benchmarks Pose Search (Rotation):
  - Current TemplateMatchOperator.cs Pyramid (non-spatial coarse pose list + full-image fine search)
  - Improved Spatial Coarse-to-Fine Pyramid (coarse (x, y, theta) -> local ROI fine refinement)
"""

import os
import time
import math
import cv2
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import matplotlib.patches as patches


# ---------------------------------------------------------------------------
# 1. Synthetic Industrial Workpiece & Scene Generator
# ---------------------------------------------------------------------------

def create_industrial_workpiece(size=140):
    """Generate a realistic machined metallic part with holes, keyway, and fiducial."""
    tpl = np.full((size, size), 115, dtype=np.float32)
    cx, cy = size // 2, size // 2

    # Outer chamfered housing (octagonal plate)
    m = 16
    c = 22
    pts = np.array([
        [m + c, m], [size - m - c, m],
        [size - m, m + c], [size - m, size - m - c],
        [size - m - c, size - m], [m + c, size - m],
        [m, size - m - c], [m, m + c]
    ], dtype=np.int32)
    cv2.fillPoly(tpl, [pts], 185)
    cv2.polylines(tpl, [pts], True, 65, 2, cv2.LINE_AA)

    # Inner recessed pocket
    cv2.rectangle(tpl, (34, 34), (size - 34, size - 34), 145, -1)
    cv2.rectangle(tpl, (34, 34), (size - 34, size - 34), 75, 2, cv2.LINE_AA)

    # Central boss & bore hole
    cv2.circle(tpl, (cx, cy), 22, 200, -1, cv2.LINE_AA)
    cv2.circle(tpl, (cx, cy), 22, 70, 2, cv2.LINE_AA)
    cv2.circle(tpl, (cx, cy), 11, 55, -1, cv2.LINE_AA)

    # Asymmetric alignment keyway notch (breaks 90/180 deg symmetry)
    cv2.rectangle(tpl, (cx - 6, 16), (cx + 6, 36), 60, -1)
    # 3 corner mounting holes (asymmetric layout)
    for (hx, hy) in [(32, 32), (size - 32, 32), (32, size - 32)]:
        cv2.circle(tpl, (hx, hy), 7, 50, -1, cv2.LINE_AA)
        cv2.circle(tpl, (hx, hy), 7, 215, 1, cv2.LINE_AA)

    # Laser-etched L-shaped fiducial mark in bottom-right corner
    cv2.line(tpl, (size - 48, size - 28), (size - 26, size - 28), 235, 3, cv2.LINE_AA)
    cv2.line(tpl, (size - 28, size - 48), (size - 28, size - 26), 235, 3, cv2.LINE_AA)

    # Slight optical anti-aliasing blur
    tpl = cv2.GaussianBlur(tpl, (3, 3), 0.7)
    return np.clip(tpl, 0, 255).astype(np.uint8)


def create_base_scene(tpl, width=640, height=480, center=(360, 255), angle_deg=0.0, seed=42):
    """Place the workpiece onto a brushed metallic conveyor background with distractors."""
    rng = np.random.default_rng(seed)

    # Brushed metal background (anisotropic horizontal streaks)
    noise = rng.normal(112, 10, (height, width)).astype(np.float32)
    bg = cv2.GaussianBlur(noise, (21, 3), 0)

    # Add industrial distractors (conveyor guide rails, rivets, partial similar shapes)
    cv2.rectangle(bg, (0, 25), (width, 42), 82, -1)
    cv2.rectangle(bg, (0, height - 40), (width, height - 22), 82, -1)
    for rx in range(50, width, 110):
        cv2.circle(bg, (rx, 33), 6, 155, -1, cv2.LINE_AA)
        cv2.circle(bg, (rx, height - 31), 6, 155, -1, cv2.LINE_AA)

    # Distractor decoy part (similar outer octagon, different inner features)
    decoy = np.full_like(tpl, 112, dtype=np.float32)
    s = tpl.shape[0]
    m, c = 16, 22
    pts = np.array([
        [m + c, m], [s - m - c, m], [s - m, m + c], [s - m, s - m - c],
        [s - m - c, s - m], [m + c, s - m], [m, s - m - c], [m, m + c]
    ], dtype=np.int32)
    cv2.fillPoly(decoy, [pts], 178)
    cv2.polylines(decoy, [pts], True, 70, 2, cv2.LINE_AA)
    cv2.circle(decoy, (s // 2, s // 2), 26, 90, 2, cv2.LINE_AA)
    dx, dy = 120, 240
    bg[dy - s // 2:dy + s // 2, dx - s // 2:dx + s // 2] = decoy

    # Place target workpiece (with optional rotation)
    th, tw = tpl.shape
    if abs(angle_deg) < 1e-6:
        x0 = int(round(center[0] - tw / 2))
        y0 = int(round(center[1] - th / 2))
        bg[y0:y0 + th, x0:x0 + tw] = tpl.astype(np.float32)
    else:
        # Rotate workpiece around its center and blend smoothly onto background
        M = cv2.getRotationMatrix2D((tw / 2.0, th / 2.0), angle_deg, 1.0)
        cos_a, sin_a = abs(M[0, 0]), abs(M[0, 1])
        bw = int(math.ceil(tw * cos_a + th * sin_a))
        bh = int(math.ceil(tw * sin_a + th * cos_a))
        M[0, 2] += bw / 2.0 - tw / 2.0
        M[1, 2] += bh / 2.0 - th / 2.0
        rot_tpl = cv2.warpAffine(tpl.astype(np.float32), M, (bw, bh), flags=cv2.INTER_LINEAR, borderValue=112)
        mask = np.ones((th, tw), dtype=np.float32)
        # Erode mask slightly so outer border blends cleanly
        mask = cv2.erode(mask, np.ones((5, 5), np.uint8))
        rot_mask = cv2.warpAffine(mask, M, (bw, bh), flags=cv2.INTER_LINEAR, borderValue=0)
        x0 = int(round(center[0] - bw / 2.0))
        y0 = int(round(center[1] - bh / 2.0))
        patch = bg[y0:y0 + bh, x0:x0 + bw]
        bg[y0:y0 + bh, x0:x0 + bw] = patch * (1.0 - rot_mask) + rot_tpl * rot_mask

    # Mild sensor noise
    bg += rng.normal(0, 2.0, bg.shape).astype(np.float32)
    return np.clip(bg, 0, 255).astype(np.uint8)


def degrade_specular_glare(img, center):
    """Degradation 1: Strong specular glare hotspot on part + background flare + lighting gradient."""
    h, w = img.shape
    out = img.astype(np.float32)
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)

    # Strong non-uniform illumination ramp
    ramp = 0.65 + 0.65 * (xx / w)
    out = out * ramp

    # Intense specular highlight directly hitting upper-right of the target workpiece
    gx, gy = center[0] + 22, center[1] - 18
    glare1 = 230.0 * np.exp(-((xx - gx) ** 2 / (2 * 28.0 ** 2) + (yy - gy) ** 2 / (2 * 22.0 ** 2)))
    out += glare1

    # Sharp specular metal edge flash in the background (crushes MinMax gradient!)
    cv2.line(out, (480, 90), (575, 130), 255.0, 4)
    cv2.circle(out, (540, 380), 18, 255.0, -1)
    return np.clip(out, 0, 255).astype(np.uint8)


def degrade_low_contrast_blur_noise(img, seed=101):
    """Degradation 2: Low contrast (22%), defocus blur, and camera readout noise."""
    rng = np.random.default_rng(seed)
    out = img.astype(np.float32)
    out = 95.0 + (out - 128.0) * 0.22
    out = cv2.GaussianBlur(out, (7, 7), 1.6)
    out += rng.normal(0, 8.5, out.shape).astype(np.float32)
    return np.clip(out, 0, 255).astype(np.uint8)


def degrade_occlusion_clutter(img, center, seed=202):
    """Degradation 3: ~28% partial occlusion by fixture/oil stain + surface scratches."""
    rng = np.random.default_rng(seed)
    out = img.astype(np.float32)
    cx, cy = int(center[0]), int(center[1])

    # Dark fixture clamp / oil patch covering bottom-left ~28% of workpiece
    cv2.rectangle(out, (cx - 75, cy + 5), (cx + 12, cy + 75), 32.0, -1)
    cv2.circle(out, (cx - 10, cy + 25), 26, 28.0, -1)

    # Bright scratch lines across the workpiece
    cv2.line(out, (cx - 50, cy - 40), (cx + 55, cy + 15), 230.0, 2, cv2.LINE_AA)
    cv2.line(out, (cx - 35, cy - 55), (cx + 40, cy + 35), 220.0, 2, cv2.LINE_AA)
    out += rng.normal(0, 3.0, out.shape).astype(np.float32)
    return np.clip(out, 0, 255).astype(np.uint8)


# ---------------------------------------------------------------------------
# 2. Faithful Reproduction of ClearVision TemplateMatchOperator.cs
# ---------------------------------------------------------------------------

def cv_build_edge_map(gray):
    """Exact reproduction of TemplateMatchOperator.BuildEdgeMap (Lines 341-353)."""
    blurred = cv2.GaussianBlur(gray, (5, 5), 0)
    otsu_thresh, _ = cv2.threshold(blurred, 0, 255, cv2.THRESH_BINARY | cv2.THRESH_OTSU)
    low = max(10.0, otsu_thresh * 0.5)
    high = max(low + 10.0, otsu_thresh)
    return cv2.Canny(blurred, low, high)


def cv_build_gradient_map(gray):
    """Exact reproduction of TemplateMatchOperator.BuildGradientMap (Lines 355-367)."""
    gx = cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3)
    mag = cv2.magnitude(gx, gy)
    return cv2.normalize(mag, None, 0, 255, cv2.NORM_MINMAX, dtype=cv2.CV_8UC1)


def fit_parabolic_subpixel(score_map, peak_xy):
    """Exact reproduction of TemplateMatchOperator.EstimateSubpixelPeak (Lines 975-1004)."""
    px, py = peak_xy
    h, w = score_map.shape
    if px <= 0 or py <= 0 or px >= w - 1 or py >= h - 1:
        return 0.0, 0.0

    def fit_1d(before, center, after):
        denom = before - 2.0 * center + after
        if abs(denom) < 1e-9:
            return 0.0
        return float(np.clip(0.5 * (before - after) / denom, -0.5, 0.5))

    c = float(score_map[py, px])
    ox = fit_1d(float(score_map[py, px - 1]), c, float(score_map[py, px + 1]))
    oy = fit_1d(float(score_map[py - 1, px]), c, float(score_map[py + 1, px]))
    return ox, oy


def run_current_operator(search_img, tpl_img, domain="Gray"):
    """Run current ClearVision TemplateMatchOperator (fixed pose, CCoeffNormed)."""
    t0 = time.perf_counter()
    if domain == "Edge":
        s_prep = cv_build_edge_map(search_img)
        t_prep = cv_build_edge_map(tpl_img)
    elif domain == "Gradient":
        s_prep = cv_build_gradient_map(search_img)
        t_prep = cv_build_gradient_map(tpl_img)
    else:
        s_prep = search_img
        t_prep = tpl_img

    res = cv2.matchTemplate(s_prep, t_prep, cv2.TM_CCOEFF_NORMED)
    res = np.where(np.isfinite(res), res, 0.0).astype(np.float32)
    _, max_val, _, max_loc = cv2.minMaxLoc(res)
    ox, oy = fit_parabolic_subpixel(res, max_loc)
    th, tw = tpl_img.shape
    cx = max_loc[0] + ox + tw / 2.0
    cy = max_loc[1] + oy + th / 2.0
    dt_ms = (time.perf_counter() - t0) * 1000.0
    return {
        "center": (cx, cy),
        "score": float(max_val),
        "time_ms": dt_ms,
        "score_map": res,
        "top_left": max_loc,
    }


# ---------------------------------------------------------------------------
# 3. Industrial Improved Scheme: Normalized Gradient Vector Cross-Correlation
#    (Steger / HALCON Shape-Based Similarity via 2x FFT TM_CCORR)
# ---------------------------------------------------------------------------

def compute_unit_gradient_field(gray, is_template=False, mag_percentile=75, min_mag_floor=12.0):
    """
    Compute unit-normalized gradient vector field (gx_hat, gy_hat).
    - Local per-pixel normalization makes it invariant to arbitrary non-linear
      illumination and localized specular glare spikes (no global MinMax crushing!).
    - For template: keep only strong structural edge pixels (sparse support mask)
      so flat interior regions don't dilute the score under occlusion/clutter.
    - For search image: suppress flat-region noise with soft floor.
    """
    smooth = cv2.GaussianBlur(gray, (3, 3), 0.8)
    gx = cv2.Sobel(smooth, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(smooth, cv2.CV_32F, 0, 1, ksize=3)
    mag = cv2.magnitude(gx, gy)

    if is_template:
        # Adaptive edge threshold based on template's own gradient distribution
        nonzero = mag[mag > min_mag_floor]
        thresh = max(min_mag_floor, float(np.percentile(nonzero, mag_percentile))) if nonzero.size > 0 else min_mag_floor
        mask = (mag >= thresh).astype(np.float32)
        n_edges = float(np.sum(mask))
        inv_mag = np.where(mask > 0, 1.0 / (mag + 1e-6), 0.0).astype(np.float32)
        gx_hat = gx * inv_mag
        gy_hat = gy * inv_mag
        return gx_hat, gy_hat, max(n_edges, 1.0)
    else:
        # Soft-gated unit vector in search image: suppresses pure sensor noise
        # while remaining completely invariant to glare magnitude spikes!
        # Using mag / (mag^2 + eps^2) style or hard/soft noise gate
        noise_floor = max(4.0, float(np.percentile(mag, 55)) * 0.6)
        weight = np.where(mag >= noise_floor, 1.0 / (mag + 1e-6), 0.0).astype(np.float32)
        gx_hat = gx * weight
        gy_hat = gy * weight
        return gx_hat, gy_hat, 0.0


def run_improved_ngvc(search_img, tpl_img):
    """
    Run Improved NGVC (Normalized Gradient Vector Cross-Correlation):
      S(x,y) = (CCorr(I_gx_hat, T_gx_hat) + CCorr(I_gy_hat, T_gy_hat)) / N_edge
    100% deterministic, uses OpenCV's built-in FFT TM_CCORR, trivial to port to C# OpenCvSharp!
    """
    t0 = time.perf_counter()
    s_gx, s_gy, _ = compute_unit_gradient_field(search_img, is_template=False)
    t_gx, t_gy, n_edges = compute_unit_gradient_field(tpl_img, is_template=True)

    res_x = cv2.matchTemplate(s_gx, t_gx, cv2.TM_CCORR)
    res_y = cv2.matchTemplate(s_gy, t_gy, cv2.TM_CCORR)
    score_map = (res_x + res_y) / n_edges

    _, max_val, _, max_loc = cv2.minMaxLoc(score_map)
    ox, oy = fit_parabolic_subpixel(score_map, max_loc)
    th, tw = tpl_img.shape
    cx = max_loc[0] + ox + tw / 2.0
    cy = max_loc[1] + oy + th / 2.0
    dt_ms = (time.perf_counter() - t0) * 1000.0
    return {
        "center": (cx, cy),
        "score": float(max_val),
        "time_ms": dt_ms,
        "score_map": score_map,
        "top_left": max_loc,
    }


# ---------------------------------------------------------------------------
# 4. Pose Search Benchmark (Rotation): Current Pyramid vs Spatial Coarse-to-Fine
# ---------------------------------------------------------------------------

def rotate_template_with_mask(tpl, angle_deg):
    th, tw = tpl.shape
    M = cv2.getRotationMatrix2D((tw / 2.0, th / 2.0), angle_deg, 1.0)
    cos_a, sin_a = abs(M[0, 0]), abs(M[0, 1])
    bw = max(1, int(math.ceil(tw * cos_a + th * sin_a)))
    bh = max(1, int(math.ceil(tw * sin_a + th * cos_a)))
    M[0, 2] += bw / 2.0 - tw / 2.0
    M[1, 2] += bh / 2.0 - th / 2.0
    rot = cv2.warpAffine(tpl, M, (bw, bh), flags=cv2.INTER_LINEAR, borderValue=0)
    mask = cv2.warpAffine(np.full((th, tw), 255, dtype=np.uint8), M, (bw, bh), flags=cv2.INTER_NEAREST, borderValue=0)
    return rot, mask


def run_current_pose_pyramid(search_img, tpl_img, angle_start=-20.0, angle_extent=40.0, angle_step=1.0, levels=3):
    """
    Reproduces TemplateMatchOperator.cs FindPoseMatches + SelectCoarsePoseCandidates:
    - Coarse level evaluates all angles, keeps top 64, expands by angleStep * 2^(coarseLevel+1),
    - Fine level runs FULL-IMAGE masked matchTemplate for every expanded angle!
    """
    t0 = time.perf_counter()
    angles = np.arange(angle_start, angle_start + angle_extent + 1e-6, angle_step)
    coarse_level = levels - 1
    scale = 1.0 / (1 << coarse_level)

    c_search = cv2.resize(search_img, (max(1, round(search_img.shape[1] * scale)), max(1, round(search_img.shape[0] * scale))), interpolation=cv2.INTER_AREA)
    c_tpl = cv2.resize(tpl_img, (max(1, round(tpl_img.shape[1] * scale)), max(1, round(tpl_img.shape[0] * scale))), interpolation=cv2.INTER_AREA)

    coarse_scored = []
    for a in angles:
        rt, rm = rotate_template_with_mask(c_tpl, a)
        if rt.shape[0] > c_search.shape[0] or rt.shape[1] > c_search.shape[1]:
            continue
        res = cv2.matchTemplate(c_search, rt, cv2.TM_CCOEFF_NORMED, mask=rm)
        res = np.where(np.isfinite(res), res, 0.0)
        _, mv, _, _ = cv2.minMaxLoc(res)
        if mv >= 0.35:
            coarse_scored.append((mv, a))

    coarse_scored.sort(reverse=True)
    selected = [a for _, a in coarse_scored[:64]]
    radius = angle_step * (1 << (coarse_level + 1))  # 8 deg when levels=3
    expanded = [a for a in angles if any(abs(a - s) <= radius + 1e-9 for s in selected)] if selected else list(angles)

    best = (-1.0, (0.0, 0.0), 0.0)
    for a in expanded:
        rt, rm = rotate_template_with_mask(tpl_img, a)
        res = cv2.matchTemplate(search_img, rt, cv2.TM_CCOEFF_NORMED, mask=rm)
        res = np.where(np.isfinite(res), res, 0.0).astype(np.float32)
        _, mv, _, ml = cv2.minMaxLoc(res)
        if mv > best[0]:
            ox, oy = fit_parabolic_subpixel(res, ml)
            best = (float(mv), (ml[0] + ox + rt.shape[1] / 2.0, ml[1] + oy + rt.shape[0] / 2.0), float(a))

    dt_ms = (time.perf_counter() - t0) * 1000.0
    return {"score": best[0], "center": best[1], "angle": best[2], "time_ms": dt_ms, "fine_angles_evaluated": len(expanded)}


def run_improved_pose_pyramid_ngvc(search_img, tpl_img, angle_start=-20.0, angle_extent=40.0, angle_step=1.0, levels=3):
    """
    Improved Spatial Coarse-to-Fine Pyramid + NGVC:
    - Coarse level (scale 1/4, angle step 4 deg): fast NGVC over coarse image, pick top-3 (x, y, angle) peaks.
    - Fine level: crop tight local ROI around each coarse peak (margin = 20px) and refine ONLY angle +/- 4 deg!
    """
    t0 = time.perf_counter()
    coarse_level = levels - 1
    factor = 1 << coarse_level
    scale = 1.0 / factor

    c_search = cv2.resize(search_img, (max(1, round(search_img.shape[1] * scale)), max(1, round(search_img.shape[0] * scale))), interpolation=cv2.INTER_AREA)
    c_tpl = cv2.resize(tpl_img, (max(1, round(tpl_img.shape[1] * scale)), max(1, round(tpl_img.shape[0] * scale))), interpolation=cv2.INTER_AREA)

    # Precompute coarse search unit gradient field ONCE
    cs_gx, cs_gy, _ = compute_unit_gradient_field(c_search, is_template=False)
    coarse_step = max(angle_step, float(factor))  # 4 deg at level 2
    coarse_angles = np.arange(angle_start, angle_start + angle_extent + 1e-6, coarse_step)

    coarse_peaks = []
    for a in coarse_angles:
        rt, _ = rotate_template_with_mask(c_tpl, a)
        if rt.shape[0] > c_search.shape[0] or rt.shape[1] > c_search.shape[1]:
            continue
        t_gx, t_gy, n_e = compute_unit_gradient_field(rt, is_template=True, min_mag_floor=8.0)
        smap = (cv2.matchTemplate(cs_gx, t_gx, cv2.TM_CCORR) + cv2.matchTemplate(cs_gy, t_gy, cv2.TM_CCORR)) / n_e
        _, mv, _, ml = cv2.minMaxLoc(smap)
        cx_full = (ml[0] + rt.shape[1] / 2.0) * factor
        cy_full = (ml[1] + rt.shape[0] / 2.0) * factor
        coarse_peaks.append((float(mv), cx_full, cy_full, float(a)))

    coarse_peaks.sort(reverse=True)
    top_seeds = coarse_peaks[:3]

    # Precompute fine search unit gradient field ONCE
    fs_gx, fs_gy, _ = compute_unit_gradient_field(search_img, is_template=False)
    H, W = search_img.shape

    best = (-1.0, (0.0, 0.0), 0.0)
    fine_evals = 0
    seen_angles = set()
    for _, sx, sy, sa in top_seeds:
        local_angles = np.arange(max(angle_start, sa - coarse_step), min(angle_start + angle_extent, sa + coarse_step) + 1e-6, angle_step)
        for a in local_angles:
            a_key = (round(sx / 10), round(sy / 10), round(float(a), 2))
            if a_key in seen_angles:
                continue
            seen_angles.add(a_key)
            rt, _ = rotate_template_with_mask(tpl_img, float(a))
            rth, rtw = rt.shape
            margin = 20
            x0 = max(0, int(round(sx - rtw / 2.0)) - margin)
            y0 = max(0, int(round(sy - rth / 2.0)) - margin)
            x1 = min(W, int(round(sx + rtw / 2.0)) + margin)
            y1 = min(H, int(round(sy + rth / 2.0)) + margin)
            if (x1 - x0) < rtw or (y1 - y0) < rth:
                continue
            t_gx, t_gy, n_e = compute_unit_gradient_field(rt, is_template=True)
            smap = (
                cv2.matchTemplate(fs_gx[y0:y1, x0:x1], t_gx, cv2.TM_CCORR)
                + cv2.matchTemplate(fs_gy[y0:y1, x0:x1], t_gy, cv2.TM_CCORR)
            ) / n_e
            fine_evals += 1
            _, mv, _, ml = cv2.minMaxLoc(smap)
            if mv > best[0]:
                ox, oy = fit_parabolic_subpixel(smap, ml)
                best = (float(mv), (x0 + ml[0] + ox + rtw / 2.0, y0 + ml[1] + oy + rth / 2.0), float(a))

    dt_ms = (time.perf_counter() - t0) * 1000.0
    return {"score": best[0], "center": best[1], "angle": best[2], "time_ms": dt_ms, "fine_angles_evaluated": fine_evals}


# ---------------------------------------------------------------------------
# 5. Main Benchmark & Visualization
# ---------------------------------------------------------------------------

def main():
    out_dir = os.path.dirname(os.path.abspath(__file__))
    tpl = create_industrial_workpiece(140)
    gt_center = (360.0, 255.0)
    base_scene = create_base_scene(tpl, center=gt_center, angle_deg=0.0, seed=42)

    scenes = [
        ("1. Clean Baseline", base_scene),
        ("2. Specular Glare + Ramp", degrade_specular_glare(base_scene, gt_center)),
        ("3. Low Contrast + Blur + Noise", degrade_low_contrast_blur_noise(base_scene)),
        ("4. 28% Occlusion + Scratches", degrade_occlusion_clutter(base_scene, gt_center)),
    ]

    methods = [
        ("Current: Gray (ZNCC)", lambda s, t: run_current_operator(s, t, "Gray")),
        ("Current: Gradient (MinMax)", lambda s, t: run_current_operator(s, t, "Gradient")),
        ("Current: Edge (Otsu+Canny)", lambda s, t: run_current_operator(s, t, "Edge")),
        ("Improved: NGVC (Unit Grad)", lambda s, t: run_improved_ngvc(s, t)),
    ]

    # Warmup
    _ = run_current_operator(base_scene, tpl, "Gray")
    _ = run_improved_ngvc(base_scene, tpl)

    results_table = {}
    print("=" * 98)
    print(f"{'Scene':<30} | {'Method':<26} | {'Score':>7} | {'Err(px)':>8} | {'Time(ms)':>8} | {'Pass?':>5}")
    print("-" * 98)

    for s_name, s_img in scenes:
        results_table[s_name] = {}
        for m_name, m_fn in methods:
            # Average runtime over 5 runs for stability
            times = []
            res = None
            for _ in range(5):
                res = m_fn(s_img, tpl)
                times.append(res["time_ms"])
            res["time_ms"] = float(np.median(times))
            err = math.hypot(res["center"][0] - gt_center[0], res["center"][1] - gt_center[1])
            res["err_px"] = err
            # Localization pass if error < 3.0 px
            res["loc_ok"] = err < 3.0
            results_table[s_name][m_name] = res
            status = "OK" if res["loc_ok"] else "FAIL"
            print(f"{s_name:<30} | {m_name:<26} | {res['score']:7.3f} | {err:8.2f} | {res['time_ms']:8.2f} | {status:>5}")
        print("-" * 98)

    # Pose Search Benchmark (+14.0 deg rotation + Specular Glare)
    gt_angle = 14.0
    rot_scene_clean = create_base_scene(tpl, center=gt_center, angle_deg=gt_angle, seed=77)
    rot_scene_glare = degrade_specular_glare(rot_scene_clean, gt_center)

    pose_cur = run_current_pose_pyramid(rot_scene_glare, tpl, -20.0, 40.0, 1.0, levels=3)
    pose_imp = run_improved_pose_pyramid_ngvc(rot_scene_glare, tpl, -20.0, 40.0, 1.0, levels=3)
    cur_pose_err = math.hypot(pose_cur["center"][0] - gt_center[0], pose_cur["center"][1] - gt_center[1])
    imp_pose_err = math.hypot(pose_imp["center"][0] - gt_center[0], pose_imp["center"][1] - gt_center[1])

    print("\n=== POSE SEARCH BENCHMARK (Target: +14.0 deg, Specular Glare, Range [-20, +20], Step 1 deg, Pyramid=3) ===")
    print(f"Current Pyramid (Gray ZNCC): score={pose_cur['score']:.3f}, err={cur_pose_err:.2f}px, angle={pose_cur['angle']:.1f}deg (GT {gt_angle}), fine_evals={pose_cur['fine_angles_evaluated']}, time={pose_cur['time_ms']:.1f}ms")
    print(f"Improved Spatial Pyramid (NGVC): score={pose_imp['score']:.3f}, err={imp_pose_err:.2f}px, angle={pose_imp['angle']:.1f}deg (GT {gt_angle}), fine_evals={pose_imp['fine_angles_evaluated']}, time={pose_imp['time_ms']:.1f}ms")
    print(f"Speedup: {pose_cur['time_ms'] / max(pose_imp['time_ms'], 0.1):.1f}x")

    # -----------------------------------------------------------------------
    # 6. Generate Clean Visual Comparison Grid
    # -----------------------------------------------------------------------
    fig = plt.figure(figsize=(16, 13), dpi=140)
    gs = fig.add_gridspec(5, 4, height_ratios=[1, 1, 1, 1, 0.85], hspace=0.34, wspace=0.14)
    fig.suptitle("ClearVision TemplateMatchOperator: Current Domains vs. Improved NGVC (Unit Gradient Vector Correlation)", fontsize=14, fontweight="bold", y=0.985)

    th, tw = tpl.shape
    for r, (s_name, s_img) in enumerate(scenes):
        for c, (m_name, _) in enumerate(methods):
            ax = fig.add_subplot(gs[r, c])
            res = results_table[s_name][m_name]
            ax.imshow(s_img, cmap="gray", vmin=0, vmax=255)
            # Ground truth box (dashed cyan)
            gt_rect = patches.Rectangle((gt_center[0] - tw / 2, gt_center[1] - th / 2), tw, th,
                                        linewidth=1.3, edgecolor="cyan", linestyle="--", facecolor="none")
            ax.add_patch(gt_rect)
            # Predicted box (green if OK, red if FAIL)
            color = "#00e676" if res["loc_ok"] else "#ff1744"
            px, py = res["center"]
            pred_rect = patches.Rectangle((px - tw / 2, py - th / 2), tw, th,
                                          linewidth=2.0, edgecolor=color, facecolor="none")
            ax.add_patch(pred_rect)
            ax.plot(px, py, marker="+", color=color, markersize=10, markeredgewidth=2)

            if r == 0:
                ax.set_title(m_name, fontsize=10.5, fontweight="bold", pad=6)
            if c == 0:
                ax.set_ylabel(s_name, fontsize=9.5, fontweight="bold")
            badge = f"Score={res['score']:.2f} | Err={res['err_px']:.1f}px | {res['time_ms']:.1f}ms"
            ax.text(8, 28, badge, color="white", fontsize=8.5, fontweight="bold",
                    bbox=dict(facecolor="#1b5e20" if res["loc_ok"] else "#b71c1c", alpha=0.85, pad=2.5, edgecolor="none"))
            ax.set_xticks([])
            ax.set_yticks([])

    # Bottom row: Summary bar charts (Left: Localization Error, Right: Pose Search Speedup)
    ax_bar1 = fig.add_subplot(gs[4, 0:2])
    x = np.arange(len(scenes))
    width = 0.2
    colors = ["#5c6bc0", "#ffa726", "#ef5350", "#26a69a"]
    for idx, (m_name, _) in enumerate(methods):
        errs = [min(results_table[s_name][m_name]["err_px"], 50.0) for s_name, _ in scenes]
        ax_bar1.bar(x + (idx - 1.5) * width, errs, width, label=m_name, color=colors[idx])
    ax_bar1.axhline(3.0, color="gray", linestyle="--", linewidth=1, label="Pass Threshold (3 px)")
    ax_bar1.set_xticks(x)
    ax_bar1.set_xticklabels(["Clean", "Glare+Ramp", "LowContrast+Blur", "28% Occlusion"], fontsize=9)
    ax_bar1.set_ylabel("Error (px, capped at 50)")
    ax_bar1.set_title("Localization Error Across Degradations (Lower is Better)", fontsize=10.5, fontweight="bold")
    ax_bar1.legend(fontsize=7.5, ncol=2, loc="upper left")
    ax_bar1.grid(axis="y", alpha=0.3)

    ax_bar2 = fig.add_subplot(gs[4, 2:4])
    p_labels = ["Current Pyramid\n(Full-Image Fine Search)", "Improved Spatial Pyramid\n(Local ROI + NGVC)"]
    p_times = [pose_cur["time_ms"], pose_imp["time_ms"]]
    p_colors = ["#ef5350", "#26a69a"]
    bars = ax_bar2.bar(p_labels, p_times, color=p_colors, width=0.45)
    for bar, tval, errv, angv in zip(bars, p_times, [cur_pose_err, imp_pose_err], [pose_cur["angle"], pose_imp["angle"]]):
        ax_bar2.text(bar.get_x() + bar.get_width() / 2, bar.get_height() + max(p_times) * 0.03,
                     f"{tval:.1f} ms\n(Err={errv:.1f}px, Ang={angv:.1f}°)", ha="center", va="bottom", fontsize=9, fontweight="bold")
    ax_bar2.set_ylim(0, max(p_times) * 1.28)
    ax_bar2.set_ylabel("Runtime (ms)")
    ax_bar2.set_title("Rotation Pose Search (+14° under Glare, 41 Angles, L=3)", fontsize=10.5, fontweight="bold")
    ax_bar2.grid(axis="y", alpha=0.3)

    out_png = os.path.join(out_dir, "comparison_results.png")
    fig.savefig(out_png, bbox_inches="tight")
    plt.close(fig)
    print(f"\nSaved comparison figure to: {out_png}")


if __name__ == "__main__":
    main()
