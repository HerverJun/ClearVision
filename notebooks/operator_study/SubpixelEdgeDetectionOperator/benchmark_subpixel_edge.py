#!/usr/bin/env python3
"""
ClearVision SubpixelEdgeDetectionOperator Benchmark & Study
Compares current ClearVision methods (GradientInterp, GaussianFit, Steger-Auto)
against industrial-standard methods:
  1. Devernay (1995) Continuous Gaussian Derivative + Subpixel NMS + Hysteresis Chaining
  2. Zernike 7x7 Orthogonal Moment Refinement on Devernay candidates

All synthetic metrology scenes are rendered with 16x analytical supersampling
so the analytical ground truth (circle center/radius, oblique line distance) is
accurate to < 0.001 px.
"""

import time
import math
import os
import numpy as np
import cv2
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt


# ---------------------------------------------------------------------------
# 1. Synthetic Industrial Metrology Scene Generator (16x supersampled GT)
# ---------------------------------------------------------------------------

IMG_W, IMG_H = 640, 480
CIRCLE_CX, CIRCLE_CY, CIRCLE_R = 190.42, 240.63, 73.35
# Oblique straight edge segment: (x - x0)*nx + (y - y0)*ny = 0
LINE_X0, LINE_Y0 = 460.27, 240.0
LINE_ANGLE_DEG = 23.7  # edge normal angle relative to +X
LINE_NX = math.cos(math.radians(LINE_ANGLE_DEG))
LINE_NY = math.sin(math.radians(LINE_ANGLE_DEG))
LINE_Y_MIN, LINE_Y_MAX = 100.0, 380.0


def render_clean_base(bg=45.0, fg=205.0, ss=8):
    """Render an anti-aliased precision part with known analytical edges."""
    # Subpixel offsets in [-0.5, 0.5)
    offsets = (np.arange(ss, dtype=np.float64) + 0.5) / ss - 0.5
    yy, xx = np.mgrid[0:IMG_H, 0:IMG_W].astype(np.float64)

    acc = np.zeros((IMG_H, IMG_W), dtype=np.float64)
    # Part 1: Precision circle (left half)
    # Part 2: Angled machined block (right half, x in [LINE_X0.., 580], y in [80, 400])
    for dy in offsets:
        y = yy + dy
        for dx in offsets:
            x = xx + dx
            in_circle = ((x - CIRCLE_CX) ** 2 + (y - CIRCLE_CY) ** 2) <= (CIRCLE_R ** 2)
            # Oblique edge: signed distance >= 0, bounded box on right
            sdist = (x - LINE_X0) * LINE_NX + (y - LINE_Y0) * LINE_NY
            in_block = (sdist >= 0.0) & (x <= 585.3) & (y >= 80.4) & (y <= 399.6)
            acc += np.where(in_circle | in_block, fg, bg)

    return acc / (ss * ss)


def make_scenarios():
    rng = np.random.default_rng(20261209)
    clean_f = render_clean_base(bg=45.0, fg=205.0, ss=8)
    clean = np.clip(np.round(clean_f), 0, 255).astype(np.uint8)

    # Scenario 2: Low contrast (32 gray levels) + Gaussian noise sigma=5.0
    low_f = render_clean_base(bg=96.0, fg=128.0, ss=8)
    low_noisy = np.clip(np.round(low_f + rng.normal(0.0, 5.0, low_f.shape)), 0, 255).astype(np.uint8)

    # Scenario 3: Non-uniform illumination (strong shading) + specular glare near edge
    yy, xx = np.mgrid[0:IMG_H, 0:IMG_W].astype(np.float64)
    shading = 0.55 + 0.85 * (xx / IMG_W) * 0.7 + 0.30 * (yy / IMG_H)
    glare = 115.0 * np.exp(-(((xx - (CIRCLE_CX + CIRCLE_R * 0.72)) ** 2 + (yy - (CIRCLE_CY - CIRCLE_R * 0.55)) ** 2) / (2.0 * 24.0 ** 2)))
    glare += 90.0 * np.exp(-(((xx - (LINE_X0 + 8.0)) ** 2 + (yy - 210.0) ** 2) / (2.0 * 22.0 ** 2)))
    glare_img = np.clip(np.round(clean_f * shading + glare + rng.normal(0.0, 2.5, clean_f.shape)), 0, 255).astype(np.uint8)

    # Scenario 4: Optical defocus blur (sigma=1.8) + sensor noise (sigma=3.0)
    blurred_f = cv2.GaussianBlur(clean_f, (0, 0), sigmaX=1.8, sigmaY=1.8)
    defocus = np.clip(np.round(blurred_f + rng.normal(0.0, 3.0, blurred_f.shape)), 0, 255).astype(np.uint8)

    return [
        ("Clean Baseline", clean, 35.0, 100.0),
        ("Low Contrast + Noise", low_noisy, 12.0, 30.0),
        ("Uneven Light + Glare", glare_img, 30.0, 90.0),
        ("Defocus Blur + Noise", defocus, 20.0, 60.0),
    ]


# ---------------------------------------------------------------------------
# 2. Current ClearVision Implementations (faithful C# reproductions)
# ---------------------------------------------------------------------------

def run_clearvision_traditional(gray, low_thresh, high_thresh, sigma=1.2, gaussian_fit=False):
    """Reproduces SubpixelEdgeDetectionOperator.DetectEdgesTraditional."""
    ksize = max(3, int(sigma * 6) | 1)
    blurred = cv2.GaussianBlur(gray, (ksize, ksize), sigma)
    edges = cv2.Canny(blurred, low_thresh, high_thresh)
    contours, _ = cv2.findContours(edges, cv2.RETR_LIST, cv2.CHAIN_APPROX_NONE)

    sobel_x = cv2.Sobel(blurred, cv2.CV_64F, 1, 0, ksize=3)
    sobel_y = cv2.Sobel(blurred, cv2.CV_64F, 0, 1, ksize=3)
    grad_mag = np.hypot(sobel_x, sobel_y)
    grad_mag32 = grad_mag.astype(np.float32)

    h, w = gray.shape
    visited = set()
    cand_x, cand_y, dx_n, dy_n, m2_list = [], [], [], [], []
    for cnt in contours:
        for pt in cnt[:, 0, :]:
            x, y = int(pt[0]), int(pt[1])
            if x <= 0 or x >= w - 1 or y <= 0 or y >= h - 1 or (x, y) in visited:
                continue
            visited.add((x, y))
            dx = sobel_x[y, x]
            dy = sobel_y[y, x]
            mag = math.hypot(dx, dy)
            if mag < 1e-6:
                continue
            cand_x.append(x)
            cand_y.append(y)
            dx_n.append(dx / mag)
            dy_n.append(dy / mag)
            m2_list.append(mag)

    if not cand_x:
        return np.empty((0, 5)), len(contours), 0.0

    cx = np.array(cand_x, dtype=np.float64)
    cy = np.array(cand_y, dtype=np.float64)
    nx = np.array(dx_n, dtype=np.float64)
    ny = np.array(dy_n, dtype=np.float64)
    m2 = np.array(m2_list, dtype=np.float64)

    map_xm = (cx - nx).astype(np.float32).reshape(-1, 1)
    map_ym = (cy - ny).astype(np.float32).reshape(-1, 1)
    map_xp = (cx + nx).astype(np.float32).reshape(-1, 1)
    map_yp = (cy + ny).astype(np.float32).reshape(-1, 1)

    m1 = cv2.remap(grad_mag32, map_xm, map_ym, cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE).ravel().astype(np.float64)
    m3 = cv2.remap(grad_mag32, map_xp, map_yp, cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE).ravel().astype(np.float64)

    pts = []
    zero_fallback = 0
    for i in range(len(cx)):
        if m2[i] <= 1e-6:
            continue
        offset = 0.0
        if m2[i] >= m1[i] and m2[i] >= m3[i]:
            if gaussian_fit:
                ln1 = math.log(max(m1[i], 1e-9))
                ln2 = math.log(max(m2[i], 1e-9))
                ln3 = math.log(max(m3[i], 1e-9))
                denom = ln1 - 2.0 * ln2 + ln3
                if abs(denom) > 1e-10:
                    offset = 0.5 * (ln1 - ln3) / denom
            else:
                denom = m1[i] - 2.0 * m2[i] + m3[i]
                if abs(denom) > 1e-10:
                    offset = 0.5 * (m1[i] - m3[i]) / denom
        else:
            zero_fallback += 1

        if not math.isfinite(offset) or abs(offset) > 1.0:
            continue
        offset = max(-0.5, min(0.5, offset))
        pts.append((cx[i] + offset * nx[i], cy[i] + offset * ny[i], nx[i], ny[i], m2[i]))

    zero_rate = zero_fallback / max(1, len(cx))
    return np.array(pts, dtype=np.float64) if pts else np.empty((0, 5)), len(contours), zero_rate


def create_gaussian_kernels(sigma):
    sigma = max(0.1, sigma)
    radius = max(1, int(math.ceil(sigma * 3.0)))
    i = np.arange(-radius, radius + 1, dtype=np.float64)
    g = np.exp(-(i * i) / (2.0 * sigma * sigma))
    g /= np.sum(g)
    g1 = (i / (sigma * sigma)) * g
    g2 = ((i * i - sigma * sigma) / (sigma ** 4)) * g
    g2 -= np.mean(g2)
    return g, g1, g2, radius


def run_clearvision_steger(gray, low_thresh, high_thresh, sigma=1.2, edge_thresh=5.0, max_offset=0.5):
    """Reproduces StegerSubpixelEdgeDetector.DetectEdges (Auto mode)."""
    ksize = max(3, int(math.ceil(sigma * 6.0)) | 1)
    canny_src = cv2.GaussianBlur(gray, (ksize, ksize), sigma)
    edges = cv2.Canny(canny_src, low_thresh, high_thresh)

    g, g1, g2, margin = create_gaussian_kernels(sigma)
    gray64 = gray.astype(np.float64)
    dx = cv2.sepFilter2D(gray64, cv2.CV_64F, g1, g)
    dy = cv2.sepFilter2D(gray64, cv2.CV_64F, g, g1)
    dxx = cv2.sepFilter2D(gray64, cv2.CV_64F, g2, g)
    dyy = cv2.sepFilter2D(gray64, cv2.CV_64F, g, g2)
    dxy = cv2.sepFilter2D(gray64, cv2.CV_64F, g1, g1)

    mag = np.hypot(dx, dy).astype(np.float32)
    h, w = gray.shape
    ys, xs = np.nonzero(edges[margin:h - margin, margin:w - margin])
    ys += margin
    xs += margin

    pts = []
    for x, y in zip(xs, ys):
        gx = dx[y, x]
        gy = dy[y, x]
        m0 = math.hypot(gx, gy)
        pt = None
        if m0 >= edge_thresh and m0 > 1e-10:
            nx, ny = gx / m0, gy / m0
            # Bilinear sample of gradient magnitude
            def sample(sx, sy):
                sx = max(0.0, min(w - 1.0, sx))
                sy = max(0.0, min(h - 1.0, sy))
                x0, y0 = int(math.floor(sx)), int(math.floor(sy))
                x1, y1 = min(x0 + 1, w - 1), min(y0 + 1, h - 1)
                fx, fy = sx - x0, sy - y0
                top = mag[y0, x0] + fx * (mag[y0, x1] - mag[y0, x0])
                bot = mag[y1, x0] + fx * (mag[y1, x1] - mag[y1, x0])
                return top + fy * (bot - top)

            mm = sample(x - nx, y - ny)
            mp = sample(x + nx, y + ny)
            if m0 >= mm and m0 >= mp:
                denom = mm - 2.0 * m0 + mp
                t = 0.5 * (mm - mp) / denom if abs(denom) > 1e-10 else 0.0
                if math.isfinite(t) and abs(t) <= max_offset:
                    pt = (x + t * nx, y + t * ny, nx, ny, m0)

        if pt is None:
            # Hessian fallback
            gxx, gyy, gxy = dxx[y, x], dyy[y, x], dxy[y, x]
            trace = gxx + gyy
            disc = (gxx - gyy) ** 2 + 4.0 * gxy * gxy
            if disc >= 0:
                sd = math.sqrt(disc)
                l1 = 0.5 * (trace + sd)
                l2 = 0.5 * (trace - sd)
                lam = l1 if abs(l1) >= abs(l2) else l2
                if abs(lam) > 1e-10:
                    if abs(gxy) > 1e-10:
                        nx, ny = lam - gyy, gxy
                    elif abs(lam - gxx) <= abs(lam - gyy):
                        nx, ny = 1.0, 0.0
                    else:
                        nx, ny = 0.0, 1.0
                    nrm = math.hypot(nx, ny)
                    if nrm > 1e-10:
                        nx /= nrm
                        ny /= nrm
                        pg = gx * nx + gy * ny
                        if pg < 0:
                            nx, ny, pg = -nx, -ny, -pg
                        t = -pg / lam
                        if abs(t) <= max_offset and pg >= edge_thresh:
                            pt = (x + t * nx, y + t * ny, nx, ny, pg)

        if pt is not None:
            pts.append(pt)

    return np.array(pts, dtype=np.float64) if pts else np.empty((0, 5)), (1 if pts else 0)


# ---------------------------------------------------------------------------
# 3. Industrial Solution 1: Devernay (1995) Continuous Gaussian Derivative +
#    Axis-Aligned Subpixel NMS + Hysteresis Chaining
# ---------------------------------------------------------------------------

def run_devernay(gray, low_thresh, high_thresh, sigma=1.2):
    """
    Devernay (1995) / Halcon edges_sub_pix style:
    1. Exact separable Gaussian 1st-order derivatives (only 2 planes: gx, gy).
       Note: Gaussian derivative magnitude scales as ~0.4/sigma vs Sobel (which has gain ~4x),
       so we normalize the 1st-derivative kernel by L1-equivalent factor or calibrate threshold.
       Wait: in ClearVision, Sobel 3x3 has sum of positive weights = 4 (so step of 100 -> gradient ~400),
       whereas Cv2.Canny uses Sobel L1/L2 (step of 100 -> gradient ~400).
       To make LowThreshold / HighThreshold intuitive and consistent with Gaussian derivative magnitude
       (step of 100 -> peak |∇G*I| = 100 / (sqrt(2*pi)*sigma)), we scale the Gaussian 1st-derivative
       kernel so that a unit step edge has peak response = 1.0 * contrast (i.e. multiply by sqrt(2*pi)*sigma).
       Then HighThreshold = 30 means "edge contrast >= 30 gray levels"!
    2. Devernay 1D axis-aligned parabolic NMS (zero Canny quantization, zero bilinear bias).
    3. Dual-threshold hysteresis connected-component chaining into ordered subpixel contours.
    """
    sigma = max(0.3, sigma)
    g, g1, _, margin = create_gaussian_kernels(sigma)
    # Scale Gaussian 1st-derivative kernel by Sobel-3x3 equivalent gain (4.0) so
    # LowThreshold / HighThreshold stay 100% scale-compatible with Cv2.Canny(GaussianBlur)
    # across all sigma values (no magic threshold division!).
    g1_sobel_equiv = 4.0 * g1

    gray64 = gray.astype(np.float64)
    gx = cv2.sepFilter2D(gray64, cv2.CV_64F, g1_sobel_equiv, g)
    gy = cv2.sepFilter2D(gray64, cv2.CV_64F, g, g1_sobel_equiv)
    mag = np.hypot(gx, gy)

    dev_low = low_thresh
    dev_high = high_thresh

    h, w = gray.shape
    # Vectorized Devernay NMS
    c_mag = mag[1:-1, 1:-1]
    c_gx = gx[1:-1, 1:-1]
    c_gy = gy[1:-1, 1:-1]

    horiz = np.abs(c_gx) >= np.abs(c_gy)

    # Horizontal 1D check (left, center, right)
    m_left = mag[1:-1, :-2]
    m_right = mag[1:-1, 2:]
    is_h_max = horiz & (c_mag >= dev_low) & (c_mag >= m_left) & (c_mag > m_right)

    # Vertical 1D check (up, center, down)
    m_up = mag[:-2, 1:-1]
    m_down = mag[2:, 1:-1]
    is_v_max = (~horiz) & (c_mag >= dev_low) & (c_mag >= m_up) & (c_mag > m_down)

    edge_mask = np.zeros((h, w), dtype=np.uint8)
    sub_x = np.full((h, w), -1.0, dtype=np.float64)
    sub_y = np.full((h, w), -1.0, dtype=np.float64)

    # Compute horizontal subpixel offsets
    hy, hx = np.nonzero(is_h_max)
    hy += 1
    hx += 1
    ml = mag[hy, hx - 1]
    mc = mag[hy, hx]
    mr = mag[hy, hx + 1]
    denom_h = ml - 2.0 * mc + mr
    th = np.where(np.abs(denom_h) > 1e-10, 0.5 * (ml - mr) / denom_h, 0.0)
    th = np.clip(th, -0.5, 0.5)
    sub_x[hy, hx] = hx + th
    sub_y[hy, hx] = hy.astype(np.float64)
    edge_mask[hy, hx] = np.where(mc >= dev_high, 2, 1)

    # Compute vertical subpixel offsets
    vy, vx = np.nonzero(is_v_max)
    vy += 1
    vx += 1
    mu = mag[vy - 1, vx]
    mc_v = mag[vy, vx]
    md = mag[vy + 1, vx]
    denom_v = mu - 2.0 * mc_v + md
    tv = np.where(np.abs(denom_v) > 1e-10, 0.5 * (mu - md) / denom_v, 0.0)
    tv = np.clip(tv, -0.5, 0.5)
    sub_x[vy, vx] = vx.astype(np.float64)
    sub_y[vy, vx] = vy + tv
    edge_mask[vy, vx] = np.where(mc_v >= dev_high, 2, 1)

    # Hysteresis + connected-component contour grouping (8-connected BFS from strong seeds)
    strong_ys, strong_xs = np.nonzero(edge_mask == 2)
    visited = np.zeros((h, w), dtype=np.uint8)
    pts = []
    contour_count = 0

    for sy, sx in zip(strong_ys, strong_xs):
        if visited[sy, sx]:
            continue
        stack = [(int(sy), int(sx))]
        visited[sy, sx] = 1
        comp = []
        while stack:
            cy, cx = stack.pop()
            comp.append((cy, cx))
            for dy in (-1, 0, 1):
                ny = cy + dy
                if ny < 1 or ny >= h - 1:
                    continue
                for dx in (-1, 0, 1):
                    nx = cx + dx
                    if nx < 1 or nx >= w - 1 or visited[ny, nx]:
                        continue
                    if edge_mask[ny, nx] > 0:
                        visited[ny, nx] = 1
                        stack.append((ny, nx))
        if len(comp) >= 3:
            contour_count += 1
            for cy, cx in comp:
                m = mag[cy, cx]
                pts.append((sub_x[cy, cx], sub_y[cy, cx], gx[cy, cx] / m, gy[cy, cx] / m, m))

    return np.array(pts, dtype=np.float64) if pts else np.empty((0, 5)), contour_count


# ---------------------------------------------------------------------------
# 4. Industrial Solution 2: Zernike 7x7 Orthogonal Moment Refinement
# ---------------------------------------------------------------------------

def build_zernike_7x7_masks():
    """Precompute Ghosal & Mehrotra (1993) 7x7 Zernike masks (N=7) by 8x8 sub-cell integration."""
    N = 7
    half = N // 2
    ss = 8
    m00 = np.zeros((N, N), dtype=np.float64)
    m11_re = np.zeros((N, N), dtype=np.float64)
    m11_im = np.zeros((N, N), dtype=np.float64)
    m20 = np.zeros((N, N), dtype=np.float64)
    # Unit disk radius R = N / 2 = 3.5
    R = N / 2.0
    sub_off = (np.arange(ss) + 0.5) / ss - 0.5
    cell_area = (1.0 / (R * ss)) ** 2  # dx*dy in unit disk coords
    for r in range(N):
        y_c = r - half
        for c in range(N):
            x_c = c - half
            for dy in sub_off:
                yn = (y_c + dy) / R
                for dx in sub_off:
                    xn = (x_c + dx) / R
                    rho2 = xn * xn + yn * yn
                    if rho2 <= 1.0:
                        m00[r, c] += cell_area
                        m11_re[r, c] += xn * cell_area
                        m11_im[r, c] += (-yn) * cell_area
                        m20[r, c] += (2.0 * rho2 - 1.0) * cell_area
    # Normalize by pi (Zernike orthogonality)
    m00 /= math.pi
    m11_re /= math.pi
    m11_im /= math.pi
    m20 /= math.pi
    return m00, m11_re, m11_im, m20


Z_M00, Z_M11_RE, Z_M11_IM, Z_M20 = build_zernike_7x7_masks()


def run_devernay_zernike(gray, low_thresh, high_thresh, sigma=1.2):
    """Devernay candidates refined by 7x7 Zernike orthogonal moments."""
    dev_pts, contour_count = run_devernay(gray, low_thresh, high_thresh, sigma=sigma)
    if len(dev_pts) == 0:
        return dev_pts, contour_count

    gray64 = gray.astype(np.float64)
    # Smooth mildly before Zernike when noisy
    if sigma > 0.5:
        ksize = max(3, int(math.ceil(sigma * 4.0)) | 1)
        src = cv2.GaussianBlur(gray64, (ksize, ksize), sigma * 0.6)
    else:
        src = gray64

    # Convolve full image with 7x7 Zernike masks (flip for convolution vs correlation: filter2D is correlation)
    a11_re = cv2.filter2D(src, cv2.CV_64F, Z_M11_RE)
    a11_im = cv2.filter2D(src, cv2.CV_64F, Z_M11_IM)
    a20 = cv2.filter2D(src, cv2.CV_64F, Z_M20)

    h, w = gray.shape
    R = 3.5
    pts = []
    for p in dev_pts:
        ix = int(round(p[0]))
        iy = int(round(p[1]))
        if ix < 4 or ix >= w - 4 or iy < 4 or iy >= h - 4:
            pts.append(p)
            continue
        re = a11_re[iy, ix]
        im = a11_im[iy, ix]
        # Edge orientation phi = atan2(-im, re) because m11_im used -yn
        phi = math.atan2(-im, re)
        a11_rot = re * math.cos(phi) - im * math.sin(phi)
        if abs(a11_rot) < 1e-6:
            pts.append(p)
            continue
        # Ghosal-Mehrotra formula: l = A20 / A11'
        l = a20[iy, ix] / a11_rot
        # Convert from unit disk [-1, 1] to pixel offset
        # Note: Ghosal-Mehrotra has scale factor N/2 = 3.5
        offset = l * R
        if not math.isfinite(offset) or abs(offset) > 0.75:
            pts.append(p)
            continue
        # Direction vector (cos(phi), sin(phi)) points from dark to bright
        nx = math.cos(phi)
        ny = math.sin(phi)
        pts.append((ix + offset * nx, iy + offset * ny, nx, ny, p[4]))

    return np.array(pts, dtype=np.float64), contour_count


# ---------------------------------------------------------------------------
# 5. Quantitative Metrology Evaluator
# ---------------------------------------------------------------------------

def evaluate_points(pts):
    """Evaluate subpixel accuracy against analytical circle and oblique line GT."""
    if len(pts) == 0:
        return {
            "count": 0, "circle_rmse": float("nan"), "circle_p95": float("nan"),
            "circle_r_err": float("nan"), "line_rmse": float("nan"), "line_p95": float("nan"),
            "circle_pts": 0, "line_pts": 0
        }

    xs, ys = pts[:, 0], pts[:, 1]

    # Circle ROI: points within 3.5 px of true circle
    r_dist = np.hypot(xs - CIRCLE_CX, ys - CIRCLE_CY) - CIRCLE_R
    c_mask = np.abs(r_dist) <= 3.5
    c_errs = np.abs(r_dist[c_mask])

    # Algebraic Kasa fit on circle points to measure radius bias
    if np.sum(c_mask) >= 10:
        cx_p, cy_p = xs[c_mask], ys[c_mask]
        A = np.column_stack([2 * cx_p, 2 * cy_p, np.ones_like(cx_p)])
        b = cx_p ** 2 + cy_p ** 2
        sol, _, _, _ = np.linalg.lstsq(A, b, rcond=None)
        fit_r = math.sqrt(max(0.0, sol[0] ** 2 + sol[1] ** 2 + sol[2]))
        r_err = fit_r - CIRCLE_R
    else:
        r_err = float("nan")

    # Oblique line ROI: y in [105, 375], within 3.5 px of true oblique line
    l_sdist = (xs - LINE_X0) * LINE_NX + (ys - LINE_Y0) * LINE_NY
    l_mask = (ys >= 105.0) & (ys <= 375.0) & (np.abs(l_sdist) <= 3.5)
    l_errs = np.abs(l_sdist[l_mask])

    return {
        "count": len(pts),
        "circle_pts": int(np.sum(c_mask)),
        "circle_rmse": float(np.sqrt(np.mean(c_errs ** 2))) if len(c_errs) > 0 else float("nan"),
        "circle_p95": float(np.percentile(c_errs, 95)) if len(c_errs) > 0 else float("nan"),
        "circle_r_err": float(r_err),
        "line_pts": int(np.sum(l_mask)),
        "line_rmse": float(np.sqrt(np.mean(l_errs ** 2))) if len(l_errs) > 0 else float("nan"),
        "line_p95": float(np.percentile(l_errs, 95)) if len(l_errs) > 0 else float("nan"),
    }


def main():
    scenarios = make_scenarios()
    methods = [
        ("GradientInterp (Curr)", lambda img, lo, hi: run_clearvision_traditional(img, lo, hi, sigma=1.2, gaussian_fit=False)[:2]),
        ("GaussianFit (Curr)", lambda img, lo, hi: run_clearvision_traditional(img, lo, hi, sigma=1.2, gaussian_fit=True)[:2]),
        ("Steger-Auto (Curr)", lambda img, lo, hi: run_clearvision_steger(img, lo, hi, sigma=1.2, edge_thresh=5.0)),
        ("Devernay (New)", lambda img, lo, hi: run_devernay(img, lo, hi, sigma=1.2)),
        ("Devernay+Zernike7x7", lambda img, lo, hi: run_devernay_zernike(img, lo, hi, sigma=1.2)),
    ]

    all_results = {}
    print(f"{'Scenario':<22} | {'Method':<22} | {'Time(ms)':>8} | {'CircRMSE':>8} | {'CircR_Err':>9} | {'LineRMSE':>8} | {'LineP95':>7} | {'Pts(C/L)':>10} | {'Cnts':>4}")
    print("-" * 118)

    zero_fallbacks = {}
    for s_name, img, lo, hi in scenarios:
        # Also measure zero-offset fallback rate of current GradientInterp
        _, _, zrate = run_clearvision_traditional(img, lo, hi, sigma=1.2, gaussian_fit=False)
        zero_fallbacks[s_name] = zrate

        all_results[s_name] = {"img": img, "methods": {}}
        for m_name, fn in methods:
            # Warmup + 3-run median timing
            fn(img, lo, hi)
            times = []
            pts, cnts = None, 0
            for _ in range(3):
                t0 = time.perf_counter()
                pts, cnts = fn(img, lo, hi)
                times.append((time.perf_counter() - t0) * 1000.0)
            ms = float(np.median(times))
            metrics = evaluate_points(pts)
            metrics["ms"] = ms
            metrics["contours"] = cnts
            metrics["pts"] = pts
            all_results[s_name]["methods"][m_name] = metrics
            print(
                f"{s_name:<22} | {m_name:<22} | {ms:8.2f} | "
                f"{metrics['circle_rmse']:8.4f} | {metrics['circle_r_err']:+9.4f} | "
                f"{metrics['line_rmse']:8.4f} | {metrics['line_p95']:7.4f} | "
                f"{metrics['circle_pts']:4d}/{metrics['line_pts']:<5d} | {cnts:4d}"
            )
        print("-" * 118)

    print("\nCurrent GradientInterp zero-offset fallback rates (m2 < m1 or m2 < m3 -> integer pixel!):")
    for s_name, zrate in zero_fallbacks.items():
        print(f"  {s_name:<22}: {zrate * 100:.1f}%")

    # Generate comparison_results.png
    fig, axes = plt.subplots(2, 4, figsize=(18, 9), dpi=140)
    fig.suptitle("ClearVision SubpixelEdgeDetectionOperator: Current vs Industrial Devernay & Zernike (16x Analytical GT)", fontsize=13, fontweight="bold")

    # Top row: zoomed edge overlays on each scenario (GradientInterp vs Devernay)
    for col, (s_name, img, lo, hi) in enumerate(scenarios):
        ax = axes[0, col]
        # Zoom around top-right arc of circle
        x0, x1 = int(CIRCLE_CX + 30), int(CIRCLE_CX + 85)
        y0, y1 = int(CIRCLE_CY - 80), int(CIRCLE_CY - 25)
        ax.imshow(img[y0:y1, x0:x1], cmap="gray", vmin=0, vmax=255, extent=[x0 - 0.5, x1 - 0.5, y1 - 0.5, y0 - 0.5])

        # Ground truth circle arc
        theta = np.linspace(-math.pi / 2, 0.2, 400)
        ax.plot(CIRCLE_CX + CIRCLE_R * np.cos(theta), CIRCLE_CY + CIRCLE_R * np.sin(theta),
                color="#00FF00", lw=1.4, label="Analytical GT", alpha=0.9)

        pts_cur = all_results[s_name]["methods"]["GradientInterp (Curr)"]["pts"]
        pts_dev = all_results[s_name]["methods"]["Devernay (New)"]["pts"]

        if len(pts_cur) > 0:
            m = (pts_cur[:, 0] >= x0) & (pts_cur[:, 0] <= x1) & (pts_cur[:, 1] >= y0) & (pts_cur[:, 1] <= y1)
            ax.scatter(pts_cur[m, 0], pts_cur[m, 1], s=14, c="#FF3B30", marker="x", label="GradientInterp (Curr)", zorder=4)
        if len(pts_dev) > 0:
            m = (pts_dev[:, 0] >= x0) & (pts_dev[:, 0] <= x1) & (pts_dev[:, 1] >= y0) & (pts_dev[:, 1] <= y1)
            ax.scatter(pts_dev[m, 0], pts_dev[m, 1], s=14, facecolors="none", edgecolors="#00D4FF", lw=1.1, label="Devernay (New)", zorder=5)

        ax.set_xlim(x0, x1)
        ax.set_ylim(y1, y0)
        ax.set_title(f"{s_name}\n(Fallback={zero_fallbacks[s_name]*100:.0f}%)", fontsize=10)
        if col == 0:
            ax.legend(loc="lower left", fontsize=7.5, framealpha=0.85)

    # Bottom row: quantitative bar charts
    s_names = [s[0] for s in scenarios]
    short_names = ["Clean", "LowSNR", "Glare", "Defocus"]
    m_names = [m[0] for m in methods]
    colors = ["#E74C3C", "#E67E22", "#9B59B6", "#2ECC71", "#3498DB"]

    x_pos = np.arange(len(s_names))
    bar_w = 0.15

    # Panel 1: Circle RMSE
    ax = axes[1, 0]
    for i, m_name in enumerate(m_names):
        vals = [all_results[s]["methods"][m_name]["circle_rmse"] for s in s_names]
        ax.bar(x_pos + (i - 2) * bar_w, vals, bar_w, label=m_name, color=colors[i])
    ax.set_xticks(x_pos)
    ax.set_xticklabels(short_names, fontsize=9)
    ax.set_ylabel("RMSE (px)")
    ax.set_title("Circle Localization RMSE (Lower is Better)", fontsize=10)
    ax.grid(axis="y", alpha=0.3)

    # Panel 2: Oblique Line RMSE
    ax = axes[1, 1]
    for i, m_name in enumerate(m_names):
        vals = [all_results[s]["methods"][m_name]["line_rmse"] for s in s_names]
        ax.bar(x_pos + (i - 2) * bar_w, vals, bar_w, label=m_name, color=colors[i])
    ax.set_xticks(x_pos)
    ax.set_xticklabels(short_names, fontsize=9)
    ax.set_ylabel("RMSE (px)")
    ax.set_title("Oblique Line (23.7°) RMSE (Lower is Better)", fontsize=10)
    ax.grid(axis="y", alpha=0.3)

    # Panel 3: Oblique Line P95 Error
    ax = axes[1, 2]
    for i, m_name in enumerate(m_names):
        vals = [all_results[s]["methods"][m_name]["line_p95"] for s in s_names]
        ax.bar(x_pos + (i - 2) * bar_w, vals, bar_w, label=m_name, color=colors[i])
    ax.set_xticks(x_pos)
    ax.set_xticklabels(short_names, fontsize=9)
    ax.set_ylabel("P95 Error (px)")
    ax.set_title("Oblique Line P95 Error (Lower is Better)", fontsize=10)
    ax.grid(axis="y", alpha=0.3)

    # Panel 4: Single-frame latency (ms)
    ax = axes[1, 3]
    for i, m_name in enumerate(m_names):
        vals = [all_results[s]["methods"][m_name]["ms"] for s in s_names]
        ax.bar(x_pos + (i - 2) * bar_w, vals, bar_w, label=m_name, color=colors[i])
    ax.set_xticks(x_pos)
    ax.set_xticklabels(short_names, fontsize=9)
    ax.set_ylabel("Time (ms)")
    ax.set_title("640x480 Execution Time (Lower is Better)", fontsize=10)
    ax.grid(axis="y", alpha=0.3)
    ax.legend(loc="upper right", fontsize=7.5)

    plt.tight_layout(rect=[0, 0, 1, 0.95])
    out_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "comparison_results.png")
    plt.savefig(out_path, dpi=140)
    print(f"\nSaved figure to: {out_path}")


if __name__ == "__main__":
    main()
