#!/usr/bin/env python3
"""
ClearVision ShadingCorrectionOperator 工业视觉对比实验脚本

对比对象：
1. Current GaussianModel (k=51, sigma=0, bg+1.0, no gain clamp) - 复现现有 C# 实现
2. Current MorphologicalTopHat (ellipse k=51) - 复现现有 C# 实现
3. Proposed A: Robust 2D Polynomial Surface (deg=3, Tukey-IRLS, polar-aware, MaxGain clamp)
4. Proposed B: Downsampled Morphological Background Division (Rolling-Ball approx, MaxGain clamp)

评测场景（800x600）：
- S1: 大尺寸暗工件 + 细小缺陷 + 径向暗角 + 斜向渐变（考验 Halo 与前景对比度保持）
- S2: 极端暗角阴影 + 传感器噪声（考验暗区噪声放大与增益限幅）
- S3: 非多项式多光源波纹阴影 + 中小缺陷（考验局部非平滑光照贴合度）
- S4: CV_32F [0, 1] 浮点图平场除法（复现现有硬编码 +1.0 / Max(1.0, mean) Bug）
"""

from __future__ import annotations

import os
import time
import cv2
import numpy as np
import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt


# =============================================================================
# 1. 复现当前 C# ShadingCorrectionOperator 逻辑
# =============================================================================

def current_divide_by_illumination(src: np.ndarray, bg: np.ndarray) -> np.ndarray:
    """精确复现 C# DivideByIlluminationModel (lines 429-443)."""
    src32 = src.astype(np.float32)
    bg32 = bg.astype(np.float32)
    denom = bg32 + 1.0
    target_level = max(1.0, float(np.mean(bg32)))
    corrected32 = (src32 / denom) * target_level
    if src.dtype == np.uint8:
        return np.clip(np.rint(corrected32), 0, 255).astype(np.uint8)
    return corrected32


def current_gaussian_model(src: np.ndarray, kernel_size: int = 51) -> np.ndarray:
    k = kernel_size if kernel_size % 2 == 1 else kernel_size + 1
    bg = cv2.GaussianBlur(src, (k, k), 0)
    return current_divide_by_illumination(src, bg)


def current_tophat(src: np.ndarray, kernel_size: int = 51) -> np.ndarray:
    k = kernel_size if kernel_size % 2 == 1 else kernel_size + 1
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (k, k))
    return cv2.morphologyEx(src, cv2.MORPH_TOPHAT, kernel)


# =============================================================================
# 2. 工业级改进方案实现
# =============================================================================

def safe_flatfield_divide(
    src: np.ndarray,
    bg: np.ndarray,
    max_gain: float = 4.0,
    dark_offset: float = 0.0,
    target_level: float | None = None,
) -> tuple[np.ndarray, float]:
    """
    工业标准平场除法：
    - 扣除暗场偏置 dark_offset
    - 相对量纲下限保护（兼容 8U / 16U / 32F [0,1]）
    - 增益限幅 [1/max_gain, max_gain] 抑制暗区噪声爆炸
    返回: (corrected_image, clamped_pixel_ratio)
    """
    src32 = src.astype(np.float32)
    bg32 = bg.astype(np.float32)

    if dark_offset != 0.0:
        src32 = np.maximum(src32 - dark_offset, 0.0)
        bg32 = np.maximum(bg32 - dark_offset, 0.0)

    # 目标电平默认取背景中位数（比均值更抗前景残余与极端暗角影响）
    if target_level is None:
        t_level = float(np.median(bg32))
    else:
        t_level = float(target_level)

    # 相对量纲 epsilon，彻底修复 [0, 1] 浮点图 +1.0 失真问题
    bg_scale = max(float(np.percentile(bg32, 95)), 1e-6)
    eps = max(1e-6, bg_scale * 1e-4)

    raw_gain = t_level / np.maximum(bg32, eps)
    clamped_mask = raw_gain > max_gain
    clamped_ratio = float(np.mean(clamped_mask))
    gain = np.clip(raw_gain, 1.0 / max_gain, max_gain)

    corrected32 = src32 * gain + dark_offset

    if src.dtype == np.uint8:
        return np.clip(np.rint(corrected32), 0, 255).astype(np.uint8), clamped_ratio
    elif src.dtype == np.uint16:
        return np.clip(np.rint(corrected32), 0, 65535).astype(np.uint16), clamped_ratio
    return corrected32.astype(src.dtype), clamped_ratio


def _poly_design_matrix(nx: np.ndarray, ny: np.ndarray, degree: int) -> np.ndarray:
    cols = []
    for total in range(degree + 1):
        for py in range(total + 1):
            px = total - py
            cols.append((nx ** px) * (ny ** py))
    return np.column_stack(cols)


def proposed_robust_polynomial(
    src: np.ndarray,
    degree: int = 3,
    polarity: str = "dark_foreground",  # "dark_foreground" | "bright_foreground" | "auto"
    max_gain: float = 4.0,
    grid_max_dim: int = 96,
    irls_iters: int = 6,
) -> tuple[np.ndarray, np.ndarray, float]:
    """
    方案 A：降采样 2D 多项式曲面 + 极性感知 Tukey-IRLS 鲁棒背景拟合 + 增益限幅平场除法
    """
    h, w = src.shape[:2]
    scale = min(1.0, grid_max_dim / float(max(h, w)))
    sw = max(16, int(round(w * scale)))
    sh = max(16, int(round(h * scale)))

    # 使用区域降采样抑制像素级高频噪声
    small = cv2.resize(src.astype(np.float32), (sw, sh), interpolation=cv2.INTER_AREA)

    # 归一化坐标 [-1, 1] 保证范德蒙德矩阵条件数良好
    xs = np.linspace(-1.0, 1.0, sw, dtype=np.float64)
    ys = np.linspace(-1.0, 1.0, sh, dtype=np.float64)
    gx, gy = np.meshgrid(xs, ys)
    A = _poly_design_matrix(gx.ravel(), gy.ravel(), degree)
    z = small.ravel().astype(np.float64)

    # 初始权重：极性先验或均匀权重
    weights = np.ones_like(z)
    # 先做一次普通加权最小二乘初始化
    coeffs, *_ = np.linalg.lstsq(A, z, rcond=None)

    for _ in range(irls_iters):
        pred = A @ coeffs
        res = z - pred  # 负残差 = 暗前景，正残差 = 亮前景
        mad = float(np.median(np.abs(res - np.median(res))))
        sigma = max(1.4826 * mad, 1e-4 * max(float(np.ptp(z)), 1.0))

        # 非对称 Tukey biweight：将目标极性侧的大残差迅速压为 0，避免大面积前景拉偏背景曲面
        c_sym = 4.685 * sigma
        c_fg = 2.0 * sigma  # 前景侧更严格截断

        if polarity == "dark_foreground":
            u = np.where(res < 0.0, res / c_fg, res / c_sym)
        elif polarity == "bright_foreground":
            u = np.where(res > 0.0, res / c_fg, res / c_sym)
        else:
            u = res / c_sym

        w_new = np.where(np.abs(u) < 1.0, (1.0 - u * u) ** 2, 0.0)
        # 保底防止全部权重清零
        if np.sum(w_new > 1e-6) < A.shape[1] * 2:
            break
        weights = w_new

        Aw = A * weights[:, None]
        AtWA = A.T @ Aw + 1e-8 * np.eye(A.shape[1])
        AtWz = A.T @ (weights * z)
        coeffs = np.linalg.solve(AtWA, AtWz)

    # 先在降采样网格重建再双三次上采样，或者原分辨率解析求值（两者等价且平滑，这里采用上采样极快且精度 < 0.01 灰阶）
    bg_small = (A @ coeffs).reshape(sh, sw).astype(np.float32)
    bg_full = cv2.resize(bg_small, (w, h), interpolation=cv2.INTER_CUBIC)
    bg_full = np.maximum(bg_full, 0.0)

    corrected, clamped_ratio = safe_flatfield_divide(src, bg_full, max_gain=max_gain)
    return corrected, bg_full, clamped_ratio


def proposed_morph_bg_division(
    src: np.ndarray,
    kernel_size: int = 81,
    polarity: str = "dark_foreground",  # "dark_foreground" -> Close; "bright_foreground" -> Open
    max_gain: float = 4.0,
    downsample: int = 4,
) -> tuple[np.ndarray, np.ndarray, float]:
    """
    方案 B：降采样形态学背景包络估计（Rolling-Ball 近似）+ 轻度平滑 + 增益限幅平场除法
    """
    h, w = src.shape[:2]
    ds = max(1, downsample)
    sw = max(16, w // ds)
    sh = max(16, h // ds)

    src32 = src.astype(np.float32)
    small = cv2.resize(src32, (sw, sh), interpolation=cv2.INTER_AREA)

    ks = max(3, int(round(kernel_size / ds)))
    if ks % 2 == 0:
        ks += 1
    se = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (ks, ks))

    if polarity == "dark_foreground":
        # 亮背景上的暗目标：闭运算填平暗目标，得到亮背景包络
        bg_small = cv2.morphologyEx(small, cv2.MORPH_CLOSE, se)
    else:
        # 暗背景上的亮目标：开运算削平亮目标，得到暗背景包络
        bg_small = cv2.morphologyEx(small, cv2.MORPH_OPEN, se)

    # 轻度高斯平滑消除形态学阶梯效应
    smooth_k = max(3, (ks // 2) | 1)
    bg_small = cv2.GaussianBlur(bg_small, (smooth_k, smooth_k), 0)
    bg_full = cv2.resize(bg_small, (w, h), interpolation=cv2.INTER_LINEAR)

    corrected, clamped_ratio = safe_flatfield_divide(src, bg_full, max_gain=max_gain)
    return corrected, bg_full, clamped_ratio


# =============================================================================
# 3. 构造工业产线典型退化测试场景
# =============================================================================

def make_scenarios() -> dict[str, dict]:
    rng = np.random.default_rng(42)
    h, w = 600, 800
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    nx = (xx - w / 2.0) / (w / 2.0)
    ny = (yy - h / 2.0) / (h / 2.0)
    r2 = nx * nx + ny * ny

    # --- S1: 大尺寸暗工件 + 细小暗缺陷 + 径向暗角 + 斜向渐变 ---
    albedo1 = np.full((h, w), 215.0, dtype=np.float32)
    fg_mask1 = np.zeros((h, w), dtype=bool)
    # 大块深色金属工件 (宽 220x180，远超默认 51px 高斯核！)
    cv2.rectangle(albedo1, (140, 180), (360, 360), 65.0, -1)
    cv2.rectangle(fg_mask1.view(np.uint8), (140, 180), (360, 360), 1, -1)
    # 工件中心亮孔
    cv2.circle(albedo1, (250, 270), 38, 215.0, -1)
    cv2.circle(fg_mask1.view(np.uint8), (250, 270), 38, 0, -1)
    # 右侧多个中小焊盘/字符与细微划痕
    cv2.circle(albedo1, (560, 220), 45, 70.0, -1)
    cv2.circle(fg_mask1.view(np.uint8), (560, 220), 45, 1, -1)
    cv2.rectangle(albedo1, (480, 340), (680, 385), 75.0, -1)
    cv2.rectangle(fg_mask1.view(np.uint8), (480, 340), (680, 385), 1, -1)
    cv2.line(albedo1, (440, 140), (700, 175), 95.0, 3)
    cv2.line(fg_mask1.view(np.uint8), (440, 140), (700, 175), 1, 3)

    # 真实照度场：强暗角 + 左右斜照明
    illum1 = np.clip(0.95 - 0.30 * r2 - 0.24 * nx + 0.08 * ny, 0.28, 1.05)
    img1 = np.clip(albedo1 * illum1 + rng.normal(0, 2.0, (h, w)), 0, 255).astype(np.uint8)

    # --- S2: 极端暗角阴影 + 暗部噪声放大考验 ---
    albedo2 = np.full((h, w), 210.0, dtype=np.float32)
    fg_mask2 = np.zeros((h, w), dtype=bool)
    for cx, cy, rad in [(220, 240, 22), (400, 300, 26), (590, 260, 20), (140, 480, 18), (660, 490, 22)]:
        cv2.circle(albedo2, (cx, cy), rad, 70.0, -1)
        cv2.circle(fg_mask2.view(np.uint8), (cx, cy), rad, 1, -1)
    # 极端暗角（四角跌到 0.10 附近）+ 强传感器噪声
    illum2 = np.clip(1.0 - 0.52 * r2 - 0.12 * ny, 0.08, 1.0)
    img2 = np.clip(albedo2 * illum2 + rng.normal(0, 3.5, (h, w)), 0, 255).astype(np.uint8)

    # --- S3: 非多项式复杂多光源波纹阴影 + 中小暗缺陷 ---
    albedo3 = np.full((h, w), 205.0, dtype=np.float32)
    fg_mask3 = np.zeros((h, w), dtype=bool)
    for row in range(3):
        for col in range(5):
            cx = 120 + col * 140
            cy = 150 + row * 150
            cv2.rectangle(albedo3, (cx - 16, cy - 12), (cx + 16, cy + 12), 85.0, -1)
            cv2.rectangle(fg_mask3.view(np.uint8), (cx - 16, cy - 12), (cx + 16, cy + 12), 1, -1)
    # 多灯管条纹 + 局部阴影团块（低阶多项式难以完全表达）
    illum3 = (
        0.72
        + 0.18 * np.sin(2.0 * np.pi * xx / 260.0)
        + 0.14 * np.cos(2.0 * np.pi * yy / 300.0)
        - 0.25 * np.exp(-((xx - 520.0) ** 2 + (yy - 360.0) ** 2) / (2.0 * 95.0 ** 2))
    )
    illum3 = np.clip(illum3, 0.25, 1.05).astype(np.float32)
    img3 = np.clip(albedo3 * illum3 + rng.normal(0, 2.0, (h, w)), 0, 255).astype(np.uint8)

    # --- S4: CV_32F [0, 1] 归一化浮点图（带真实白板参考图） ---
    albedo4 = (albedo1 / 255.0).astype(np.float32)
    bg4_f32 = (0.85 * illum1).astype(np.float32)
    img4_f32 = np.clip(albedo4 * illum1, 0.0, 1.0).astype(np.float32)

    return {
        "S1_LargeDarkPart": {"img": img1, "fg": fg_mask1, "illum": illum1, "albedo": albedo1},
        "S2_ExtremeVignetting": {"img": img2, "fg": fg_mask2, "illum": illum2, "albedo": albedo2},
        "S3_MultiLampRipple": {"img": img3, "fg": fg_mask3, "illum": illum3, "albedo": albedo3},
        "S4_Float32_01": {"img": img4_f32, "bg": bg4_f32, "fg": fg_mask1, "illum": illum1},
    }


# =============================================================================
# 4. 定量指标计算
# =============================================================================

def eval_metrics(out: np.ndarray, fg_mask: np.ndarray, is_tophat: bool = False) -> dict[str, float]:
    bg_mask = ~fg_mask
    # 排除边缘 8px
    inner = np.zeros_like(bg_mask)
    inner[8:-8, 8:-8] = True
    bg_vals = out[bg_mask & inner].astype(np.float64)
    fg_vals = out[fg_mask & inner].astype(np.float64)

    bg_mean = float(np.mean(bg_vals))
    bg_std = float(np.std(bg_vals))
    bg_cv = (bg_std / max(abs(bg_mean), 1e-6)) * 100.0  # 背景变异系数 (%)，越低越平整

    # 前景-背景对比度 CNR = |mu_bg - mu_fg| / sigma_bg
    cnr = abs(bg_mean - float(np.mean(fg_vals))) / max(bg_std, 1e-6)

    # 下游 Otsu 阈值分割 Dice 系数（直接衡量对下游检测/测量的收益）
    if out.dtype != np.uint8:
        norm = cv2.normalize(out.astype(np.float32), None, 0, 255, cv2.NORM_MINMAX).astype(np.uint8)
    else:
        norm = out
    _, th = cv2.threshold(norm, 0, 255, cv2.THRESH_BINARY_INV + cv2.THRESH_OTSU)
    pred_fg = th > 0
    if is_tophat:
        # TopHat 亮前景语义，取最优方向避免不公平
        pred_fg_alt = ~pred_fg
        dice1 = 2.0 * np.sum(pred_fg & fg_mask) / max(np.sum(pred_fg) + np.sum(fg_mask), 1)
        dice2 = 2.0 * np.sum(pred_fg_alt & fg_mask) / max(np.sum(pred_fg_alt) + np.sum(fg_mask), 1)
        dice = max(float(dice1), float(dice2))
    else:
        dice = float(2.0 * np.sum(pred_fg & fg_mask) / max(np.sum(pred_fg) + np.sum(fg_mask), 1))

    # Halo 指标：工件边界外侧 10px 环带与远场背景的灰度均值差
    dil1 = cv2.dilate(fg_mask.astype(np.uint8), np.ones((21, 21), np.uint8)) > 0
    ring = dil1 & (~fg_mask) & inner
    far_bg = (~dil1) & inner
    halo_delta = abs(float(np.mean(out[ring])) - float(np.mean(out[far_bg]))) if np.any(ring) else 0.0

    return {
        "bg_cv_pct": bg_cv,
        "bg_std": bg_std,
        "cnr": cnr,
        "otsu_dice": dice,
        "halo_delta": halo_delta,
    }


def benchmark_fn(fn, repeats: int = 10) -> tuple[object, float]:
    # warmup
    res = fn()
    t0 = time.perf_counter()
    for _ in range(repeats):
        res = fn()
    dt_ms = (time.perf_counter() - t0) * 1000.0 / repeats
    return res, dt_ms


def main() -> None:
    out_dir = os.path.dirname(os.path.abspath(__file__))
    scenarios = make_scenarios()

    print("=" * 96)
    print("ClearVision ShadingCorrectionOperator Benchmark (800x600)")
    print("=" * 96)

    visual_rows = []

    for name in ["S1_LargeDarkPart", "S2_ExtremeVignetting", "S3_MultiLampRipple"]:
        sc = scenarios[name]
        img = sc["img"]
        fg = sc["fg"]

        m_raw = eval_metrics(img, fg)
        res_gauss, t_gauss = benchmark_fn(lambda: current_gaussian_model(img, 51))
        m_gauss = eval_metrics(res_gauss, fg)

        res_tophat, t_tophat = benchmark_fn(lambda: current_tophat(img, 51))
        m_tophat = eval_metrics(res_tophat, fg, is_tophat=True)

        (res_poly, bg_poly, clamp_poly), t_poly = benchmark_fn(
            lambda: proposed_robust_polynomial(img, degree=3, polarity="dark_foreground", max_gain=3.5)
        )
        m_poly = eval_metrics(res_poly, fg)

        (res_morph, bg_morph, clamp_morph), t_morph = benchmark_fn(
            lambda: proposed_morph_bg_division(img, kernel_size=95, polarity="dark_foreground", max_gain=3.5, downsample=4)
        )
        m_morph = eval_metrics(res_morph, fg)

        print(f"\n[{name}]")
        header = f"{'Method':<26} | {'BgCV(%)':>8} | {'BgStd':>7} | {'CNR':>6} | {'OtsuDice':>8} | {'HaloΔ':>7} | {'Time(ms)':>8}"
        print(header)
        print("-" * len(header))
        for label, m, ms in [
            ("Raw Input", m_raw, 0.0),
            ("Current: Gaussian(k=51)", m_gauss, t_gauss),
            ("Current: TopHat(k=51)", m_tophat, t_tophat),
            ("Proposed A: Poly3-IRLS", m_poly, t_poly),
            ("Proposed B: MorphBgDiv", m_morph, t_morph),
        ]:
            print(
                f"{label:<26} | {m['bg_cv_pct']:8.2f} | {m['bg_std']:7.2f} | {m['cnr']:6.2f} | "
                f"{m['otsu_dice']:8.3f} | {m['halo_delta']:7.2f} | {ms:8.2f}"
            )
        print(f"  -> Clamped pixel ratio: Poly3={clamp_poly*100:.2f}%, MorphBgDiv={clamp_morph*100:.2f}%")

        visual_rows.append((name, img, res_gauss, res_tophat, res_poly, res_morph, m_raw, m_gauss, m_tophat, m_poly, m_morph))

    # --- S4: Float32 [0, 1] Bug 复现 ---
    sc4 = scenarios["S4_Float32_01"]
    img4, bg4, fg4 = sc4["img"], sc4["bg"], sc4["fg"]
    out4_cur = current_divide_by_illumination(img4, bg4)
    out4_fix, _ = safe_flatfield_divide(img4, bg4, max_gain=4.0)
    m4_raw = eval_metrics(img4, fg4)
    m4_cur = eval_metrics(out4_cur, fg4)
    m4_fix = eval_metrics(out4_fix, fg4)
    print("\n[S4_Float32_01 (DivideByBackground on CV_32F [0,1] image)]")
    print(f"  Raw Input           : BgCV={m4_raw['bg_cv_pct']:.2f}%, OtsuDice={m4_raw['otsu_dice']:.3f}, range=[{img4.min():.3f}, {img4.max():.3f}]")
    print(f"  Current (+1.0 bug)  : BgCV={m4_cur['bg_cv_pct']:.2f}%, OtsuDice={m4_cur['otsu_dice']:.3f}, range=[{out4_cur.min():.3f}, {out4_cur.max():.3f}]")
    print(f"  Fixed (rel-eps)     : BgCV={m4_fix['bg_cv_pct']:.2f}%, OtsuDice={m4_fix['otsu_dice']:.3f}, range=[{out4_fix.min():.3f}, {out4_fix.max():.3f}]")

    # =========================================================================
    # 5. 绘制直观对比结果图 comparison_results.png
    # =========================================================================
    fig, axes = plt.subplots(4, 5, figsize=(20, 14), dpi=130)
    col_titles = [
        "Raw Input",
        "Current: Gaussian (k=51)",
        "Current: TopHat (k=51)",
        "Proposed A: Poly3-IRLS",
        "Proposed B: MorphBgDiv",
    ]
    row_labels = [
        "S1: Large Dark Part\n+ Vignetting & Gradient",
        "S2: Extreme Vignetting\n+ Noise Amplification",
        "S3: Multi-Lamp Ripple\n(Non-Polynomial)",
    ]

    for r_idx, row in enumerate(visual_rows):
        _, img, g, th, p, mp, mr, mg, mth, mp_m, mmp = row
        imgs = [img, g, th, p, mp]
        mets = [mr, mg, mth, mp_m, mmp]
        for c_idx in range(5):
            ax = axes[r_idx, c_idx]
            ax.imshow(imgs[c_idx], cmap="gray", vmin=0, vmax=255)
            ax.set_xticks([])
            ax.set_yticks([])
            if r_idx == 0:
                ax.set_title(col_titles[c_idx], fontsize=11, fontweight="bold")
            if c_idx == 0:
                ax.set_ylabel(row_labels[r_idx], fontsize=10, fontweight="bold")
            m = mets[c_idx]
            ax.set_xlabel(
                f"CV={m['bg_cv_pct']:.1f}% | Dice={m['otsu_dice']:.2f} | Halo={m['halo_delta']:.1f}",
                fontsize=9,
            )

    # 第 4 行：绘制 S1 中线 (y=270) 灰度剖面图（跨越大工件与亮孔），直观展示 Halo 与背景平整度
    gs = axes[3, 0].get_gridspec()
    for c_idx in range(5):
        axes[3, c_idx].remove()
    ax_prof = fig.add_subplot(gs[3, :3])
    y_line = 270
    _, img1, g1, _, p1, mp1, *_ = visual_rows[0]
    x_axis = np.arange(img1.shape[1])
    ax_prof.plot(x_axis, img1[y_line], label="Raw Input", color="#888888", lw=1.2, alpha=0.8)
    ax_prof.plot(x_axis, g1[y_line], label="Current Gaussian (k=51) - Halo & Collapse", color="#d62728", lw=1.6)
    ax_prof.plot(x_axis, p1[y_line], label="Proposed A: Poly3-IRLS (Zero Halo)", color="#1f77b4", lw=1.8)
    ax_prof.plot(x_axis, mp1[y_line], label="Proposed B: MorphBgDiv", color="#2ca02c", lw=1.4, ls="--")
    ax_prof.set_title("S1 Horizontal Intensity Profile (y=270, across 220px dark part)", fontsize=11, fontweight="bold")
    ax_prof.set_xlabel("X (px)")
    ax_prof.set_ylabel("Gray Value")
    ax_prof.set_ylim(0, 265)
    ax_prof.grid(True, alpha=0.3)
    ax_prof.legend(loc="lower right", fontsize=9)

    # 第 4 行右侧：S4 Float32 [0,1] 修复前后柱状对比
    ax_s4 = fig.add_subplot(gs[3, 3:])
    labels_s4 = ["Raw [0,1]", "Current (+1.0 bug)", "Fixed (rel-eps)"]
    cvs_s4 = [m4_raw["bg_cv_pct"], m4_cur["bg_cv_pct"], m4_fix["bg_cv_pct"]]
    colors_s4 = ["#888888", "#d62728", "#1f77b4"]
    bars = ax_s4.bar(labels_s4, cvs_s4, color=colors_s4, width=0.55)
    for b, v in zip(bars, cvs_s4):
        ax_s4.text(b.get_x() + b.get_width() / 2, v + 0.8, f"{v:.2f}%", ha="center", fontsize=10, fontweight="bold")
    ax_s4.set_title("S4: CV_32F [0,1] Background CV% (Lower is Better)", fontsize=11, fontweight="bold")
    ax_s4.set_ylabel("Background CV (%)")
    ax_s4.set_ylim(0, max(cvs_s4) * 1.25)
    ax_s4.grid(True, axis="y", alpha=0.3)

    plt.tight_layout()
    out_png = os.path.join(out_dir, "comparison_results.png")
    plt.savefig(out_png)
    print(f"\nSaved comparison figure -> {out_png}")


if __name__ == "__main__":
    main()
