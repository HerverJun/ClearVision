#!/usr/bin/env python3
"""
ClearVision CameraCalibrationOperator 工业级对比基准实验
对比现行 OpenCV 传统链路 (FindChessboardCorners + 11x11 CornerSubPix + 单轮 Mean*1.8 剔除 + 自由 5 参)
与工业级改进方案 (FindChessboardCornersSB + 迭代 MAD 鲁棒视图剔除 + 自适应 FIX_K3/健康度门禁)。
"""

import os
import time
import json
import math
import cv2
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

# 固定随机种子保证完全可复现
RNG = np.random.default_rng(20261210)

# 仿真相机真值 (1280x960 工业面阵相机 + 中广角镜头)
IMG_W, IMG_H = 1280, 960
BOARD_W, BOARD_H = 9, 6       # 内角点 9x6 => 10x7 方格
SQUARE_MM = 25.0

K_GT = np.array([
    [1050.0,    0.0, 648.5],
    [   0.0, 1052.0, 472.0],
    [   0.0,    0.0,   1.0]
], dtype=np.float64)

DIST_GT = np.array([-0.28, 0.095, 0.0012, -0.0008, -0.018], dtype=np.float64)


def make_object_points(bw=BOARD_W, bh=BOARD_H, sq=SQUARE_MM):
    obj = np.zeros((bw * bh, 3), dtype=np.float32)
    idx = 0
    for y in range(bh):
        for x in range(bw):
            obj[idx] = [x * sq, y * sq, 0.0]
            idx += 1
    return obj


def build_highres_chessboard_texture(bw=BOARD_W, bh=BOARD_H, sq_px=120, border_sq=1.0):
    """生成高分辨率物理棋盘格纹理，对齐 OpenCV 像素中心坐标系 (-0.5)。"""
    cols = bw + 1
    rows = bh + 1
    pad = int(round(border_sq * sq_px))
    tex_w = cols * sq_px + 2 * pad
    tex_h = rows * sq_px + 2 * pad
    tex = np.full((tex_h, tex_w), 235.0, dtype=np.float32)  # 白色外边框

    for r in range(rows):
        for c in range(cols):
            val = 25.0 if (r + c) % 2 == 0 else 235.0
            y0 = pad + r * sq_px
            x0 = pad + c * sq_px
            tex[y0:y0 + sq_px, x0:x0 + sq_px] = val

    # 像素索引 [pad+sq_px-1] 与 [pad+sq_px] 的交界中点在 (pad + sq_px - 0.5)
    px_per_mm = sq_px / SQUARE_MM
    origin_u = pad + sq_px - 0.5
    origin_v = pad + sq_px - 0.5
    return tex, px_per_mm, origin_u, origin_v


TEX_IMG, PX_PER_MM, TEX_U0, TEX_V0 = build_highres_chessboard_texture()


def render_board_view(rvec, tvec, K=K_GT, dist=DIST_GT, img_w=IMG_W, img_h=IMG_H, bg_val=110.0):
    """
    通过精确逆向射线投射 + 真实 Brown-Conrady 畸变模型渲染标定板图像，
    并返回 float32 灰度图与对应真值内角点像素坐标 (N, 2)。
    """
    u = np.arange(img_w, dtype=np.float32)
    v = np.arange(img_h, dtype=np.float32)
    uu, vv = np.meshgrid(u, v)
    pts_px = np.stack([uu, vv], axis=-1).reshape(-1, 1, 2)
    undist_norm = cv2.undistortPoints(pts_px, K, dist).reshape(img_h, img_w, 2)

    R, _ = cv2.Rodrigues(np.asarray(rvec, dtype=np.float64))
    t = np.asarray(tvec, dtype=np.float64).reshape(3)
    n_c = R[:, 2]
    d_plane = float(np.dot(n_c, t))

    rx = undist_norm[:, :, 0].astype(np.float64)
    ry = undist_norm[:, :, 1].astype(np.float64)
    denom = n_c[0] * rx + n_c[1] * ry + n_c[2]
    valid = denom > 1e-6
    lam = np.where(valid, d_plane / np.where(valid, denom, 1.0), -1.0)
    valid &= lam > 0

    xc = lam * rx - t[0]
    yc = lam * ry - t[1]
    zc = lam - t[2]

    xw = R[0, 0] * xc + R[1, 0] * yc + R[2, 0] * zc
    yw = R[0, 1] * xc + R[1, 1] * yc + R[2, 1] * zc

    map_x = (TEX_U0 + xw * PX_PER_MM).astype(np.float32)
    map_y = (TEX_V0 + yw * PX_PER_MM).astype(np.float32)
    map_x = np.where(valid, map_x, -10.0).astype(np.float32)
    map_y = np.where(valid, map_y, -10.0).astype(np.float32)

    img_f = cv2.remap(
        TEX_IMG, map_x, map_y,
        interpolation=cv2.INTER_LINEAR,
        borderMode=cv2.BORDER_CONSTANT,
        borderValue=bg_val
    )
    img_f = cv2.GaussianBlur(img_f, (3, 3), 0.55)

    obj_pts = make_object_points()
    gt_pts, _ = cv2.projectPoints(obj_pts, np.asarray(rvec, dtype=np.float64), t, K, dist)
    gt_pts = gt_pts.reshape(-1, 2).astype(np.float32)
    return img_f, gt_pts


def generate_diverse_poses(n_views=18, centered_only=False):
    """生成多姿态（或居中退化姿态）标定板外参 (rvec, tvec)。"""
    poses = []
    cx_w, cy_w = (BOARD_W - 1) * SQUARE_MM * 0.5, (BOARD_H - 1) * SQUARE_MM * 0.5

    if centered_only:
        for _ in range(n_views):
            rx = math.radians(RNG.uniform(-5.5, 5.5))
            ry = math.radians(RNG.uniform(-5.5, 5.5))
            rz = math.radians(RNG.uniform(-8.0, 8.0))
            rvec = np.array([rx, ry, rz], dtype=np.float64)
            z = RNG.uniform(560.0, 680.0)
            R, _ = cv2.Rodrigues(rvec)
            center_cam = R @ np.array([cx_w, cy_w, 0.0])
            tvec = np.array([RNG.uniform(-45.0, 45.0) - center_cam[0],
                             RNG.uniform(-35.0, 35.0) - center_cam[1],
                             z - center_cam[2]], dtype=np.float64)
            poses.append((rvec, tvec))
        return poses

    grid_targets = [
        (0.0, 0.0), (-0.52, -0.45), (0.52, -0.45), (-0.52, 0.45), (0.52, 0.45),
        (-0.55, 0.0), (0.55, 0.0), (0.0, -0.48), (0.0, 0.48),
        (-0.35, -0.32), (0.35, -0.32), (-0.35, 0.32), (0.35, 0.32),
        (-0.20, 0.0), (0.20, 0.0), (0.0, -0.22), (0.0, 0.22), (0.05, 0.05),
    ]
    for i in range(n_views):
        gx, gy = grid_targets[i % len(grid_targets)]
        rx = math.radians(RNG.uniform(-30.0, 30.0))
        ry = math.radians(RNG.uniform(-30.0, 30.0))
        if abs(rx) + abs(ry) < math.radians(14.0):
            rx = math.radians(22.0 if i % 2 == 0 else -22.0)
        rz = math.radians(RNG.uniform(-22.0, 22.0))
        rvec = np.array([rx, ry, rz], dtype=np.float64)
        R, _ = cv2.Rodrigues(rvec)
        z = RNG.uniform(430.0, 580.0)
        target_xc = gx * 0.46 * (IMG_W / K_GT[0, 0]) * z
        target_yc = gy * 0.44 * (IMG_H / K_GT[1, 1]) * z
        center_cam = R @ np.array([cx_w, cy_w, 0.0])
        tvec = np.array([target_xc - center_cam[0],
                         target_yc - center_cam[1],
                         z - center_cam[2]], dtype=np.float64)

        obj_pts = make_object_points()
        proj, _ = cv2.projectPoints(obj_pts, rvec, tvec, K_GT, DIST_GT)
        proj = proj.reshape(-1, 2)
        if (proj[:, 0].min() < 32 or proj[:, 0].max() > IMG_W - 32 or
                proj[:, 1].min() < 32 or proj[:, 1].max() > IMG_H - 32):
            z += 90.0
            tvec = np.array([target_xc * 0.82 - center_cam[0],
                             target_yc * 0.82 - center_cam[1],
                             z - center_cam[2]], dtype=np.float64)
        poses.append((rvec, tvec))
    return poses


# ================== 退化模型 ==================
def degrade_clean(img_f):
    noisy = img_f + RNG.normal(0.0, 2.0, img_f.shape)
    return np.clip(noisy, 0, 255).astype(np.uint8)


def degrade_specular_vignette(img_f, gt_pts):
    """产线典型反光光斑（半透明漫反射眩光，未完全烧穿）+ 强单侧斜照 + 暗角"""
    h, w = img_f.shape
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    grad = 0.35 + 0.85 * (xx / w)
    dist2 = ((xx - w * 0.5) / (w * 0.62)) ** 2 + ((yy - h * 0.5) / (h * 0.62)) ** 2
    vig = np.clip(1.0 - 0.55 * dist2, 0.25, 1.0)
    out = img_f * grad * vig

    # 局部强反光晕（压低局部对比度但不完全抹平，常见于玻璃/亚克力/铝板标定板）
    cx, cy = gt_pts[len(gt_pts) // 3]
    glare = 135.0 * np.exp(-(((xx - cx) ** 2 + (yy - cy) ** 2) / (2.0 * 95.0 ** 2)))
    out = out + glare + RNG.normal(0.0, 3.5, img_f.shape)
    return np.clip(out, 0, 255).astype(np.uint8)


def degrade_low_contrast_blur(img_f):
    """低对比度 + 离焦模糊 + 传感器噪声"""
    blurred = cv2.GaussianBlur(img_f, (0, 0), sigmaX=2.4)
    low_c = 100.0 + (blurred - 128.0) * 0.22
    noisy = low_c + RNG.normal(0.0, 6.5, img_f.shape)
    return np.clip(noisy, 0, 255).astype(np.uint8)


def degrade_extreme_glare_fail(img_f, gt_pts):
    """极端饱和反光（测试失败样本时的最坏耗时保护）"""
    h, w = img_f.shape
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    cx, cy = gt_pts[len(gt_pts) // 2]
    glare = 240.0 * np.exp(-(((xx - cx) ** 2 + (yy - cy) ** 2) / (2.0 * 110.0 ** 2)))
    out = img_f * 0.7 + glare + RNG.normal(0.0, 4.0, img_f.shape)
    return np.clip(out, 0, 255).astype(np.uint8)


# ================== 两种角点检测方案 ==================
def detect_baseline(gray, pattern_size=(BOARD_W, BOARD_H)):
    """严格复现 CameraCalibrationOperator.cs 现行检测逻辑"""
    t0 = time.perf_counter()
    flags_fast = (cv2.CALIB_CB_ADAPTIVE_THRESH |
                  cv2.CALIB_CB_NORMALIZE_IMAGE |
                  cv2.CALIB_CB_FAST_CHECK)
    found, corners = cv2.findChessboardCorners(gray, pattern_size, flags_fast)
    if not found:
        flags_slow = cv2.CALIB_CB_ADAPTIVE_THRESH | cv2.CALIB_CB_NORMALIZE_IMAGE
        found, corners = cv2.findChessboardCorners(gray, pattern_size, flags_slow)
    if found and corners is not None and len(corners) > 0:
        criteria = (cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_MAX_ITER, 30, 0.001)
        corners = cv2.cornerSubPix(gray, corners, (11, 11), (-1, -1), criteria)
        dt = (time.perf_counter() - t0) * 1000.0
        return True, corners.reshape(-1, 2), dt
    dt = (time.perf_counter() - t0) * 1000.0
    return False, None, dt


def detect_improved_sb(gray, pattern_size=(BOARD_W, BOARD_H)):
    """工业改进方案：Radon 扇区鞍点检测 FindChessboardCornersSB + EXHAUSTIVE 回退"""
    t0 = time.perf_counter()
    flags_std = cv2.CALIB_CB_NORMALIZE_IMAGE | cv2.CALIB_CB_ACCURACY
    found, corners = cv2.findChessboardCornersSB(gray, pattern_size, flags_std)
    if not found:
        flags_ex = (cv2.CALIB_CB_NORMALIZE_IMAGE |
                    cv2.CALIB_CB_ACCURACY |
                    cv2.CALIB_CB_EXHAUSTIVE)
        found, corners = cv2.findChessboardCornersSB(gray, pattern_size, flags_ex)
    dt = (time.perf_counter() - t0) * 1000.0
    if found and corners is not None and len(corners) > 0:
        return True, corners.reshape(-1, 2), dt
    return False, None, dt


def corner_rmse_aligned(pred_pts, gt_pts):
    """处理棋盘格 180° 旋转对称后的顺序对齐并计算亚像素 RMSE (px)"""
    err_fwd = np.sqrt(np.mean(np.sum((pred_pts - gt_pts) ** 2, axis=1)))
    err_rev = np.sqrt(np.mean(np.sum((pred_pts[::-1] - gt_pts) ** 2, axis=1)))
    return float(min(err_fwd, err_rev))


# ================== 求解与评估指标 ==================
def compute_per_view_errors(obj_list, img_list, rvecs, tvecs, K, dist):
    errs = []
    for obj, img, rv, tv in zip(obj_list, img_list, rvecs, tvecs):
        proj, _ = cv2.projectPoints(obj, rv, tv, K, dist)
        proj = proj.reshape(-1, 2)
        diff = proj - img.reshape(-1, 2)
        errs.append(float(np.sqrt(np.mean(np.sum(diff ** 2, axis=1)))))
    return np.array(errs, dtype=np.float64)


def compute_full_fov_undistortion_error(K_est, dist_est, K_gt=K_GT, dist_gt=DIST_GT):
    xs = np.linspace(20, IMG_W - 20, 25, dtype=np.float64)
    ys = np.linspace(20, IMG_H - 20, 19, dtype=np.float64)
    xx, yy = np.meshgrid(xs, ys)
    grid_dist = np.stack([xx, yy], axis=-1).reshape(-1, 1, 2)

    norm_gt = cv2.undistortPoints(grid_dist, K_gt, dist_gt).reshape(-1, 2)
    norm_est = cv2.undistortPoints(grid_dist, K_est, dist_est).reshape(-1, 2)

    du = (norm_est[:, 0] - norm_gt[:, 0]) * K_gt[0, 0]
    dv = (norm_est[:, 1] - norm_gt[:, 1]) * K_gt[1, 1]
    radial_err = np.sqrt(du ** 2 + dv ** 2)
    return float(np.sqrt(np.mean(radial_err ** 2))), float(np.max(radial_err)), radial_err.reshape(19, 25)


def compute_calibration_health(img_pts_list, rvecs, std_intrinsics, K_est, img_w=IMG_W, img_h=IMG_H):
    grid = np.zeros((4, 4), dtype=int)
    for pts in img_pts_list:
        p = pts.reshape(-1, 2)
        gx = np.clip((p[:, 0] / img_w * 4).astype(int), 0, 3)
        gy = np.clip((p[:, 1] / img_h * 4).astype(int), 0, 3)
        for x, y in zip(gx, gy):
            grid[y, x] += 1
    coverage_ratio = float(np.count_nonzero(grid > 0) / 16.0)
    corners_covered = int(grid[0, 0] > 0) + int(grid[0, 3] > 0) + int(grid[3, 0] > 0) + int(grid[3, 3] > 0)

    tilts_deg = []
    for rv in rvecs:
        R, _ = cv2.Rodrigues(rv)
        nz = abs(float(R[2, 2]))
        tilt = math.degrees(math.acos(np.clip(nz, -1.0, 1.0)))
        tilts_deg.append(tilt)
    max_tilt = float(max(tilts_deg)) if tilts_deg else 0.0
    std_fx_rel = float(std_intrinsics[0, 0] / K_est[0, 0]) * 100.0

    healthy = (coverage_ratio >= 0.75) and (corners_covered >= 3) and (max_tilt >= 15.0) and (std_fx_rel <= 0.8)
    return {
        "coverage_ratio": coverage_ratio,
        "corners_covered": corners_covered,
        "max_tilt_deg": max_tilt,
        "std_fx_rel_pct": std_fx_rel,
        "healthy": healthy
    }


def solve_baseline(obj_list, img_list, min_samples=12):
    """严格复现 CameraCalibrationOperator.cs 的单轮 Mean*1.8 剔除 + CalibrationFlags.None"""
    t0 = time.perf_counter()
    criteria = (cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_MAX_ITER, 80, 1e-7)
    rms, K, dist, rvecs, tvecs = cv2.calibrateCamera(
        obj_list, img_list, (IMG_W, IMG_H), None, None, flags=0, criteria=criteria
    )
    errs = compute_per_view_errors(obj_list, img_list, rvecs, tvecs, K, dist)
    mean_err = float(np.mean(errs))
    thresh = max(0.60, mean_err * 1.8)
    keep = [i for i, e in enumerate(errs) if e <= thresh]
    rejected = [i for i, e in enumerate(errs) if e > thresh]

    if len(rejected) > 0 and len(keep) >= min_samples:
        obj_in = [obj_list[i] for i in keep]
        img_in = [img_list[i] for i in keep]
        rms, K, dist, rvecs, tvecs = cv2.calibrateCamera(
            obj_in, img_in, (IMG_W, IMG_H), None, None, flags=0, criteria=criteria
        )
        errs = compute_per_view_errors(obj_in, img_in, rvecs, tvecs, K, dist)
    else:
        keep = list(range(len(obj_list)))
        rejected = []

    dt = (time.perf_counter() - t0) * 1000.0
    mean_e, max_e = float(np.mean(errs)), float(np.max(errs))
    accepted = (len(keep) >= min_samples) and (mean_e <= 0.35) and (max_e <= 0.60)
    return {
        "K": K, "dist": dist.ravel(), "rvecs": rvecs, "tvecs": tvecs,
        "mean_err": mean_e, "max_err": max_e, "keep": keep, "rejected": rejected,
        "accepted": accepted, "time_ms": dt, "view_errors": errs
    }


def solve_improved(obj_list, img_list, min_samples=12, fix_k3=False):
    """
    工业改进求解器：
    1. 迭代 MAD 鲁棒离群视图剔除（克服 Mean*1.8 的 Masking 效应，最多 3 轮直至收敛）；
    2. calibrateCameraExtended 返回内参标准差用于不确定度门禁；
    3. 支持 FIX_K3 防边缘覆盖不足时的多项式翘尾。
    """
    t0 = time.perf_counter()
    criteria = (cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_MAX_ITER, 80, 1e-7)
    flags = cv2.CALIB_FIX_K3 if fix_k3 else 0

    active = list(range(len(obj_list)))
    rejected_all = []

    for _round in range(4):
        cur_obj = [obj_list[i] for i in active]
        cur_img = [img_list[i] for i in active]
        rms, K, dist, rvecs, tvecs, std_int, std_ext, per_view = cv2.calibrateCameraExtended(
            cur_obj, cur_img, (IMG_W, IMG_H), None, None, flags=flags, criteria=criteria
        )
        errs = compute_per_view_errors(cur_obj, cur_img, rvecs, tvecs, K, dist)
        med = float(np.median(errs))
        mad = float(np.median(np.abs(errs - med)))
        sigma_rob = 1.4826 * mad
        thresh = max(0.20, med + 3.0 * sigma_rob)

        # 若同时出现多个极端离群，优先剔除超出阈值最严重的，确保不跌破 min_samples
        bad_pairs = [(errs[idx_local], orig_idx) for idx_local, orig_idx in enumerate(active) if errs[idx_local] > thresh]
        if not bad_pairs:
            break
        bad_pairs.sort(reverse=True)
        max_can_drop = len(active) - min_samples
        if max_can_drop <= 0:
            break
        to_drop = {orig_idx for _, orig_idx in bad_pairs[:max_can_drop]}
        active = [orig_idx for orig_idx in active if orig_idx not in to_drop]
        rejected_all.extend(sorted(list(to_drop)))

    cur_obj = [obj_list[i] for i in active]
    cur_img = [img_list[i] for i in active]
    rms, K, dist, rvecs, tvecs, std_int, std_ext, per_view = cv2.calibrateCameraExtended(
        cur_obj, cur_img, (IMG_W, IMG_H), None, None, flags=flags, criteria=criteria
    )
    errs = compute_per_view_errors(cur_obj, cur_img, rvecs, tvecs, K, dist)
    health = compute_calibration_health(cur_img, rvecs, std_int, K)

    dt = (time.perf_counter() - t0) * 1000.0
    mean_e, max_e = float(np.mean(errs)), float(np.max(errs))
    accepted = (len(active) >= min_samples) and (mean_e <= 0.35) and (max_e <= 0.60) and health["healthy"]
    return {
        "K": K, "dist": dist.ravel(), "rvecs": rvecs, "tvecs": tvecs,
        "mean_err": mean_e, "max_err": max_e, "keep": active, "rejected": sorted(rejected_all),
        "accepted": accepted, "time_ms": dt, "view_errors": errs, "health": health,
        "std_int": std_int.ravel()
    }


def main():
    out_dir = os.path.dirname(os.path.abspath(__file__))
    summary = {}

    # ==========================================================
    # 实验 A: 角点检测端压力测试 (18 视角 × 3 退化场景 + 极端失败耗时)
    # ==========================================================
    poses_diverse = generate_diverse_poses(18, centered_only=False)
    base_renders = [render_board_view(rv, tv) for rv, tv in poses_diverse]

    scenarios_a = {
        "Clean": [degrade_clean(img) for img, _ in base_renders],
        "Specular+Vignette": [degrade_specular_vignette(img, gt) for img, gt in base_renders],
        "LowContrast+Blur": [degrade_low_contrast_blur(img) for img, _ in base_renders],
    }

    exp_a = {}
    sample_vis = {}
    for name, imgs in scenarios_a.items():
        b_ok, b_errs, b_ts = 0, [], []
        i_ok, i_errs, i_ts = 0, [], []
        for idx, (gray, (_, gt)) in enumerate(zip(imgs, base_renders)):
            ok_b, pts_b, dt_b = detect_baseline(gray)
            b_ts.append(dt_b)
            if ok_b:
                b_ok += 1
                b_errs.append(corner_rmse_aligned(pts_b, gt))

            ok_i, pts_i, dt_i = detect_improved_sb(gray)
            i_ts.append(dt_i)
            if ok_i:
                i_ok += 1
                i_errs.append(corner_rmse_aligned(pts_i, gt))

            if idx == 2 and name in ("Specular+Vignette", "LowContrast+Blur"):
                sample_vis[name] = (gray, ok_b, pts_b, ok_i, pts_i)

        exp_a[name] = {
            "baseline_detected": b_ok,
            "baseline_total": len(imgs),
            "baseline_rmse_px": float(np.mean(b_errs)) if b_errs else float("nan"),
            "baseline_ms": float(np.mean(b_ts)),
            "improved_detected": i_ok,
            "improved_total": len(imgs),
            "improved_rmse_px": float(np.mean(i_errs)) if i_errs else float("nan"),
            "improved_ms": float(np.mean(i_ts)),
        }

    # 额外测 3 张极端强反光失败图的单帧失败耗时（暴露经典检测器的组合爆炸卡死）
    fail_b_ms, fail_i_ms = [], []
    for idx in range(3):
        gray_fail = degrade_extreme_glare_fail(base_renders[idx][0], base_renders[idx][1])
        _, _, dt_b = detect_baseline(gray_fail)
        _, _, dt_i = detect_improved_sb(gray_fail)
        fail_b_ms.append(dt_b)
        fail_i_ms.append(dt_i)
    exp_a["ExtremeGlare_FailTime"] = {
        "baseline_fail_ms": float(np.mean(fail_b_ms)),
        "improved_fail_ms": float(np.mean(fail_i_ms)),
    }
    summary["exp_a_detection"] = exp_a

    # ==========================================================
    # 实验 B: 求解端鲁棒性测试 (15 正常图 + 3 级脏图引发 Masking 效应)
    # 脏图 2: 极端角点拉偏/重影 (~5.5px)
    # 脏图 7: 标定板弯翘/中等抖动 (~1.1px)
    # 脏图 13: 局部反光角点偏移 (~0.85px)
    # ==========================================================
    obj_pts = make_object_points()
    outlier_indices = {2, 7, 13}
    b_obj, b_img, b_orig_idx = [], [], []
    i_obj, i_img, i_orig_idx = [], [], []

    for idx, (img_f, _gt) in enumerate(base_renders):
        gray = degrade_clean(img_f)
        ok_b, pts_b, _ = detect_baseline(gray)
        ok_i, pts_i, _ = detect_improved_sb(gray)

        # 生成同一组确定性脏图扰动（真实模拟重影、弯翘、局部反光拉偏）
        noise_pert = np.zeros((BOARD_W * BOARD_H, 2), dtype=np.float32)
        if idx == 2:
            # 严重重影/局部误检
            noise_pert[:18] = np.array([6.5, -5.0], dtype=np.float32)
        elif idx == 7:
            # 标定板轻微弯曲/手持抖动 (产生 ~1.1px 级别非线性残差)
            noise_pert = RNG.normal(0.0, 0.95, (BOARD_W * BOARD_H, 2)).astype(np.float32)
        elif idx == 13:
            # 局部反光拉偏半边角点 (~0.85px 级别)
            noise_pert[:20] = np.array([1.25, -0.95], dtype=np.float32)

        if ok_b:
            b_obj.append(obj_pts)
            b_img.append((pts_b + noise_pert).reshape(-1, 1, 2).astype(np.float32))
            b_orig_idx.append(idx)
        if ok_i:
            i_obj.append(obj_pts)
            i_img.append((pts_i + noise_pert).reshape(-1, 1, 2).astype(np.float32))
            i_orig_idx.append(idx)

    res_b_base = solve_baseline(b_obj, b_img)
    res_b_imp = solve_improved(i_obj, i_img, fix_k3=False)

    fov_rmse_b, fov_max_b, fov_map_b = compute_full_fov_undistortion_error(res_b_base["K"], res_b_base["dist"])
    fov_rmse_i, fov_max_i, fov_map_i = compute_full_fov_undistortion_error(res_b_imp["K"], res_b_imp["dist"])

    summary["exp_b_outliers"] = {
        "injected_outliers": sorted(list(outlier_indices)),
        "baseline": {
            "detected_count": len(b_obj),
            "rejected_orig_indices": [b_orig_idx[k] for k in res_b_base["rejected"]],
            "mean_reproj_px": res_b_base["mean_err"],
            "max_reproj_px": res_b_base["max_err"],
            "fx_err_px": float(abs(res_b_base["K"][0, 0] - K_GT[0, 0])),
            "cx_err_px": float(abs(res_b_base["K"][0, 2] - K_GT[0, 2])),
            "fov_rmse_px": fov_rmse_b,
            "fov_max_px": fov_max_b,
            "solve_ms": res_b_base["time_ms"],
            "accepted": res_b_base["accepted"],
        },
        "improved": {
            "detected_count": len(i_obj),
            "rejected_orig_indices": [i_orig_idx[k] for k in res_b_imp["rejected"]],
            "mean_reproj_px": res_b_imp["mean_err"],
            "max_reproj_px": res_b_imp["max_err"],
            "fx_err_px": float(abs(res_b_imp["K"][0, 0] - K_GT[0, 0])),
            "cx_err_px": float(abs(res_b_imp["K"][0, 2] - K_GT[0, 2])),
            "fov_rmse_px": fov_rmse_i,
            "fov_max_px": fov_max_i,
            "solve_ms": res_b_imp["time_ms"],
            "accepted": res_b_imp["accepted"],
            "health": res_b_imp["health"],
        }
    }

    # ==========================================================
    # 实验 C: 居中无倾角覆盖不足 (假绿灯 + k3 翘尾外推爆炸)
    # ==========================================================
    poses_bad = generate_diverse_poses(15, centered_only=True)
    c_obj, c_img = [], []
    for rv, tv in poses_bad:
        img_f, _ = render_board_view(rv, tv)
        gray = degrade_clean(img_f)
        ok, pts, _ = detect_improved_sb(gray)
        if ok:
            c_obj.append(obj_pts)
            c_img.append(pts.reshape(-1, 1, 2).astype(np.float32))

    res_c_base = solve_baseline(c_obj, c_img)
    res_c_imp = solve_improved(c_obj, c_img, fix_k3=True)

    fov_rmse_cb, fov_max_cb, fov_map_cb = compute_full_fov_undistortion_error(res_c_base["K"], res_c_base["dist"])
    fov_rmse_ci, fov_max_ci, fov_map_ci = compute_full_fov_undistortion_error(res_c_imp["K"], res_c_imp["dist"])

    summary["exp_c_poor_coverage"] = {
        "baseline_free_k3": {
            "mean_reproj_px": res_c_base["mean_err"],
            "max_reproj_px": res_c_base["max_err"],
            "fx_err_px": float(abs(res_c_base["K"][0, 0] - K_GT[0, 0])),
            "k3_est": float(res_c_base["dist"][4]) if len(res_c_base["dist"]) > 4 else 0.0,
            "fov_rmse_px": fov_rmse_cb,
            "fov_max_px": fov_max_cb,
            "accepted_gate": res_c_base["accepted"],
        },
        "improved_fix_k3_health_gate": {
            "mean_reproj_px": res_c_imp["mean_err"],
            "max_reproj_px": res_c_imp["max_err"],
            "fx_err_px": float(abs(res_c_imp["K"][0, 0] - K_GT[0, 0])),
            "k3_est": float(res_c_imp["dist"][4]) if len(res_c_imp["dist"]) > 4 else 0.0,
            "fov_rmse_px": fov_rmse_ci,
            "fov_max_px": fov_max_ci,
            "accepted_gate": res_c_imp["accepted"],
            "health": res_c_imp["health"],
        }
    }

    with open(os.path.join(out_dir, "benchmark_metrics.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, indent=2, ensure_ascii=False)

    print(json.dumps(summary, indent=2, ensure_ascii=False))

    # ==========================================================
    # 绘制 2x3 综合对比图 comparison_results.png
    # ==========================================================
    fig, axes = plt.subplots(2, 3, figsize=(16.5, 9.8), dpi=140)
    fig.suptitle("CameraCalibrationOperator: Baseline vs. Industrial Improved Pipeline", fontsize=14, fontweight="bold", y=0.98)

    # Panel 1: Specular+Vignette 检测对比可视化
    ax = axes[0, 0]
    gray_sv, ok_b, pts_b, ok_i, pts_i = sample_vis["Specular+Vignette"]
    vis_sv = cv2.cvtColor(gray_sv, cv2.COLOR_GRAY2RGB)
    if ok_i and pts_i is not None:
        for p in pts_i:
            cv2.circle(vis_sv, (int(round(p[0])), int(round(p[1]))), 7, (0, 230, 110), 2)
    if ok_b and pts_b is not None:
        for p in pts_b:
            cv2.drawMarker(vis_sv, (int(round(p[0])), int(round(p[1]))), (255, 60, 60), cv2.MARKER_CROSS, 10, 2)
    ax.imshow(vis_sv)
    ax.set_title(f"Exp A1: Specular Glare + Vignette\nBaseline: {'OK' if ok_b else 'FAILED'} | SB: {'OK' if ok_i else 'FAILED'}", fontsize=10.5)
    ax.axis("off")

    # Panel 2: LowContrast+Blur 检测对比可视化
    ax = axes[0, 1]
    gray_lc, ok_b2, pts_b2, ok_i2, pts_i2 = sample_vis["LowContrast+Blur"]
    vis_lc = cv2.cvtColor(gray_lc, cv2.COLOR_GRAY2RGB)
    if ok_i2 and pts_i2 is not None:
        for p in pts_i2:
            cv2.circle(vis_lc, (int(round(p[0])), int(round(p[1]))), 7, (0, 230, 110), 2)
    if ok_b2 and pts_b2 is not None:
        for p in pts_b2:
            cv2.drawMarker(vis_lc, (int(round(p[0])), int(round(p[1]))), (255, 60, 60), cv2.MARKER_CROSS, 10, 2)
    ax.imshow(vis_lc)
    ax.set_title(
        f"Exp A2: Low Contrast + Defocus Blur\nRMSE: Baseline={exp_a['LowContrast+Blur']['baseline_rmse_px']:.3f}px vs SB={exp_a['LowContrast+Blur']['improved_rmse_px']:.3f}px",
        fontsize=10.2
    )
    ax.axis("off")

    # Panel 3: Exp A 检出率柱状图
    ax = axes[0, 2]
    sc_names = ["Clean", "Specular+Vignette", "LowContrast+Blur"]
    x = np.arange(len(sc_names))
    w = 0.34
    b_rates = [exp_a[s]["baseline_detected"] / exp_a[s]["baseline_total"] * 100.0 for s in sc_names]
    i_rates = [exp_a[s]["improved_detected"] / exp_a[s]["improved_total"] * 100.0 for s in sc_names]
    bars1 = ax.bar(x - w / 2, b_rates, w, label="Baseline (Classic)", color="#d9534f")
    bars2 = ax.bar(x + w / 2, i_rates, w, label="Improved (SB)", color="#2e8b57")
    for b in bars1 + bars2:
        h = b.get_height()
        ax.text(b.get_x() + b.get_width() / 2, h + 1.8, f"{h:.0f}%", ha="center", va="bottom", fontsize=9)
    ax.set_ylim(0, 116)
    ax.set_xticks(x)
    ax.set_xticklabels(sc_names, fontsize=9.2)
    ax.set_ylabel("Detection Rate (%)")
    ax.set_title("Exp A: Corner Detection Rate (18 Views)", fontsize=10.5)
    ax.legend(fontsize=8.5, loc="lower right")
    ax.grid(axis="y", linestyle="--", alpha=0.4)

    # Panel 4: Exp B 脏图污染下的全视场误差热图对比 (Baseline)
    vmax_b = max(float(fov_map_b.max()), float(fov_map_i.max()), 1.0)
    ax = axes[1, 0]
    im1 = ax.imshow(fov_map_b, cmap="inferno", vmin=0, vmax=vmax_b, aspect="auto")
    fig.colorbar(im1, ax=ax, fraction=0.046, pad=0.04, label="Residual Error (px)")
    ax.set_title(
        f"Exp B (3 Outliers): Baseline (Rejected {len(res_b_base['rejected'])}/3)\nFOV RMSE={fov_rmse_b:.2f}px, Max={fov_max_b:.2f}px (fx err={summary['exp_b_outliers']['baseline']['fx_err_px']:.2f}px)",
        fontsize=9.5
    )
    ax.set_xlabel("FOV Grid X")
    ax.set_ylabel("FOV Grid Y")

    # Panel 5: Exp B 脏图污染下的全视场误差热图对比 (Improved)
    ax = axes[1, 1]
    im2 = ax.imshow(fov_map_i, cmap="inferno", vmin=0, vmax=vmax_b, aspect="auto")
    fig.colorbar(im2, ax=ax, fraction=0.046, pad=0.04, label="Residual Error (px)")
    ax.set_title(
        f"Exp B (3 Outliers): Improved SB+MAD (Rejected {len(res_b_imp['rejected'])}/3)\nFOV RMSE={fov_rmse_i:.2f}px, Max={fov_max_i:.2f}px (fx err={summary['exp_b_outliers']['improved']['fx_err_px']:.2f}px)",
        fontsize=9.5
    )
    ax.set_xlabel("FOV Grid X")
    ax.set_ylabel("FOV Grid Y")

    # Panel 6: Exp C 覆盖不足“假绿灯”与四角外推对比 (对数刻度更直观)
    ax = axes[1, 2]
    metrics_c = ["Mean Reproj\n(In-Board)", "Full-FOV\nRMSE", "Full-FOV\nMax (Corners)"]
    xc = np.arange(len(metrics_c))
    vals_cb = [
        summary["exp_c_poor_coverage"]["baseline_free_k3"]["mean_reproj_px"],
        summary["exp_c_poor_coverage"]["baseline_free_k3"]["fov_rmse_px"],
        summary["exp_c_poor_coverage"]["baseline_free_k3"]["fov_max_px"],
    ]
    vals_ci = [
        summary["exp_c_poor_coverage"]["improved_fix_k3_health_gate"]["mean_reproj_px"],
        summary["exp_c_poor_coverage"]["improved_fix_k3_health_gate"]["fov_rmse_px"],
        summary["exp_c_poor_coverage"]["improved_fix_k3_health_gate"]["fov_max_px"],
    ]
    bc1 = ax.bar(xc - w / 2, vals_cb, w, label=f"Baseline Free k3 (Gate={'PASS!' if res_c_base['accepted'] else 'FAIL'})", color="#d9534f")
    bc2 = ax.bar(xc + w / 2, vals_ci, w, label=f"Improved FIX_K3 (Gate={'PASS' if res_c_imp['accepted'] else 'BLOCKED'})", color="#2e8b57")
    ax.set_yscale("log")
    ax.set_ylim(0.03, max(vals_cb) * 3.0)
    for b in bc1 + bc2:
        h = b.get_height()
        ax.text(b.get_x() + b.get_width() / 2, h * 1.15, f"{h:.2f}", ha="center", va="bottom", fontsize=8.5)
    ax.set_xticks(xc)
    ax.set_xticklabels(metrics_c, fontsize=9)
    ax.set_ylabel("Error (px, log scale)")
    ax.set_title("Exp C: Poor Coverage 'False Green' & Corner Explosion", fontsize=10)
    ax.legend(fontsize=8, loc="upper left")
    ax.grid(axis="y", linestyle="--", alpha=0.4)

    plt.tight_layout(rect=[0, 0, 1, 0.95])
    out_png = os.path.join(out_dir, "comparison_results.png")
    plt.savefig(out_png)
    plt.close(fig)
    print(f"Saved chart to {out_png}")


if __name__ == "__main__":
    main()
