import os
import time
import math
import cv2
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

# ============================================================
# 1. 构造贴近真实产线的合成工业场景（机加工金属件 + 干扰件 + 4种退化）
# ============================================================

def create_industrial_part_template(w=110, h=90):
    """生成带倒角、定位圆孔、长腰孔与刻槽的不对称金属工件模板（干净基准图）"""
    img = np.full((h, w), 85, dtype=np.uint8)
    rng = np.random.default_rng(42)
    brushed = rng.normal(0, 2.5, (h, 1)).astype(np.float32)
    img = np.clip(img.astype(np.float32) + brushed, 0, 255).astype(np.uint8)

    pts = np.array([
        [14, 12],
        [w - 28, 12],
        [w - 12, 28],
        [w - 12, h - 14],
        [22, h - 14],
        [14, h - 22],
    ], dtype=np.int32)
    cv2.fillPoly(img, [pts], 175)
    cv2.polylines(img, [pts], True, 215, 2, cv2.LINE_AA)

    cv2.circle(img, (38, 45), 14, 55, -1, cv2.LINE_AA)
    cv2.circle(img, (38, 45), 14, 225, 2, cv2.LINE_AA)

    cv2.rectangle(img, (64, 28), (84, 62), 62, -1)
    cv2.rectangle(img, (64, 28), (84, 62), 210, 2)

    cv2.circle(img, (24, 24), 5, 45, -1, cv2.LINE_AA)
    cv2.circle(img, (24, 24), 5, 230, 1, cv2.LINE_AA)

    cv2.line(img, (28, 70), (78, 70), 40, 2, cv2.LINE_AA)
    return img


def place_rotated_scaled_part(scene, tmpl, center_xy, angle_deg, scale):
    """
    将模板绕中心旋转 angle_deg（与 OpenCV getRotationMatrix2D 一致：正值为逆时针）
    并按 scale 缩放贴入场景，返回真实参考中心 (cx, cy)。
    """
    h, w = tmpl.shape[:2]
    center = (w / 2.0, h / 2.0)
    M = cv2.getRotationMatrix2D(center, angle_deg, scale)
    cos = abs(M[0, 0])
    sin = abs(M[0, 1])
    bw = max(1, int(math.ceil(h * sin + w * cos)))
    bh = max(1, int(math.ceil(h * cos + w * sin)))
    M[0, 2] += bw / 2.0 - center[0]
    M[1, 2] += bh / 2.0 - center[1]

    warped = cv2.warpAffine(tmpl, M, (bw, bh), flags=cv2.INTER_LINEAR, borderValue=0)
    mask = cv2.warpAffine(np.full((h, w), 255, dtype=np.uint8), M, (bw, bh), flags=cv2.INTER_NEAREST, borderValue=0)

    cx, cy = center_xy
    x0 = int(round(cx - bw / 2.0))
    y0 = int(round(cy - bh / 2.0))

    roi = scene[y0:y0 + bh, x0:x0 + bw]
    valid = mask > 0
    roi[valid] = warped[valid]
    scene[y0:y0 + bh, x0:x0 + bw] = roi
    return (x0 + bw / 2.0, y0 + bh / 2.0)


def build_base_scene(W=640, H=480, seed=100):
    """带拉丝金属台面与相似干扰件的背景"""
    rng = np.random.default_rng(seed)
    bg = np.full((H, W), 82, dtype=np.float32)
    stripes = rng.normal(0, 4.0, (H, 1))
    noise = rng.normal(0, 2.5, (H, W))
    bg = np.clip(bg + stripes + noise, 0, 255).astype(np.uint8)

    for x in range(40, W, 160):
        cv2.line(bg, (x, 0), (x, H), 96, 1)

    # 外形相似但不完全一样的干扰件（圆孔位置相反、无倒角）
    distractor = np.full((90, 110), 82, dtype=np.uint8)
    cv2.rectangle(distractor, (14, 12), (96, 76), 170, -1)
    cv2.rectangle(distractor, (14, 12), (96, 76), 210, 2)
    cv2.circle(distractor, (72, 45), 14, 55, -1, cv2.LINE_AA)
    cv2.rectangle(distractor, (26, 28), (46, 62), 62, -1)
    place_rotated_scaled_part(bg, distractor, (130, 125), -12.0, 1.0)
    return bg


def make_test_scenarios(tmpl):
    scenarios = []

    # 场景 1：正常基线（旋转 +22°, 缩放 0.90x）
    s1 = build_base_scene(seed=101)
    gt1 = place_rotated_scaled_part(s1, tmpl, (380, 260), 22.0, 0.90)
    scenarios.append({
        "name": "1. Baseline (+22°, 0.90x)",
        "img": s1,
        "gt_xy": gt1,
        "gt_angle": 22.0,
        "gt_scale": 0.90,
    })

    # 场景 2：金属件局部过曝强反光 + 非均匀照明（旋转 -18°, 缩放 1.10x）
    s2 = build_base_scene(seed=102)
    gt2 = place_rotated_scaled_part(s2, tmpl, (365, 250), -18.0, 1.10)
    H, W = s2.shape
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    # 强斜向非均匀打光（左侧偏暗、右侧偏亮）
    illum = 0.55 + 0.70 * (xx / W)
    s2_f = s2.astype(np.float32) * illum
    # 工件上半部斜向强金属反光饱和带（模拟环形光在倒角金属面的直接镜面反射）
    g_part = np.exp(-(((xx - 380) / 48.0) ** 2 + ((yy - 220) / 28.0) ** 2))
    s2_f += 185.0 * g_part
    # 背景高光斑
    for (gx, gy, rx, ry, amp) in [(520, 100, 75, 50, 150), (520, 390, 80, 55, 160), (140, 380, 70, 45, 145)]:
        s2_f += amp * np.exp(-(((xx - gx) / rx) ** 2 + ((yy - gy) / ry) ** 2))
    s2 = np.clip(s2_f, 0, 255).astype(np.uint8)
    scenarios.append({
        "name": "2. Specular Overexposure (-18°, 1.10x)",
        "img": s2,
        "gt_xy": gt2,
        "gt_angle": -18.0,
        "gt_scale": 1.10,
    })

    # 场景 3：25% 局部遮挡 + 划痕（旋转 +15°, 缩放 1.00x）
    s3 = build_base_scene(seed=103)
    gt3 = place_rotated_scaled_part(s3, tmpl, (360, 255), 15.0, 1.00)
    cv2.rectangle(s3, (378, 200), (435, 315), 25, -1)
    cv2.rectangle(s3, (378, 200), (435, 315), 50, 2)
    cv2.line(s3, (320, 235), (372, 275), 245, 2, cv2.LINE_AA)
    cv2.line(s3, (335, 282), (370, 240), 235, 2, cv2.LINE_AA)
    scenarios.append({
        "name": "3. 25% Occlusion+Scratch (+15°, 1.00x)",
        "img": s3,
        "gt_xy": gt3,
        "gt_angle": 15.0,
        "gt_scale": 1.00,
    })

    # 场景 4：极低对比度 + 轻微失焦 + 相机噪点（旋转 -24°, 缩放 0.95x）
    s4 = build_base_scene(seed=104)
    gt4 = place_rotated_scaled_part(s4, tmpl, (370, 255), -24.0, 0.95)
    s4_f = (s4.astype(np.float32) - 110.0) * 0.22 + 115.0
    s4_blur = cv2.GaussianBlur(s4_f, (5, 5), 1.3)
    rng = np.random.default_rng(204)
    s4_noisy = s4_blur + rng.normal(0, 9.5, s4.shape)
    s4 = np.clip(s4_noisy, 0, 255).astype(np.uint8)
    scenarios.append({
        "name": "4. Low Contrast+Noise (-24°, 0.95x)",
        "img": s4,
        "gt_xy": gt4,
        "gt_angle": -24.0,
        "gt_scale": 0.95,
    })

    return scenarios


# ============================================================
# 2. 严格复现 ClearVision 当前 ShapeMatchingOperator.cs 逻辑
# ============================================================

def rotate_image_expanded(src, angle, interp=cv2.INTER_LINEAR):
    h, w = src.shape[:2]
    center = (w / 2.0, h / 2.0)
    M = cv2.getRotationMatrix2D(center, angle, 1.0)
    cos = abs(M[0, 0])
    sin = abs(M[0, 1])
    bw = max(1, int(math.ceil(h * sin + w * cos)))
    bh = max(1, int(math.ceil(h * cos + w * sin)))
    M[0, 2] += bw / 2.0 - center[0]
    M[1, 2] += bh / 2.0 - center[1]
    return cv2.warpAffine(src, M, (bw, bh), flags=interp, borderMode=cv2.BORDER_CONSTANT, borderValue=0)


def transform_template_cv(src, angle, scale, interp=cv2.INTER_LINEAR):
    rot = rotate_image_expanded(src, angle, interp)
    if abs(scale - 1.0) < 1e-6:
        return rot
    return cv2.resize(rot, (0, 0), fx=scale, fy=scale, interpolation=interp)


def masked_zncc(roi, tmpl, mask):
    m = mask > 0
    if np.count_nonzero(m) <= 1:
        return -1e9
    r = roi[m].astype(np.float64)
    t = tmpl[m].astype(np.float64)
    r0 = r - r.mean()
    t0 = t - t.mean()
    re = np.dot(r0, r0)
    te = np.dot(t0, t0)
    if re <= 1e-9 or te <= 1e-9:
        r_raw = np.dot(r, r)
        t_raw = np.dot(t, t)
        if r_raw <= 1e-9 or t_raw <= 1e-9:
            return -1e9
        return float(np.dot(r, t) / math.sqrt(r_raw * t_raw))
    return float(np.dot(r0, t0) / math.sqrt(re * te))


def refine_subpixel_5x5(res, x, y):
    H, W = res.shape
    if x < 2 or x > W - 3 or y < 2 or y > H - 3:
        return 0.0, 0.0
    patch = res[y - 2:y + 3, x - 2:x + 3].astype(np.float64)
    coords = np.array([(i, j) for j in range(-2, 3) for i in range(-2, 3)], dtype=np.float64)
    xi, yi = coords[:, 0], coords[:, 1]
    X = np.column_stack([xi * xi, yi * yi, xi * yi, xi, yi, np.ones_like(xi)])
    v = patch.ravel()
    try:
        p, *_ = np.linalg.lstsq(X, v, rcond=None)
    except np.linalg.LinAlgError:
        return 0.0, 0.0
    a, bb, c, d, e, _ = p
    det = 4.0 * a * bb - c * c
    if abs(det) < 1e-12:
        return 0.0, 0.0
    dx = np.clip((c * e - 2.0 * bb * d) / det, -1.0, 1.0)
    dy = np.clip((c * d - 2.0 * a * e) / det, -1.0, 1.0)
    return float(dx), float(dy)


def calc_iou(a, b):
    x1 = max(a["x"], b["x"])
    y1 = max(a["y"], b["y"])
    x2 = min(a["x"] + a["w"], b["x"] + b["w"])
    y2 = min(a["y"] + a["h"], b["y"] + b["h"])
    if x2 <= x1 or y2 <= y1:
        return 0.0
    inter = (x2 - x1) * (y2 - y1)
    union = a["w"] * a["h"] + b["w"] * b["h"] - inter
    return inter / union if union > 0 else 0.0


def nms_matches(matches, iou_th):
    matches = sorted(matches, key=lambda m: m["score"], reverse=True)
    kept = []
    for m in matches:
        if all(calc_iou(m, k) < iou_th for k in kept):
            kept.append(m)
    return kept


def run_current_shape_matching(
    src_gray, tmpl_gray,
    min_score=0.70, max_matches=1,
    angle_start=-30.0, angle_extent=60.0, angle_step=1.0,
    scale_min=0.85, scale_max=1.15, scale_step=0.05,
    num_levels=3
):
    """复现 ShapeMatchingOperator.cs 核心流程"""
    t0 = time.perf_counter()

    src_pyr = [src_gray]
    tmpl_pyr = [tmpl_gray]
    for _ in range(1, num_levels):
        ns = cv2.pyrDown(src_pyr[-1])
        nt = cv2.pyrDown(tmpl_pyr[-1])
        if ns.shape[1] < 8 or ns.shape[0] < 8 or nt.shape[1] < 4 or nt.shape[0] < 4:
            break
        if nt.shape[1] >= ns.shape[1] or nt.shape[0] >= ns.shape[0]:
            break
        src_pyr.append(ns)
        tmpl_pyr.append(nt)

    levels_used = len(src_pyr)
    angle_end = angle_start + angle_extent

    def build_range(a, b, step):
        vals = []
        v = a
        while v <= b + 1e-9:
            vals.append(round(v, 4))
            v += step
        return vals or [round(a, 4)]

    cur_angles = build_range(angle_start, angle_end, min(90.0, angle_step * (2 ** (levels_used - 1))))
    cur_scales = build_range(scale_min, scale_max, min(1.0, scale_step * (2 ** (levels_used - 1))))
    candidate_limit = max(max_matches * 5, 20)
    per_transform_limit = max(2, min(8, candidate_limit // 4))  # 5

    level_evals = []
    fallback_triggered = False
    level_matches = []

    for level in range(levels_used - 1, -1, -1):
        l_src = src_pyr[level]
        l_tmpl = tmpl_pyr[level]
        base_mask = np.full(l_tmpl.shape, 255, dtype=np.uint8)
        matches = []
        eval_cnt = 0

        for ang in cur_angles:
            for sc in cur_scales:
                eval_cnt += 1
                t_img = transform_template_cv(l_tmpl, ang, sc, cv2.INTER_LINEAR)
                t_msk = transform_template_cv(base_mask, ang, sc, cv2.INTER_NEAREST)
                t_msk = (t_msk > 0).astype(np.uint8) * 255
                th, tw = t_img.shape[:2]
                if tw >= l_src.shape[1] or th >= l_src.shape[0]:
                    continue
                valid_cnt = cv2.countNonZero(t_msk)
                if valid_cnt <= 0:
                    continue
                use_mask = valid_cnt < (th * tw)
                if use_mask:
                    res = cv2.matchTemplate(l_src, t_img, cv2.TM_CCORR_NORMED, mask=t_msk)
                else:
                    res = cv2.matchTemplate(l_src, t_img, cv2.TM_CCOEFF_NORMED)
                res = np.where(np.isfinite(res), res, -1.0).astype(np.float32)

                working = res.copy()
                cands = []
                for _ in range(per_transform_limit):
                    _, max_val, _, max_loc = cv2.minMaxLoc(working)
                    if max_val < min_score:
                        break
                    mx, my = max_loc
                    dx, dy = refine_subpixel_5x5(res, mx, my)
                    cands.append({
                        "x": mx, "y": my,
                        "sx": mx + dx, "sy": my + dy,
                        "angle": ang, "scale": sc,
                        "score": float(max_val),
                        "w": tw, "h": th,
                    })
                    px = max(1, tw // 4)
                    py = max(1, th // 4)
                    working[max(0, my - py):min(working.shape[0], my + py + 1),
                            max(0, mx - px):min(working.shape[1], mx + px + 1)] = 0.0

                for c in cands:
                    roi = l_src[c["y"]:c["y"] + th, c["x"]:c["x"] + tw]
                    if use_mask:
                        ver = masked_zncc(roi, t_img, t_msk)
                    else:
                        ver = float(cv2.matchTemplate(roi, t_img, cv2.TM_CCOEFF_NORMED)[0, 0])
                    blended = max(-1.0, min(1.0, 0.25 * c["score"] + 0.75 * ver))
                    if blended >= min_score:
                        c["score"] = blended
                        matches.append(c)

        level_evals.append((level, eval_cnt))
        level_matches = nms_matches(matches, 0.4)[:candidate_limit]

        if level == 0:
            break

        next_a_step = min(90.0, angle_step * (2 ** (level - 1)))
        next_s_step = min(1.0, scale_step * (2 ** (level - 1)))
        if len(level_matches) == 0:
            fallback_triggered = True
            cur_angles = build_range(angle_start, angle_end, next_a_step)
            cur_scales = build_range(scale_min, scale_max, next_s_step)
        else:
            top8 = level_matches[:8]
            aset, sset = set(), set()
            for m in top8:
                for v in build_range(max(angle_start, m["angle"] - 2 * next_a_step),
                                     min(angle_end, m["angle"] + 2 * next_a_step), next_a_step):
                    aset.add(v)
                for v in build_range(max(scale_min, m["scale"] - 2 * next_s_step),
                                     min(scale_max, m["scale"] + 2 * next_s_step), next_s_step):
                    sset.add(v)
            cur_angles = sorted(aset)
            cur_scales = sorted(sset)

    final_matches = nms_matches(level_matches, 0.5)[:max_matches]
    elapsed_ms = (time.perf_counter() - t0) * 1000.0

    if not final_matches:
        return {
            "matched": False, "score": 0.0, "cx": np.nan, "cy": np.nan,
            "angle": np.nan, "scale": np.nan, "ms": elapsed_ms,
            "level_evals": level_evals, "fallback": fallback_triggered,
        }
    best = final_matches[0]
    return {
        "matched": True,
        "score": best["score"],
        "cx": best["sx"] + best["w"] / 2.0,
        "cy": best["sy"] + best["h"] / 2.0,
        "angle": best["angle"],
        "scale": best["scale"],
        "ms": elapsed_ms,
        "level_evals": level_evals,
        "fallback": fallback_triggered,
    }


# ============================================================
# 3. 改进方案：HALCON 风格多尺度稀疏梯度模型 + 空间-姿态联合金字塔
# ============================================================

def compute_unit_gradient_field(gray, min_mag_ratio=0.12, min_mag_abs=6.0):
    g = cv2.GaussianBlur(gray, (3, 3), 0.7)
    gx = cv2.Sobel(g, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(g, cv2.CV_32F, 0, 1, ksize=3)
    mag = np.sqrt(gx * gx + gy * gy)
    p95 = float(np.percentile(mag, 95))
    mag_th = max(min_mag_abs, min_mag_ratio * p95)
    inv_mag = np.where(mag >= mag_th, 1.0 / (mag + 1e-6), 0.0).astype(np.float32)
    return gx * inv_mag, gy * inv_mag, mag


def extract_sparse_edge_model(tmpl_gray, max_points=260, min_mag_abs=15.0):
    g = cv2.GaussianBlur(tmpl_gray, (3, 3), 0.7)
    gx = cv2.Sobel(g, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(g, cv2.CV_32F, 0, 1, ksize=3)
    mag = np.sqrt(gx * gx + gy * gy)
    mag[:2, :] = mag[-2:, :] = mag[:, :2] = mag[:, -2:] = 0

    p90 = float(np.percentile(mag[mag > 0], 90)) if np.any(mag > 0) else 30.0
    edges = cv2.Canny(g, max(min_mag_abs * 0.6, 0.25 * p90), max(min_mag_abs * 1.5, 0.55 * p90))
    ys, xs = np.where((edges > 0) & (mag >= min_mag_abs))
    if len(xs) < 20:
        ys, xs = np.where(mag >= max(8.0, np.percentile(mag, 88)))

    mags = mag[ys, xs]
    if len(xs) > max_points:
        idx = np.linspace(0, len(xs) - 1, max_points, dtype=np.int32)
        ys, xs, mags = ys[idx], xs[idx], mags[idx]

    h, w = tmpl_gray.shape[:2]
    dx = xs.astype(np.float32) - (w / 2.0)
    dy = ys.astype(np.float32) - (h / 2.0)
    ux = gx[ys, xs] / (mags + 1e-6)
    uy = gy[ys, xs] / (mags + 1e-6)
    return dx, dy, ux, uy


def rotate_scale_model(dx, dy, ux, uy, angle_deg, scale):
    rad = math.radians(angle_deg)
    c, s = math.cos(rad), math.sin(rad)
    rx = scale * (dx * c + dy * s)
    ry = scale * (-dx * s + dy * c)
    rux = ux * c + uy * s
    ruy = -ux * s + uy * c
    return rx, ry, rux, ruy


def score_sparse_model_on_grid(gx_u, gy_u, rx, ry, rux, ruy, xs_grid, ys_grid, ignore_polarity=False):
    H, W = gx_u.shape
    ix = np.rint(rx).astype(np.int32)
    iy = np.rint(ry).astype(np.int32)
    px = xs_grid[None, :, None] + ix[None, None, :]
    py = ys_grid[:, None, None] + iy[None, None, :]
    valid = (px >= 0) & (px < W) & (py >= 0) & (py < H)
    px_c = np.clip(px, 0, W - 1)
    py_c = np.clip(py, 0, H - 1)
    dots = gx_u[py_c, px_c] * rux[None, None, :] + gy_u[py_c, px_c] * ruy[None, None, :]
    if ignore_polarity:
        dots = np.abs(dots)
    dots = np.where(valid, dots, 0.0)
    return dots.mean(axis=2)


def run_improved_shape_matching(
    src_gray, tmpl_gray,
    min_score=0.55, max_matches=1,
    angle_start=-30.0, angle_extent=60.0, angle_step=1.0,
    scale_min=0.85, scale_max=1.15, scale_step=0.05,
    num_levels=3, ignore_polarity=False
):
    t0 = time.perf_counter()

    src_pyr = [src_gray]
    tmpl_pyr = [tmpl_gray]
    for _ in range(1, num_levels):
        ns = cv2.pyrDown(src_pyr[-1])
        nt = cv2.pyrDown(tmpl_pyr[-1])
        if ns.shape[1] < 16 or ns.shape[0] < 16 or nt.shape[1] < 8 or nt.shape[0] < 8:
            break
        src_pyr.append(ns)
        tmpl_pyr.append(nt)
    levels_used = len(src_pyr)

    src_grad_pyr = [compute_unit_gradient_field(im) for im in src_pyr]
    tmpl_models = [extract_sparse_edge_model(tm, max_points=max(80, 260 // (2 ** lv))) for lv, tm in enumerate(tmpl_pyr)]

    angle_end = angle_start + angle_extent

    def build_range(a, b, step):
        vals = []
        v = a
        while v <= b + 1e-9:
            vals.append(round(v, 4))
            v += step
        return vals or [round(a, 4)]

    top_lv = levels_used - 1
    top_gx, top_gy, _ = src_grad_pyr[top_lv]
    dx, dy, ux, uy = tmpl_models[top_lv]
    coarse_a_step = min(12.0, angle_step * (2 ** top_lv))
    coarse_s_step = min(0.20, scale_step * (2 ** top_lv))
    coarse_angles = build_range(angle_start, angle_end, coarse_a_step)
    coarse_scales = build_range(scale_min, scale_max, coarse_s_step)
    coarse_th = max(0.32, min_score * 0.65)

    coarse_cands = []
    top_evals = 0
    for ang in coarse_angles:
        for sc in coarse_scales:
            top_evals += 1
            rx, ry, rux, ruy = rotate_scale_model(dx, dy, ux, uy, ang, sc)
            ix = np.rint(rx).astype(np.int32)
            iy = np.rint(ry).astype(np.int32)
            min_x, max_x = int(ix.min()), int(ix.max())
            min_y, max_y = int(iy.min()), int(iy.max())
            tw = max_x - min_x + 1
            th = max_y - min_y + 1
            if tw >= top_gx.shape[1] or th >= top_gx.shape[0]:
                continue
            tx = np.zeros((th, tw), dtype=np.float32)
            ty = np.zeros((th, tw), dtype=np.float32)
            tx[iy - min_y, ix - min_x] = rux
            ty[iy - min_y, ix - min_x] = ruy
            inv_k = 1.0 / len(ix)
            score_map = (
                cv2.matchTemplate(top_gx, tx, cv2.TM_CCORR) +
                cv2.matchTemplate(top_gy, ty, cv2.TM_CCORR)
            ) * inv_k
            if ignore_polarity:
                score_map = np.abs(score_map)

            work = score_map.copy()
            for _ in range(3):
                _, mv, _, ml = cv2.minMaxLoc(work)
                if mv < coarse_th:
                    break
                cx = ml[0] - min_x
                cy = ml[1] - min_y
                coarse_cands.append({
                    "cx": float(cx), "cy": float(cy),
                    "angle": ang, "scale": sc, "score": float(mv)
                })
                r_sup = max(3, min(tw, th) // 4)
                work[max(0, ml[1] - r_sup):ml[1] + r_sup + 1,
                     max(0, ml[0] - r_sup):ml[0] + r_sup + 1] = -1.0

    coarse_cands.sort(key=lambda c: c["score"], reverse=True)
    active_cands = []
    for c in coarse_cands:
        if all(math.hypot(c["cx"] - k["cx"], c["cy"] - k["cy"]) > 6.0 or abs(c["angle"] - k["angle"]) > coarse_a_step for k in active_cands):
            active_cands.append(c)
        if len(active_cands) >= 10:
            break

    level_evals = [(top_lv, top_evals)]

    for lv in range(top_lv - 1, -1, -1):
        gx_u, gy_u, _ = src_grad_pyr[lv]
        dx, dy, ux, uy = tmpl_models[lv]
        H, W = gx_u.shape
        a_step = angle_step * (2 ** lv)
        s_step = scale_step * (2 ** lv)
        search_r = 4 if lv > 0 else 3

        next_cands = []
        lv_evals = 0
        for cand in active_cands:
            base_cx = int(round(cand["cx"] * 2.0))
            base_cy = int(round(cand["cy"] * 2.0))
            xs = np.arange(max(0, base_cx - search_r), min(W, base_cx + search_r + 1), dtype=np.int32)
            ys = np.arange(max(0, base_cy - search_r), min(H, base_cy + search_r + 1), dtype=np.int32)
            if len(xs) == 0 or len(ys) == 0:
                continue

            a_list = build_range(max(angle_start, cand["angle"] - 2 * a_step),
                                 min(angle_end, cand["angle"] + 2 * a_step), a_step)
            s_list = build_range(max(scale_min, cand["scale"] - s_step),
                                 min(scale_max, cand["scale"] + s_step), s_step)

            best_local = None
            for ang in a_list:
                for sc in s_list:
                    lv_evals += 1
                    rx, ry, rux, ruy = rotate_scale_model(dx, dy, ux, uy, ang, sc)
                    smap = score_sparse_model_on_grid(gx_u, gy_u, rx, ry, rux, ruy, xs, ys, ignore_polarity)
                    idx = int(np.argmax(smap))
                    by, bx = divmod(idx, smap.shape[1])
                    sc_val = float(smap[by, bx])
                    if best_local is None or sc_val > best_local["score"]:
                        sub_x, sub_y = float(xs[bx]), float(ys[by])
                        if lv == 0 and 0 < bx < smap.shape[1] - 1 and 0 < by < smap.shape[0] - 1:
                            fx_m, fx_0, fx_p = smap[by, bx - 1], smap[by, bx], smap[by, bx + 1]
                            fy_m, fy_0, fy_p = smap[by - 1, bx], smap[by, bx], smap[by + 1, bx]
                            denom_x = fx_m - 2.0 * fx_0 + fx_p
                            denom_y = fy_m - 2.0 * fy_0 + fy_p
                            if abs(denom_x) > 1e-9:
                                sub_x += float(np.clip(0.5 * (fx_m - fx_p) / denom_x, -0.5, 0.5))
                            if abs(denom_y) > 1e-9:
                                sub_y += float(np.clip(0.5 * (fy_m - fy_p) / denom_y, -0.5, 0.5))
                        best_local = {
                            "cx": sub_x, "cy": sub_y,
                            "angle": ang, "scale": sc, "score": sc_val
                        }
            if best_local is not None:
                next_cands.append(best_local)

        level_evals.append((lv, lv_evals))
        next_cands.sort(key=lambda c: c["score"], reverse=True)
        dedup = []
        for c in next_cands:
            if all(math.hypot(c["cx"] - k["cx"], c["cy"] - k["cy"]) > 10.0 for k in dedup):
                dedup.append(c)
            if len(dedup) >= (max_matches if lv == 0 else 5):
                break
        active_cands = dedup

    final = [c for c in active_cands if c["score"] >= min_score]
    if final:
        best = final[0]
        gx_u, gy_u, _ = src_grad_pyr[0]
        dx, dy, ux, uy = tmpl_models[0]
        xs = np.array([int(round(best["cx"]))], dtype=np.int32)
        ys = np.array([int(round(best["cy"]))], dtype=np.int32)
        s_m = float(score_sparse_model_on_grid(gx_u, gy_u, *rotate_scale_model(dx, dy, ux, uy, best["angle"] - angle_step, best["scale"]), xs, ys, ignore_polarity)[0, 0])
        s_0 = best["score"]
        s_p = float(score_sparse_model_on_grid(gx_u, gy_u, *rotate_scale_model(dx, dy, ux, uy, best["angle"] + angle_step, best["scale"]), xs, ys, ignore_polarity)[0, 0])
        denom = s_m - 2.0 * s_0 + s_p
        if abs(denom) > 1e-9:
            d_ang = float(np.clip(0.5 * (s_m - s_p) / denom, -0.5, 0.5)) * angle_step
            best["angle"] = round(best["angle"] + d_ang, 2)

    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    if not final:
        return {
            "matched": False, "score": 0.0, "cx": np.nan, "cy": np.nan,
            "angle": np.nan, "scale": np.nan, "ms": elapsed_ms,
            "level_evals": level_evals,
        }
    best = final[0]
    return {
        "matched": True,
        "score": best["score"],
        "cx": best["cx"], "cy": best["cy"],
        "angle": best["angle"], "scale": best["scale"],
        "ms": elapsed_ms,
        "level_evals": level_evals,
    }


def draw_oriented_box(img_bgr, cx, cy, w, h, angle_deg, scale, color, label=""):
    if np.isnan(cx) or np.isnan(cy):
        if label:
            cv2.putText(img_bgr, label, (12, 26), cv2.FONT_HERSHEY_SIMPLEX, 0.56, (0, 0, 255), 2, cv2.LINE_AA)
        return
    rad = math.radians(angle_deg)
    c, s = math.cos(rad), math.sin(rad)
    hw, hh = (w * scale) / 2.0, (h * scale) / 2.0
    corners = np.array([[-hw, -hh], [hw, -hh], [hw, hh], [-hw, hh]], dtype=np.float32)
    rot_pts = np.zeros_like(corners)
    rot_pts[:, 0] = corners[:, 0] * c + corners[:, 1] * s + cx
    rot_pts[:, 1] = -corners[:, 0] * s + corners[:, 1] * c + cy
    cv2.polylines(img_bgr, [rot_pts.astype(np.int32)], True, color, 2, cv2.LINE_AA)
    cv2.drawMarker(img_bgr, (int(round(cx)), int(round(cy))), color, cv2.MARKER_CROSS, 12, 2)
    if label:
        cv2.putText(img_bgr, label, (12, 26), cv2.FONT_HERSHEY_SIMPLEX, 0.56, color, 2, cv2.LINE_AA)


def main():
    tmpl = create_industrial_part_template()
    scenarios = make_test_scenarios(tmpl)
    th, tw = tmpl.shape[:2]

    cfg = dict(
        angle_start=-30.0, angle_extent=60.0, angle_step=1.0,
        scale_min=0.85, scale_max=1.15, scale_step=0.05,
        num_levels=3
    )

    print(f"{'Scenario':<39} | {'Method':<16} | {'Pass':<4} | {'Score':<6} | {'PosErr(px)':<10} | {'AngErr(°)':<9} | {'ScErr':<6} | {'Time(ms)':<8} | {'Evals(L2,L1,L0)'}")
    print("-" * 134)

    results = []
    for sc in scenarios:
        r_cur = run_current_shape_matching(sc["img"], tmpl, min_score=0.70, **cfg)
        r_imp = run_improved_shape_matching(sc["img"], tmpl, min_score=0.55, **cfg)

        for tag, r in [("Current(Gray)", r_cur), ("Improved(Steger)", r_imp)]:
            pos_err = math.hypot(r["cx"] - sc["gt_xy"][0], r["cy"] - sc["gt_xy"][1]) if r["matched"] else float("nan")
            ang_err = abs(r["angle"] - sc["gt_angle"]) if r["matched"] else float("nan")
            sc_err = abs(r["scale"] - sc["gt_scale"]) if r["matched"] else float("nan")
            ev_str = ",".join(f"L{lv}:{cnt}" for lv, cnt in r["level_evals"])
            fb = " [FALLBACK!]" if r.get("fallback") else ""
            print(f"{sc['name']:<39} | {tag:<16} | {'YES' if r['matched'] else 'NO':<4} | {r['score']:<6.3f} | {pos_err:<10.2f} | {ang_err:<9.2f} | {sc_err:<6.3f} | {r['ms']:<8.1f} | {ev_str}{fb}")

        results.append((sc, r_cur, r_imp))

    fig, axes = plt.subplots(len(results), 2, figsize=(13, 15.5), dpi=130)
    fig.suptitle("ClearVision ShapeMatchingOperator vs. Improved Sparse Gradient Pyramid (Steger-Style)\n(Cyan dashed/solid = Ground Truth, Green = Accurate Match, Red = Miss / False Lock)", fontsize=12.5, fontweight="bold", y=0.994)

    for row, (sc, r_cur, r_imp) in enumerate(results):
        gt_x, gt_y = sc["gt_xy"]

        vis_cur = cv2.cvtColor(sc["img"], cv2.COLOR_GRAY2BGR)
        draw_oriented_box(vis_cur, gt_x, gt_y, tw, th, sc["gt_angle"], sc["gt_scale"], (255, 220, 0), "")
        if r_cur["matched"]:
            pe = math.hypot(r_cur["cx"] - gt_x, r_cur["cy"] - gt_y)
            ae = abs(r_cur["angle"] - sc["gt_angle"])
            ok = pe < 5.0 and ae <= 2.0
            col = (0, 220, 0) if ok else (0, 0, 255)
            status = "OK" if ok else "FALSE LOCK"
            lbl = f"Cur [{status}]: S={r_cur['score']:.2f} Err={pe:.1f}px/{ae:.1f}deg {r_cur['ms']:.0f}ms"
            draw_oriented_box(vis_cur, r_cur["cx"], r_cur["cy"], tw, th, r_cur["angle"], r_cur["scale"], col, lbl)
        else:
            cv2.putText(vis_cur, f"Cur [MISS]: S=0.00 (<0.70) {r_cur['ms']:.0f}ms", (12, 26), cv2.FONT_HERSHEY_SIMPLEX, 0.56, (0, 0, 255), 2, cv2.LINE_AA)

        axes[row, 0].imshow(cv2.cvtColor(vis_cur, cv2.COLOR_BGR2RGB))
        axes[row, 0].set_title(f"{sc['name']} — Current (Gray + Mask)", fontsize=10.2)
        axes[row, 0].axis("off")

        vis_imp = cv2.cvtColor(sc["img"], cv2.COLOR_GRAY2BGR)
        draw_oriented_box(vis_imp, gt_x, gt_y, tw, th, sc["gt_angle"], sc["gt_scale"], (255, 220, 0), "")
        if r_imp["matched"]:
            pe = math.hypot(r_imp["cx"] - gt_x, r_imp["cy"] - gt_y)
            ae = abs(r_imp["angle"] - sc["gt_angle"])
            ok = pe < 5.0 and ae <= 2.0
            col = (0, 220, 0) if ok else (0, 0, 255)
            lbl = f"Imp [OK]: S={r_imp['score']:.2f} Err={pe:.2f}px/{ae:.2f}deg {r_imp['ms']:.0f}ms"
            draw_oriented_box(vis_imp, r_imp["cx"], r_imp["cy"], tw, th, r_imp["angle"], r_imp["scale"], col, lbl)
        else:
            cv2.putText(vis_imp, f"Imp [MISS]: {r_imp['ms']:.0f}ms", (12, 26), cv2.FONT_HERSHEY_SIMPLEX, 0.56, (0, 0, 255), 2, cv2.LINE_AA)

        axes[row, 1].imshow(cv2.cvtColor(vis_imp, cv2.COLOR_BGR2RGB))
        axes[row, 1].set_title(f"{sc['name']} — Improved (Sparse Gradient Pyramid)", fontsize=10.2)
        axes[row, 1].axis("off")

    plt.tight_layout(rect=[0, 0, 1, 0.968])
    out_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "comparison_results.png")
    plt.savefig(out_path, dpi=130)
    print(f"\nSaved comparison figure to: {out_path}")


if __name__ == "__main__":
    main()
