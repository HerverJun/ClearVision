#!/usr/bin/env python3
"""
ClearVision Operator Study Benchmark: GeometricFittingOperator
Reproduces current GeometricFittingOperator (4x Bicubic + Fixed Binary Threshold + Kasa / OpenCV FitEllipse / L2 FitLine)
against Industrial Upgrade (1x Devernay Subpixel Edge Chains / Direct Point Cloud + Taubin-GeoTukey / Halir-Flusser Sampson-Tukey / Orthogonal TLS-Tukey).
"""

from __future__ import annotations

import math
import time
from pathlib import Path
from typing import Tuple

import cv2
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np


# ==============================================================================
# 1. Current ClearVision GeometricFittingOperator Reproduction
# ==============================================================================

def legacy_extract_contour_points(
    gray: np.ndarray,
    threshold: float = 127.0,
    min_area: int = 100,
    upscale: int = 4,
) -> np.ndarray:
    h, w = gray.shape[:2]
    upsampled = cv2.resize(gray, (w * upscale, h * upscale), interpolation=cv2.INTER_CUBIC)
    _, binary = cv2.threshold(upsampled, threshold, 255, cv2.THRESH_BINARY)
    contours, _ = cv2.findContours(binary, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
    scaled_min_area = max(1, min_area * upscale * upscale)
    valid = [c for c in contours if cv2.contourArea(c) >= scaled_min_area]
    if not valid:
        return np.empty((0, 2), dtype=np.float64)
    largest = max(valid, key=cv2.contourArea)
    pts = largest.reshape(-1, 2).astype(np.float64) / float(upscale)
    return pts


def legacy_kasa_circle_fit(pts: np.ndarray) -> Tuple[float, float, float]:
    n = len(pts)
    if n < 3:
        return 0.0, 0.0, 0.0
    mean_xy = pts.mean(axis=0)
    centered = pts - mean_xy
    scale = np.sqrt((centered ** 2).sum(axis=1)).mean()
    if scale < 1e-9:
        return 0.0, 0.0, 0.0
    u = centered[:, 0] / scale
    v = centered[:, 1] / scale
    sx, sy = u.sum(), v.sum()
    sx2, sy2, sxy = (u * u).sum(), (v * v).sum(), (u * v).sum()
    sx3, sy3 = (u ** 3).sum(), (v ** 3).sum()
    sx2y, sxy2 = (u * u * v).sum(), (u * v * v).sum()

    a = n * sx2 - sx * sx
    b = n * sxy - sx * sy
    c = n * sy2 - sy * sy
    d = 0.5 * (n * sx3 + n * sxy2 - sx * sx2 - sx * sy2)
    e = 0.5 * (n * sx2y + n * sy3 - sy * sx2 - sy * sy2)
    det = a * c - b * b
    if abs(det) < 1e-10:
        return 0.0, 0.0, 0.0
    ncx = (d * c - b * e) / det
    ncy = (a * e - b * d) / det
    nr = math.sqrt(
        max(
            0.0,
            (sx2 / n) - (2 * ncx * sx / n) + ncx * ncx + (sy2 / n) - (2 * ncy * sy / n) + ncy * ncy,
        )
    )
    return float(ncx * scale + mean_xy[0]), float(ncy * scale + mean_xy[1]), float(nr * scale)


def legacy_ransac_kasa_circle_fit(
    pts: np.ndarray, iterations: int = 250, threshold: float = 2.0, seed: int = 42
) -> Tuple[float, float, float]:
    rng = np.random.default_rng(seed)
    n = len(pts)
    if n < 3:
        return 0.0, 0.0, 0.0
    best_inliers = None
    best_mean_res = float("inf")
    for _ in range(iterations):
        idx = rng.choice(n, size=3, replace=False)
        p1, p2, p3 = pts[idx[0]], pts[idx[1]], pts[idx[2]]
        a = p1[0] * (p2[1] - p3[1]) - p1[1] * (p2[0] - p3[0]) + p2[0] * p3[1] - p3[0] * p2[1]
        if abs(a) < 1e-6:
            continue
        s1 = p1[0] ** 2 + p1[1] ** 2
        s2 = p2[0] ** 2 + p2[1] ** 2
        s3 = p3[0] ** 2 + p3[1] ** 2
        cx = (s1 * (p3[1] - p2[1]) + s2 * (p1[1] - p3[1]) + s3 * (p2[1] - p1[1])) / (2.0 * a)
        cy = (s1 * (p2[0] - p3[0]) + s2 * (p3[0] - p1[0]) + s3 * (p1[0] - p2[0])) / (2.0 * a)
        r = math.hypot(p1[0] - cx, p1[1] - cy)
        res = np.abs(np.hypot(pts[:, 0] - cx, pts[:, 1] - cy) - r)
        mask = res <= threshold
        cnt = int(mask.sum())
        if cnt < 3:
            continue
        mean_r = float(res[mask].mean())
        if best_inliers is None or cnt > len(best_inliers) or (cnt == len(best_inliers) and mean_r < best_mean_res):
            best_inliers = pts[mask]
            best_mean_res = mean_r
    if best_inliers is None:
        return legacy_kasa_circle_fit(pts)
    return legacy_kasa_circle_fit(best_inliers)


# ==============================================================================
# 2. Industrial Upgrade Algorithms
# ==============================================================================

def devernay_subpixel_edges(
    gray: np.ndarray,
    sigma: float = 1.2,
    low_thresh: float = 25.0,
    high_thresh: float = 60.0,
) -> np.ndarray:
    """1x continuous Gaussian-derivative subpixel edge extraction (Devernay 1995)."""
    radius = max(1, int(math.ceil(sigma * 3.0)))
    xs = np.arange(-radius, radius + 1, dtype=np.float64)
    g = np.exp(-(xs ** 2) / (2.0 * sigma * sigma))
    g /= g.sum()
    gd = xs * np.exp(-(xs ** 2) / (2.0 * sigma * sigma))
    moment = float(np.sum(xs * gd))
    gd *= 4.0 / max(moment, 1e-12)

    img = gray.astype(np.float64)
    gx = cv2.sepFilter2D(img, cv2.CV_64F, gd, g, borderType=cv2.BORDER_REPLICATE)
    gy = cv2.sepFilter2D(img, cv2.CV_64F, g, gd, borderType=cv2.BORDER_REPLICATE)
    mag = np.hypot(gx, gy)

    h, w = mag.shape
    ax_horiz = np.abs(gx) >= np.abs(gy)
    cand = np.zeros((h, w), dtype=bool)
    off_x = np.zeros((h, w), dtype=np.float64)
    off_y = np.zeros((h, w), dtype=np.float64)

    m_c = mag[1:-1, 1:-1]
    m_l = mag[1:-1, :-2]
    m_r = mag[1:-1, 2:]
    h_mask = ax_horiz[1:-1, 1:-1] & (m_c >= low_thresh) & (m_c >= m_l) & (m_c > m_r)
    denom_h = m_l - 2.0 * m_c + m_r
    delta_h = np.where(np.abs(denom_h) > 1e-9, np.clip(0.5 * (m_l - m_r) / denom_h, -0.5, 0.5), 0.0)

    m_u = mag[:-2, 1:-1]
    m_d = mag[2:, 1:-1]
    v_mask = (~ax_horiz[1:-1, 1:-1]) & (m_c >= low_thresh) & (m_c >= m_u) & (m_c > m_d)
    denom_v = m_u - 2.0 * m_c + m_d
    delta_v = np.where(np.abs(denom_v) > 1e-9, np.clip(0.5 * (m_u - m_d) / denom_v, -0.5, 0.5), 0.0)

    cand[1:-1, 1:-1] = h_mask | v_mask
    off_x[1:-1, 1:-1] = np.where(h_mask, delta_h, 0.0)
    off_y[1:-1, 1:-1] = np.where(v_mask, delta_v, 0.0)

    _, labels = cv2.connectedComponents(cand.astype(np.uint8), connectivity=8)
    strong_labels = np.unique(labels[cand & (mag >= high_thresh)])
    valid_mask = np.isin(labels, strong_labels) & (labels > 0)
    ys, xs_idx = np.nonzero(valid_mask)
    if len(xs_idx) == 0:
        return np.empty((0, 2), dtype=np.float64)
    sub_x = xs_idx.astype(np.float64) + off_x[ys, xs_idx]
    sub_y = ys.astype(np.float64) + off_y[ys, xs_idx]
    return np.column_stack([sub_x, sub_y])


def robust_mad_scale(residuals: np.ndarray, floor: float = 0.05) -> float:
    med = float(np.median(residuals))
    mad = float(np.median(np.abs(residuals - med))) * 1.4826
    return max(mad, floor)


def tukey_weights(residuals: np.ndarray, scale: float, k: float = 4.685) -> np.ndarray:
    u = np.abs(residuals) / (k * scale)
    return np.where(u < 1.0, (1.0 - u * u) ** 2, 0.0)


def taubin_circle_fit(pts: np.ndarray, weights: np.ndarray | None = None) -> Tuple[float, float, float]:
    """Weighted Taubin (1991) algebraic circle fit eliminating Kasa small-arc bias."""
    n = len(pts)
    if n < 3:
        return 0.0, 0.0, 0.0
    w = np.ones(n, dtype=np.float64) if weights is None else np.asarray(weights, dtype=np.float64)
    w_sum = float(w.sum())
    if w_sum <= 1e-12:
        return 0.0, 0.0, 0.0
    wn = w / w_sum

    mx = float(np.sum(wn * pts[:, 0]))
    my = float(np.sum(wn * pts[:, 1]))
    dx = pts[:, 0] - mx
    dy = pts[:, 1] - my
    scale = float(np.sqrt(np.sum(wn * (dx * dx + dy * dy))))
    if scale < 1e-9:
        return 0.0, 0.0, 0.0

    u = dx / scale
    v = dy / scale
    z = u * u + v * v
    mz = float(np.sum(wn * z))

    mxx = float(np.sum(wn * u * u))
    myy = float(np.sum(wn * v * v))
    mxy = float(np.sum(wn * u * v))
    mxz = float(np.sum(wn * u * z))
    myz = float(np.sum(wn * v * z))
    var_z = float(np.sum(wn * z * z)) - mz * mz
    cov_xy = mxx * myy - mxy * mxy

    a3 = 4.0 * mz
    a2 = -4.0 * mz * mz - var_z
    a1 = var_z * mz + 4.0 * cov_xy * mz - mxz * mxz - myz * myz
    a0 = mxz * (mxz * myy - myz * mxy) + myz * (myz * mxx - mxz * mxy) - var_z * cov_xy

    eta = 0.0
    for _ in range(20):
        val = a0 + eta * (a1 + eta * (a2 + eta * a3))
        der = a1 + eta * (2.0 * a2 + eta * 3.0 * a3)
        if abs(der) < 1e-15:
            break
        nxt = max(0.0, eta - val / der)
        if abs(nxt - eta) < 1e-12:
            eta = nxt
            break
        eta = nxt

    denom = (mxx - eta) * (myy - eta) - mxy * mxy
    if abs(denom) < 1e-12:
        return legacy_kasa_circle_fit(pts)
    cu = (mxz * (myy - eta) - myz * mxy) / (2.0 * denom)
    cv = (myz * (mxx - eta) - mxz * mxy) / (2.0 * denom)
    r_norm = math.sqrt(max(0.0, cu * cu + cv * cv + mz + 2.0 * eta))
    return mx + cu * scale, my + cv * scale, r_norm * scale


def taubin_geotukey_circle_fit(pts: np.ndarray, max_iters: int = 25) -> Tuple[float, float, float]:
    """Taubin seed + Damped Gauss-Newton Orthogonal Geometric Tukey Biweight IRLS."""
    cx, cy, r = taubin_circle_fit(pts)
    if r <= 0:
        return 0.0, 0.0, 0.0

    lam = 1e-3
    for _ in range(max_iters):
        dx = pts[:, 0] - cx
        dy = pts[:, 1] - cy
        dist = np.hypot(dx, dy)
        res = dist - r
        scale = robust_mad_scale(res, floor=0.05)
        w = tukey_weights(res, scale)
        if np.sum(w > 0) < 3:
            break

        valid = dist > 1e-9
        wv = w[valid]
        ux = dx[valid] / dist[valid]
        uy = dy[valid] / dist[valid]
        rv = res[valid]

        J = np.column_stack([-ux, -uy, -np.ones_like(ux)])
        JW = J * wv[:, None]
        H = JW.T @ J + lam * np.eye(3)
        g = JW.T @ rv
        try:
            delta = -np.linalg.solve(H, g)
        except np.linalg.LinAlgError:
            break

        ncx, ncy, nr = cx + float(delta[0]), cy + float(delta[1]), r + float(delta[2])
        if nr <= 0:
            lam *= 10.0
            continue
        cx, cy, r = ncx, ncy, nr
        if float(np.max(np.abs(delta))) < 1e-6:
            break
    return cx, cy, r


def halir_flusser_ellipse_fit(
    pts: np.ndarray, weights: np.ndarray | None = None
) -> Tuple[float, float, float, float, float] | None:
    """Weighted Halir & Flusser (1998) Direct Ellipse Fit -> (cx, cy, major, minor, angle_deg)."""
    n = len(pts)
    if n < 5:
        return None
    w = np.ones(n, dtype=np.float64) if weights is None else np.asarray(weights, dtype=np.float64)
    if np.sum(w > 1e-9) < 5:
        return None
    sw = np.sqrt(np.maximum(w, 0.0))
    w_sum = float(np.sum(w))
    mx = float(np.sum(w * pts[:, 0]) / w_sum)
    my = float(np.sum(w * pts[:, 1]) / w_sum)
    scale = float(np.sqrt(np.sum(w * ((pts[:, 0] - mx) ** 2 + (pts[:, 1] - my) ** 2)) / w_sum))
    if scale < 1e-9:
        return None

    u = (pts[:, 0] - mx) / scale
    v = (pts[:, 1] - my) / scale
    D1 = np.column_stack([u * u, u * v, v * v]) * sw[:, None]
    D2 = np.column_stack([u, v, np.ones(n)]) * sw[:, None]
    S1 = D1.T @ D1
    S2 = D1.T @ D2
    S3 = D2.T @ D2
    try:
        T = -np.linalg.solve(S3, S2.T)
    except np.linalg.LinAlgError:
        return None
    M_raw = S1 + S2 @ T
    M = np.array([
        [M_raw[2, 0] * 0.5, M_raw[2, 1] * 0.5, M_raw[2, 2] * 0.5],
        [-M_raw[1, 0], -M_raw[1, 1], -M_raw[1, 2]],
        [M_raw[0, 0] * 0.5, M_raw[0, 1] * 0.5, M_raw[0, 2] * 0.5],
    ], dtype=np.float64)

    eigvals, eigvecs = np.linalg.eig(M)
    best_a1 = None
    best_eig = float("inf")
    for idx in range(3):
        if abs(eigvals[idx].imag) > 1e-6:
            continue
        vec = eigvecs[:, idx].real
        cond = 4.0 * vec[0] * vec[2] - vec[1] * vec[1]
        if cond > 1e-12 and eigvals[idx].real < best_eig:
            best_eig = float(eigvals[idx].real)
            best_a1 = vec / math.sqrt(cond)
    if best_a1 is None:
        return None

    a2 = T @ best_a1
    A, B, C = float(best_a1[0]), float(best_a1[1]), float(best_a1[2])
    D, E, F = float(a2[0]), float(a2[1]), float(a2[2])
    if A + C < 0.0:
        A, B, C, D, E, F = -A, -B, -C, -D, -E, -F

    det = 4.0 * A * C - B * B
    if det <= 1e-12:
        return None
    uc = (B * E - 2.0 * C * D) / det
    vc = (B * D - 2.0 * A * E) / det
    fc = 0.5 * (D * uc + E * vc) + F
    if fc >= -1e-12:
        return None

    rad_term = math.hypot(A - C, B)
    lam1 = 0.5 * (A + C - rad_term)
    lam2 = 0.5 * (A + C + rad_term)
    if lam1 <= 1e-12 or lam2 <= 1e-12:
        return None

    semi_major = math.sqrt(-fc / lam1) * scale
    semi_minor = math.sqrt(-fc / lam2) * scale
    theta_deg = (math.degrees(0.5 * math.atan2(-B, C - A))) % 180.0
    cx = mx + uc * scale
    cy = my + vc * scale
    return cx, cy, 2.0 * semi_major, 2.0 * semi_minor, theta_deg


def sampson_ellipse_residuals(pts: np.ndarray, model: Tuple[float, float, float, float, float]) -> np.ndarray:
    cx, cy, major, minor, ang_deg = model
    a = max(major * 0.5, 1e-6)
    b = max(minor * 0.5, 1e-6)
    rad = math.radians(ang_deg)
    ca, sa = math.cos(rad), math.sin(rad)
    dx = pts[:, 0] - cx
    dy = pts[:, 1] - cy
    lx = dx * ca + dy * sa
    ly = -dx * sa + dy * ca
    f = (lx / a) ** 2 + (ly / b) ** 2 - 1.0
    gx = 2.0 * lx / (a * a)
    gy = 2.0 * ly / (b * b)
    gnorm = np.hypot(gx, gy)
    return np.where(gnorm > 1e-9, np.abs(f) / gnorm, min(a, b))


def robust_halir_flusser_ellipse_fit(
    pts: np.ndarray, ransac_iters: int = 180, inlier_thresh: float = 2.5, seed: int = 123
) -> Tuple[float, float, float, float, float] | None:
    """RANSAC Halir-Flusser Seed + Sampson Geometric Tukey Biweight IRLS."""
    rng = np.random.default_rng(seed)
    n = len(pts)
    best_model = halir_flusser_ellipse_fit(pts)
    best_count = 0
    best_mean = float("inf")

    for _ in range(ransac_iters):
        idx = rng.choice(n, size=5, replace=False)
        cand = halir_flusser_ellipse_fit(pts[idx])
        if cand is None:
            continue
        res = sampson_ellipse_residuals(pts, cand)
        mask = res <= inlier_thresh
        cnt = int(mask.sum())
        if cnt < 5:
            continue
        m_res = float(res[mask].mean())
        if cnt > best_count or (cnt == best_count and m_res < best_mean):
            best_count = cnt
            best_mean = m_res
            best_model = cand

    if best_model is None:
        return None

    model = best_model
    for _ in range(15):
        res = sampson_ellipse_residuals(pts, model)
        inlier_sub = res[res <= max(inlier_thresh * 1.5, float(np.median(res)) * 2.0)]
        scale = robust_mad_scale(inlier_sub if len(inlier_sub) >= 5 else res, floor=0.08)
        w = tukey_weights(res, scale)
        nxt = halir_flusser_ellipse_fit(pts, w)
        if nxt is None:
            break
        if abs(nxt[0] - model[0]) + abs(nxt[1] - model[1]) + abs(nxt[2] - model[2]) < 1e-4:
            model = nxt
            break
        model = nxt
    return model


def orthogonal_tls_tukey_line_fit(
    pts: np.ndarray, max_iters: int = 25
) -> Tuple[float, float, float, float, np.ndarray, np.ndarray]:
    """Weighted Orthogonal PCA/TLS Line Fit with Tukey Biweight IRLS + True Inlier Segment Span."""
    w = np.ones(len(pts), dtype=np.float64)
    vx, vy, x0, y0 = 1.0, 0.0, float(pts[:, 0].mean()), float(pts[:, 1].mean())
    for _ in range(max_iters):
        w_sum = float(w.sum())
        if w_sum <= 1e-12:
            break
        wn = w / w_sum
        x0 = float(np.sum(wn * pts[:, 0]))
        y0 = float(np.sum(wn * pts[:, 1]))
        dx = pts[:, 0] - x0
        dy = pts[:, 1] - y0
        cxx = float(np.sum(wn * dx * dx))
        cyy = float(np.sum(wn * dy * dy))
        cxy = float(np.sum(wn * dx * dy))
        theta = 0.5 * math.atan2(2.0 * cxy, cxx - cyy)
        nvx, nvy = math.cos(theta), math.sin(theta)
        res = -nvy * dx + nvx * dy
        scale = robust_mad_scale(res, floor=0.04)
        nw = tukey_weights(res, scale)
        if abs(abs(nvx * vx + nvy * vy) - 1.0) < 1e-9 and np.max(np.abs(nw - w)) < 1e-5:
            vx, vy, w = nvx, nvy, nw
            break
        vx, vy, w = nvx, nvy, nw

    inliers = pts[w > 0.1] if np.sum(w > 0.1) >= 2 else pts
    t = (inliers[:, 0] - x0) * vx + (inliers[:, 1] - y0) * vy
    t_min, t_max = float(t.min()), float(t.max())
    p_start = np.array([x0 + t_min * vx, y0 + t_min * vy])
    p_end = np.array([x0 + t_max * vx, y0 + t_max * vy])
    return vx, vy, x0, y0, p_start, p_end


# ==============================================================================
# 3. Synthetic Industrial Degradation Scenarios & Evaluation
# ==============================================================================

def run_benchmarks(out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    rng = np.random.default_rng(20261210)

    # ------------------------------------------------------------------
    # S1: Partial Circular Arc (75 deg machined fillet, R=85.0 px, noise + 8% burr outliers)
    # ------------------------------------------------------------------
    gt_c1 = (160.0, 150.0, 85.0)
    kasa_r_errs, ransac_kasa_r_errs, taubin_tukey_r_errs = [], [], []
    kasa_c_errs, taubin_tukey_c_errs = [], []
    sample_s1 = None

    for trial in range(50):
        angles = np.linspace(math.radians(20.0), math.radians(95.0), 72)
        radial_noise = rng.normal(0.0, 0.75, size=len(angles))
        burr_idx = rng.choice(len(angles), size=6, replace=False)
        radial_noise[burr_idx] += rng.uniform(5.5, 9.5, size=6)
        r_pts = gt_c1[2] + radial_noise
        pts = np.column_stack([gt_c1[0] + r_pts * np.cos(angles), gt_c1[1] + r_pts * np.sin(angles)])

        kc = legacy_kasa_circle_fit(pts)
        rkc = legacy_ransac_kasa_circle_fit(pts, iterations=200, threshold=2.2, seed=trial + 10)
        ttc = taubin_geotukey_circle_fit(pts)

        kasa_r_errs.append(abs(kc[2] - gt_c1[2]))
        ransac_kasa_r_errs.append(abs(rkc[2] - gt_c1[2]))
        taubin_tukey_r_errs.append(abs(ttc[2] - gt_c1[2]))
        kasa_c_errs.append(math.hypot(kc[0] - gt_c1[0], kc[1] - gt_c1[1]))
        taubin_tukey_c_errs.append(math.hypot(ttc[0] - gt_c1[0], ttc[1] - gt_c1[1]))
        if trial == 0:
            sample_s1 = (pts, kc, rkc, ttc)

    # ------------------------------------------------------------------
    # S2: Uneven Illumination + Optical Blur Workpiece Disk (640x480)
    # 4x Bicubic Fixed Threshold=127 vs 1x Devernay Subpixel + Taubin-GeoTukey
    # ------------------------------------------------------------------
    W2, H2 = 640, 480
    gt_c2 = (318.35, 241.65, 108.40)
    ss = 8
    yy_hr, xx_hr = np.mgrid[0 : H2 * ss, 0 : W2 * ss]
    xx_sub = (xx_hr + 0.5) / ss - 0.5
    yy_sub = (yy_hr + 0.5) / ss - 0.5
    mask_hr = ((xx_sub - gt_c2[0]) ** 2 + (yy_sub - gt_c2[1]) ** 2 <= gt_c2[2] ** 2).astype(np.float32)
    aa_disk = cv2.resize(mask_hr, (W2, H2), interpolation=cv2.INTER_AREA)

    yy, xx = np.mgrid[0:H2, 0:W2].astype(np.float32)
    illum = 0.45 + 0.78 * (xx / W2) + 0.15 * (yy / H2)
    scene_clean = (42.0 + 138.0 * aa_disk) * illum
    scene_blur = cv2.GaussianBlur(scene_clean, (0, 0), sigmaX=1.6)
    scene_s2 = np.clip(scene_blur + rng.normal(0.0, 2.2, size=(H2, W2)), 0, 255).astype(np.uint8)

    t0 = time.perf_counter()
    for _ in range(15):
        pts_leg_s2 = legacy_extract_contour_points(scene_s2, threshold=127.0, min_area=100, upscale=4)
        c_leg_s2 = legacy_kasa_circle_fit(pts_leg_s2)
    t_leg_s2 = (time.perf_counter() - t0) * 1000.0 / 15.0

    t0 = time.perf_counter()
    for _ in range(15):
        pts_dev_s2 = devernay_subpixel_edges(scene_s2, sigma=1.4, low_thresh=28.0, high_thresh=65.0)
        c_dev_s2 = taubin_geotukey_circle_fit(pts_dev_s2)
    t_dev_s2 = (time.perf_counter() - t0) * 1000.0 / 15.0

    err_c_leg_s2 = math.hypot(c_leg_s2[0] - gt_c2[0], c_leg_s2[1] - gt_c2[1])
    err_r_leg_s2 = abs(c_leg_s2[2] - gt_c2[2])
    err_c_dev_s2 = math.hypot(c_dev_s2[0] - gt_c2[0], c_dev_s2[1] - gt_c2[1])
    err_r_dev_s2 = abs(c_dev_s2[2] - gt_c2[2])

    # ------------------------------------------------------------------
    # S3: Tilted Ellipse with Specular Glare Tail & Partial Occlusion
    # ------------------------------------------------------------------
    gt_e3 = (180.0, 150.0, 170.0, 92.0, 32.5)
    rad_e = math.radians(gt_e3[4])
    ca_e, sa_e = math.cos(rad_e), math.sin(rad_e)
    t_ang = np.linspace(math.radians(25.0), math.radians(315.0), 160)
    ex_local = (gt_e3[2] * 0.5) * np.cos(t_ang) + rng.normal(0.0, 0.45, size=len(t_ang))
    ey_local = (gt_e3[3] * 0.5) * np.sin(t_ang) + rng.normal(0.0, 0.45, size=len(t_ang))
    e_inliers = np.column_stack([
        gt_e3[0] + ex_local * ca_e - ey_local * sa_e,
        gt_e3[1] + ex_local * sa_e + ey_local * ca_e,
    ])
    spur_t = np.linspace(0.0, 1.0, 36)
    e_outliers = np.column_stack([
        245.0 + 42.0 * spur_t + rng.normal(0.0, 1.2, size=36),
        195.0 + 24.0 * np.sin(spur_t * 3.0) + rng.normal(0.0, 1.2, size=36),
    ])
    pts_s3 = np.vstack([e_inliers, e_outliers])

    cv_rect = cv2.fitEllipse(pts_s3.astype(np.float32))
    cv_cx, cv_cy = cv_rect[0]
    cv_maj, cv_min = max(cv_rect[1]), min(cv_rect[1])
    cv_ang = (cv_rect[2] if cv_rect[1][0] >= cv_rect[1][1] else cv_rect[2] + 90.0) % 180.0

    hf_model = robust_halir_flusser_ellipse_fit(pts_s3, ransac_iters=180, inlier_thresh=2.5, seed=77)
    assert hf_model is not None

    err_c_cv_s3 = math.hypot(cv_cx - gt_e3[0], cv_cy - gt_e3[1])
    err_ax_cv_s3 = abs(cv_maj - gt_e3[2]) + abs(cv_min - gt_e3[3])
    err_c_hf_s3 = math.hypot(hf_model[0] - gt_e3[0], hf_model[1] - gt_e3[1])
    err_ax_hf_s3 = abs(hf_model[2] - gt_e3[2]) + abs(hf_model[3] - gt_e3[3])

    # ------------------------------------------------------------------
    # S4: Machined Step Edge Line with Local Burr / Weld Spatter Outliers
    # ------------------------------------------------------------------
    gt_angle_s4 = -21.5
    rad_l = math.radians(gt_angle_s4)
    dir_l = np.array([math.cos(rad_l), math.sin(rad_l)])
    nrm_l = np.array([-dir_l[1], dir_l[0]])
    p0_l = np.array([180.0, 140.0])
    s_vals = np.linspace(-130.0, 130.0, 140)
    offsets = rng.normal(0.0, 0.25, size=len(s_vals))
    offsets[88:112] += 14.0 + 4.0 * np.sin(np.linspace(0, math.pi, 24))
    pts_s4 = p0_l[None, :] + s_vals[:, None] * dir_l[None, :] + offsets[:, None] * nrm_l[None, :]

    vx_l2, vy_l2, x0_l2, y0_l2 = cv2.fitLine(pts_s4.astype(np.float32), cv2.DIST_L2, 0, 0.01, 0.01).flatten()
    ang_l2 = math.degrees(math.atan2(float(vy_l2), float(vx_l2)))
    err_ang_l2 = abs(((ang_l2 - gt_angle_s4 + 90.0) % 180.0) - 90.0)
    err_off_l2 = abs(-dir_l[1] * (float(x0_l2) - p0_l[0]) + dir_l[0] * (float(y0_l2) - p0_l[1]))

    vx_tk, vy_tk, x0_tk, y0_tk, seg_s, seg_e = orthogonal_tls_tukey_line_fit(pts_s4)
    ang_tk = math.degrees(math.atan2(vy_tk, vx_tk))
    err_ang_tk = abs(((ang_tk - gt_angle_s4 + 90.0) % 180.0) - 90.0)
    err_off_tk = abs(-dir_l[1] * (x0_tk - p0_l[0]) + dir_l[0] * (y0_tk - p0_l[1]))
    seg_len_tk = float(np.hypot(seg_e[0] - seg_s[0], seg_e[1] - seg_s[1]))

    print("=== ClearVision GeometricFittingOperator Benchmark Summary ===")
    print(
        f"[S1 75-deg Partial Arc + Burr (50 trials, GT R=85.0)] "
        f"Legacy Kasa: dR={np.mean(kasa_r_errs):.2f}px, dCenter={np.mean(kasa_c_errs):.2f}px | "
        f"Legacy RANSAC+Kasa: dR={np.mean(ransac_kasa_r_errs):.2f}px | "
        f"Taubin+GeoTukey: dR={np.mean(taubin_tukey_r_errs):.3f}px, dCenter={np.mean(taubin_tukey_c_errs):.3f}px"
    )
    print(
        f"[S2 640x480 Uneven Lighting Disk (GT R=108.40)] "
        f"Legacy 4xBicubic+Thresh127+Kasa: dCenter={err_c_leg_s2:.2f}px, dR={err_r_leg_s2:.2f}px, pts={len(pts_leg_s2)}, time={t_leg_s2:.2f}ms | "
        f"1x Devernay+TaubinGeoTukey: dCenter={err_c_dev_s2:.3f}px, dR={err_r_dev_s2:.3f}px, pts={len(pts_dev_s2)}, time={t_dev_s2:.2f}ms"
    )
    print(
        f"[S3 Occluded Ellipse + Specular Spur] "
        f"Legacy Cv2.FitEllipse: dCenter={err_c_cv_s3:.2f}px, dAxes={err_ax_cv_s3:.2f}px | "
        f"Halir-Flusser+SampsonTukey: dCenter={err_c_hf_s3:.3f}px, dAxes={err_ax_hf_s3:.3f}px"
    )
    print(
        f"[S4 Machined Edge + Weld Spatter] "
        f"Legacy FitLine L2: dAngle={err_ang_l2:.3f}deg, dOffset={err_off_l2:.2f}px | "
        f"Orthogonal TLS+GeoTukey: dAngle={err_ang_tk:.4f}deg, dOffset={err_off_tk:.3f}px, Span={seg_len_tk:.2f}px (GT 260.0px)"
    )

    # ------------------------------------------------------------------
    # Plot 2x2 Comparison Figure
    # ------------------------------------------------------------------
    fig, axes = plt.subplots(2, 2, figsize=(13.5, 10.2), dpi=140)
    fig.suptitle(
        "ClearVision GeometricFittingOperator: Legacy vs Industrial Geometric IRLS & Devernay Subpixel",
        fontsize=13.5,
        fontweight="bold",
        y=0.98,
    )

    # Panel A: S1 Partial Arc Circle Fit
    ax = axes[0, 0]
    pts1, kc1, rkc1, ttc1 = sample_s1
    th_full = np.linspace(0, 2 * math.pi, 240)
    ax.plot(gt_c1[0] + gt_c1[2] * np.cos(th_full), gt_c1[1] + gt_c1[2] * np.sin(th_full), "k--", lw=1.4, label="Ground Truth (R=85.0)")
    ax.plot(kc1[0] + kc1[2] * np.cos(th_full), kc1[1] + kc1[2] * np.sin(th_full), "r-", lw=1.6, label=f"Legacy Kasa (mean dR={np.mean(kasa_r_errs):.1f}px)")
    ax.plot(rkc1[0] + rkc1[2] * np.cos(th_full), rkc1[1] + rkc1[2] * np.sin(th_full), color="#ff8c00", ls="-.", lw=1.5, label=f"RANSAC+Kasa (mean dR={np.mean(ransac_kasa_r_errs):.1f}px)")
    ax.plot(ttc1[0] + ttc1[2] * np.cos(th_full), ttc1[1] + ttc1[2] * np.sin(th_full), color="#00a65a", lw=2.1, label=f"Taubin+GeoTukey (mean dR={np.mean(taubin_tukey_r_errs):.2f}px)")
    ax.scatter(pts1[:, 0], pts1[:, 1], s=18, c="#1f77b4", zorder=5, label="75-deg Arc + Burr Outliers")
    ax.set_aspect("equal", adjustable="box")
    ax.set_xlim(55, 265)
    ax.set_ylim(45, 255)
    ax.set_title("S1: 75-deg Partial Arc + Burr (Small-Arc Curvature Bias)", fontsize=11, fontweight="bold")
    ax.legend(loc="lower left", fontsize=8.3)
    ax.grid(True, alpha=0.25)

    # Panel B: S2 Uneven Illumination Disk
    ax = axes[0, 1]
    ax.imshow(scene_s2, cmap="gray", vmin=0, vmax=255)
    ax.plot(gt_c2[0] + gt_c2[2] * np.cos(th_full), gt_c2[1] + gt_c2[2] * np.sin(th_full), "y--", lw=1.4, label="Ground Truth")
    ax.plot(
        c_leg_s2[0] + c_leg_s2[2] * np.cos(th_full),
        c_leg_s2[1] + c_leg_s2[2] * np.sin(th_full),
        "r-",
        lw=1.7,
        label=f"Legacy 4xThresh127 (dC={err_c_leg_s2:.1f}px, {t_leg_s2:.1f}ms)",
    )
    ax.plot(
        c_dev_s2[0] + c_dev_s2[2] * np.cos(th_full),
        c_dev_s2[1] + c_dev_s2[2] * np.sin(th_full),
        color="#00ff88",
        lw=2.0,
        label=f"1x Devernay+GeoTukey (dC={err_c_dev_s2:.2f}px, {t_dev_s2:.1f}ms)",
    )
    ax.set_xlim(140, 500)
    ax.set_ylim(400, 80)
    ax.set_title("S2: 640x480 Uneven Illumination Disk (Isophote Drift vs Devernay)", fontsize=11, fontweight="bold")
    ax.legend(loc="lower left", fontsize=8.3)

    # Panel C: S3 Occluded Ellipse + Specular Spur
    ax = axes[1, 0]
    def ellipse_curve(cx: float, cy: float, maj: float, minr: float, ang_d: float) -> Tuple[np.ndarray, np.ndarray]:
        tt = np.linspace(0, 2 * math.pi, 240)
        rr = math.radians(ang_d)
        lx = 0.5 * maj * np.cos(tt)
        ly = 0.5 * minr * np.sin(tt)
        return cx + lx * math.cos(rr) - ly * math.sin(rr), cy + lx * math.sin(rr) + ly * math.cos(rr)

    gx_e, gy_e = ellipse_curve(*gt_e3)
    lx_e, ly_e = ellipse_curve(cv_cx, cv_cy, cv_maj, cv_min, cv_ang)
    hx_e, hy_e = ellipse_curve(*hf_model)
    ax.plot(gx_e, gy_e, "k--", lw=1.4, label="Ground Truth Ellipse")
    ax.plot(lx_e, ly_e, "r-", lw=1.7, label=f"Legacy FitEllipse (dC={err_c_cv_s3:.1f}px, dAx={err_ax_cv_s3:.1f}px)")
    ax.plot(hx_e, hy_e, color="#00a65a", lw=2.1, label=f"Halir-Flusser+SampsonTukey (dC={err_c_hf_s3:.2f}px, dAx={err_ax_hf_s3:.2f}px)")
    ax.scatter(e_inliers[:, 0], e_inliers[:, 1], s=12, c="#1f77b4", label="Occluded Arc Inliers")
    ax.scatter(e_outliers[:, 0], e_outliers[:, 1], s=16, c="#d62728", marker="x", label="Specular Spur Outliers")
    ax.set_aspect("equal", adjustable="box")
    ax.set_title("S3: Partial Ellipse + Specular Clutter (Direct Conic + Sampson IRLS)", fontsize=11, fontweight="bold")
    ax.legend(loc="upper left", fontsize=8.2)
    ax.grid(True, alpha=0.25)

    # Panel D: S4 Line Fit with Weld Spatter + Segment Projection
    ax = axes[1, 1]
    gt_p1 = p0_l - 130.0 * dir_l
    gt_p2 = p0_l + 130.0 * dir_l
    ax.plot([gt_p1[0], gt_p2[0]], [gt_p1[1], gt_p2[1]], "k--", lw=1.5, label="Ground Truth Edge (260px)")
    l2_p1 = np.array([float(x0_l2) - 145.0 * float(vx_l2), float(y0_l2) - 145.0 * float(vy_l2)])
    l2_p2 = np.array([float(x0_l2) + 145.0 * float(vx_l2), float(y0_l2) + 145.0 * float(vy_l2)])
    ax.plot([l2_p1[0], l2_p2[0]], [l2_p1[1], l2_p2[1]], "r-", lw=1.7, label=f"Legacy FitLine L2 (dAng={err_ang_l2:.2f} deg, dOff={err_off_l2:.2f}px)")
    ax.plot([seg_s[0], seg_e[0]], [seg_s[1], seg_e[1]], color="#00a65a", lw=2.4, label=f"TLS+GeoTukey Span (dAng={err_ang_tk:.3f} deg, dOff={err_off_tk:.2f}px)")
    ax.scatter(pts_s4[:, 0], pts_s4[:, 1], s=14, c="#1f77b4", alpha=0.85, label="Edge Samples + Weld Spatter")
    ax.scatter([seg_s[0], seg_e[0]], [seg_s[1], seg_e[1]], s=55, c="#00a65a", marker="D", zorder=6, label="Projected Inlier Endpoints")
    ax.set_aspect("equal", adjustable="box")
    ax.set_title("S4: Machined Edge + Spatter (Orthogonal TLS Tukey + True Span)", fontsize=11, fontweight="bold")
    ax.legend(loc="lower left", fontsize=8.2)
    ax.grid(True, alpha=0.25)

    plt.tight_layout(rect=[0, 0, 1, 0.96])
    fig_path = out_dir / "comparison_results.png"
    plt.savefig(fig_path)
    plt.close(fig)
    print(f"Saved comparison figure to: {fig_path}")


if __name__ == "__main__":
    out = Path(__file__).resolve().parent
    run_benchmarks(out)
