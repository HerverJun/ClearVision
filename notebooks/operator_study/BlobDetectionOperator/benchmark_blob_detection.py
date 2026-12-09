"""
ClearVision BlobDetectionOperator 工业级对比基准实验
对比现行实现（Global Otsu + 8连通 + 轴对齐矩形度）与工业界经典改进方案：
  1. HALCON dyn_threshold 风格局部动态背景差分阈值（解决光照不均、微小占比缺陷、OK良品图误报）
  2. Distance Transform + 局部峰值种子 Watershed（解决粘连目标拆分）
  3. MinAreaRect 旋转不变矩形度 + 像素面积一致化（解决旋转来料 Rectangularity 暴跌）
"""

from __future__ import annotations

import math
import time
from dataclasses import dataclass
from pathlib import Path
from typing import List, Optional, Tuple

import cv2
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np


@dataclass
class BlobResult:
    cx: float
    cy: float
    area: int
    rect_aabb: float
    rect_obb: float
    circularity: float
    bbox: Tuple[int, int, int, int]
    contour: np.ndarray


def compute_circularity_current(contour: np.ndarray, contour_area: float) -> float:
    perim = max(1e-6, cv2.arcLength(contour, True))
    if len(contour) >= 12:
        eps = max(1.0, perim * 0.002)
        approx = cv2.approxPolyDP(contour, eps, True)
        if len(approx) >= 3:
            perim = max(1e-6, cv2.arcLength(approx, True))
    val = 4.0 * math.pi * contour_area / (perim * perim)
    return float(np.clip(val, 0.0, 1.0)) if np.isfinite(val) else 0.0


def extract_blobs_from_cc(
    labels: np.ndarray,
    num_labels: int,
    stats: Optional[np.ndarray],
    centroids: Optional[np.ndarray],
    min_area: int,
    max_area: int,
    exclude_border: bool = False,
) -> List[BlobResult]:
    h, w = labels.shape
    results: List[BlobResult] = []
    for lbl in range(1, num_labels):
        if stats is not None and centroids is not None:
            area = int(stats[lbl, cv2.CC_STAT_AREA])
            if area < min_area or area > max_area:
                continue
            x0 = int(stats[lbl, cv2.CC_STAT_LEFT])
            y0 = int(stats[lbl, cv2.CC_STAT_TOP])
            bw = int(stats[lbl, cv2.CC_STAT_WIDTH])
            bh = int(stats[lbl, cv2.CC_STAT_HEIGHT])
            cx = float(centroids[lbl, 0])
            cy = float(centroids[lbl, 1])
        else:
            ys, xs = np.where(labels == lbl)
            area = int(len(xs))
            if area < min_area or area > max_area:
                continue
            x0, x1 = int(xs.min()), int(xs.max())
            y0, y1 = int(ys.min()), int(ys.max())
            bw, bh = x1 - x0 + 1, y1 - y0 + 1
            cx, cy = float(xs.mean()), float(ys.mean())

        if bw <= 0 or bh <= 0:
            continue
        if exclude_border and (x0 == 0 or y0 == 0 or (x0 + bw) >= w or (y0 + bh) >= h):
            continue

        roi = (labels[y0 : y0 + bh, x0 : x0 + bw] == lbl).astype(np.uint8) * 255
        contours, _ = cv2.findContours(roi, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
        if not contours:
            continue
        cnt = max(contours, key=cv2.contourArea)
        if len(cnt) < 3:
            continue
        cnt_area = abs(cv2.contourArea(cnt))
        rect_aabb = float(cnt_area / (bw * bh)) if bw * bh > 0 else 0.0
        (_, (rw, rh), _) = cv2.minAreaRect(cnt)
        obb_area = max(1.0, float(rw * rh))
        rect_obb = float(min(1.0, area / obb_area))
        circ = compute_circularity_current(cnt, cnt_area)
        cnt_global = cnt + np.array([[[x0, y0]]], dtype=np.int32)
        results.append(
            BlobResult(
                cx=cx,
                cy=cy,
                area=area,
                rect_aabb=rect_aabb,
                rect_obb=rect_obb,
                circularity=circ,
                bbox=(x0, y0, bw, bh),
                contour=cnt_global,
            )
        )
    return results


def run_current_otsu(
    gray: np.ndarray,
    detect_dark: bool,
    min_area: int = 30,
    max_area: int = 100000,
) -> Tuple[List[BlobResult], np.ndarray, float, int]:
    t0 = time.perf_counter()
    if gray.max() == gray.min():
        binary = np.zeros_like(gray, dtype=np.uint8)
    else:
        flag = cv2.THRESH_BINARY_INV if detect_dark else cv2.THRESH_BINARY
        _, binary = cv2.threshold(gray, 0, 255, flag | cv2.THRESH_OTSU)
    num_labels, labels, stats, centroids = cv2.connectedComponentsWithStats(binary, connectivity=8)
    blobs = extract_blobs_from_cc(labels, num_labels, stats, centroids, min_area, max_area, exclude_border=False)
    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    return blobs, binary, elapsed_ms, num_labels - 1


def run_dynamic_threshold(
    gray: np.ndarray,
    detect_dark: bool,
    bg_kernel: int = 51,
    offset: float = 18.0,
    morph_open: int = 3,
    min_area: int = 30,
    max_area: int = 100000,
    exclude_border: bool = True,
) -> Tuple[List[BlobResult], np.ndarray, float, int]:
    t0 = time.perf_counter()
    k = bg_kernel | 1
    bg = cv2.GaussianBlur(gray.astype(np.float32), (k, k), 0)
    diff = (bg - gray.astype(np.float32)) if detect_dark else (gray.astype(np.float32) - bg)
    binary = (diff > offset).astype(np.uint8) * 255
    if morph_open >= 3:
        se = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (morph_open, morph_open))
        binary = cv2.morphologyEx(binary, cv2.MORPH_OPEN, se)
    num_labels, labels, stats, centroids = cv2.connectedComponentsWithStats(binary, connectivity=8)
    blobs = extract_blobs_from_cc(labels, num_labels, stats, centroids, min_area, max_area, exclude_border=exclude_border)
    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    return blobs, binary, elapsed_ms, num_labels - 1


def run_dynamic_watershed(
    gray: np.ndarray,
    detect_dark: bool,
    bg_kernel: int = 111,
    offset: float = 25.0,
    min_peak_dist: int = 23,
    min_dist_ratio: float = 0.45,
    min_area: int = 200,
    max_area: int = 50000,
) -> Tuple[List[BlobResult], np.ndarray, float]:
    t0 = time.perf_counter()
    k = bg_kernel | 1
    bg = cv2.GaussianBlur(gray.astype(np.float32), (k, k), 0)
    diff = (bg - gray.astype(np.float32)) if detect_dark else (gray.astype(np.float32) - bg)
    binary = (diff > offset).astype(np.uint8) * 255
    se = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3))
    binary = cv2.morphologyEx(binary, cv2.MORPH_OPEN, se)

    # Distance Transform + 局部极大值种子
    dist = cv2.distanceTransform(binary, cv2.DIST_L2, 5)
    dist_smooth = cv2.GaussianBlur(dist, (5, 5), 1.0)
    dilate_k = (min_peak_dist | 1)
    se_peak = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (dilate_k, dilate_k))
    local_max = cv2.dilate(dist_smooth, se_peak)
    max_dist = float(dist_smooth.max())
    if max_dist > 1e-3:
        peaks = (dist_smooth >= local_max - 1e-6) & (dist_smooth > max_dist * min_dist_ratio) & (binary > 0)
    else:
        peaks = np.zeros_like(binary, dtype=bool)

    _, markers = cv2.connectedComponents(peaks.astype(np.uint8))
    markers = markers + 1
    unknown = (binary > 0) & (~peaks)
    markers[unknown] = 0

    topo_u8 = cv2.normalize(max_dist - dist_smooth, None, 0, 255, cv2.NORM_MINMAX).astype(np.uint8)
    topo_bgr = cv2.cvtColor(topo_u8, cv2.COLOR_GRAY2BGR)
    cv2.watershed(topo_bgr, markers)

    ws_labels = np.where((markers >= 2) & (binary > 0), markers - 1, 0).astype(np.int32)
    num_ws = int(ws_labels.max()) + 1
    blobs = extract_blobs_from_cc(ws_labels, num_ws, None, None, min_area, max_area, exclude_border=True)
    ws_vis = (ws_labels > 0).astype(np.uint8) * 255
    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    return blobs, ws_vis, elapsed_ms


def match_detections(
    blobs: List[BlobResult], gt_centers: List[Tuple[float, float]], tol: float = 15.0
) -> Tuple[int, int, int]:
    matched_gt = set()
    tp = 0
    fp = 0
    for b in blobs:
        best_idx = -1
        best_d = 1e9
        for i, (gx, gy) in enumerate(gt_centers):
            if i in matched_gt:
                continue
            d = math.hypot(b.cx - gx, b.cy - gy)
            if d < best_d:
                best_d = d
                best_idx = i
        if best_idx >= 0 and best_d <= tol:
            matched_gt.add(best_idx)
            tp += 1
        else:
            fp += 1
    fn = len(gt_centers) - tp
    return tp, fp, fn


def make_scene1_uneven_small_defects(rng: np.random.Generator) -> Tuple[np.ndarray, List[Tuple[float, float]]]:
    h, w = 480, 640
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    bg = 75.0 + 115.0 * (xx / w) + 25.0 * np.exp(-(((xx - 470) ** 2 + (yy - 140) ** 2) / (2 * 85.0**2)))
    img = bg.copy()
    gt = [
        (95, 110, 5),
        (165, 290, 7),
        (240, 150, 4),
        (310, 360, 6),
        (390, 210, 8),
        (460, 330, 5),
        (520, 125, 6),
        (560, 390, 7),
    ]
    for cx, cy, r in gt:
        cv2.circle(img, (cx, cy), r, float(bg[cy, cx] - 42.0), -1, lineType=cv2.LINE_AA)
    img += rng.normal(0.0, 3.5, size=(h, w)).astype(np.float32)
    return np.clip(img, 0, 255).astype(np.uint8), [(float(x), float(y)) for x, y, _ in gt]


def make_scene2_ok_good_part(rng: np.random.Generator) -> np.ndarray:
    h, w = 480, 640
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    dist2 = ((xx - w / 2.0) / (w / 2.0)) ** 2 + ((yy - h / 2.0) / (h / 2.0)) ** 2
    img = 165.0 - 22.0 * dist2 + rng.normal(0.0, 4.0, size=(h, w)).astype(np.float32)
    return np.clip(img, 0, 255).astype(np.uint8)


def make_scene3_touching_parts(rng: np.random.Generator) -> Tuple[np.ndarray, List[Tuple[float, float]]]:
    h, w = 480, 640
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    img = 45.0 + 35.0 * (xx / w)
    circles = [
        (120, 130, 24),
        (164, 134, 24),
        (150, 320, 24),
        (182, 354, 24),
        (360, 160, 24),
        (404, 162, 24),
        (382, 200, 24),
        (275, 255, 23),
        (520, 130, 23),
        (530, 260, 24),
        (470, 375, 24),
        (315, 390, 23),
    ]
    for cx, cy, r in circles:
        mask = ((xx - cx) ** 2 + (yy - cy) ** 2) <= r**2
        img[mask] = np.maximum(img[mask], 185.0 + 20.0 * (xx[mask] / w))
    img = cv2.GaussianBlur(img, (3, 3), 0.7)
    img += rng.normal(0.0, 3.0, size=(h, w)).astype(np.float32)
    return np.clip(img, 0, 255).astype(np.uint8), [(float(x), float(y)) for x, y, _ in circles]


def make_scene4_rotated_rects(rng: np.random.Generator) -> Tuple[np.ndarray, List[float]]:
    h, w = 360, 640
    img = np.full((h, w), 40.0, dtype=np.float32)
    angles = [0.0, 15.0, 30.0, 45.0, 60.0, 75.0]
    centers = [(95, 110), (295, 110), (495, 110), (95, 255), (295, 255), (495, 255)]
    for (cx, cy), ang in zip(centers, angles):
        box = cv2.boxPoints(((cx, cy), (64.0, 28.0), ang))
        cv2.fillConvexPoly(img, np.int32(np.round(box)), 215.0)
    img += rng.normal(0.0, 2.0, size=(h, w)).astype(np.float32)
    return np.clip(img, 0, 255).astype(np.uint8), angles


def draw_overlay(gray: np.ndarray, blobs: List[BlobResult], color=(0, 255, 0), show_rect=False) -> np.ndarray:
    vis = cv2.cvtColor(gray, cv2.COLOR_GRAY2RGB)
    for b in blobs:
        cv2.drawContours(vis, [b.contour], -1, color, 2)
        cv2.circle(vis, (int(round(b.cx)), int(round(b.cy))), 3, (255, 60, 60), -1)
        if show_rect:
            cv2.putText(
                vis,
                f"A:{b.rect_aabb:.2f}|O:{b.rect_obb:.2f}",
                (max(2, b.bbox[0] - 12), max(16, b.bbox[1] - 5)),
                cv2.FONT_HERSHEY_SIMPLEX,
                0.38,
                (255, 230, 0),
                1,
                cv2.LINE_AA,
            )
    return vis


def main() -> None:
    rng = np.random.default_rng(20261209)
    out_dir = Path("notebooks/operator_study/BlobDetectionOperator")
    out_dir.mkdir(parents=True, exist_ok=True)

    # 预热一次
    _ = run_current_otsu(np.zeros((64, 64), dtype=np.uint8), False)

    # Scene 1: 光照不均 + 极小占比暗缺陷
    s1_img, s1_gt = make_scene1_uneven_small_defects(rng)
    s1_otsu, _, s1_otsu_ms, s1_otsu_raw = run_current_otsu(s1_img, detect_dark=True, min_area=30, max_area=5000)
    s1_dyn, _, s1_dyn_ms, s1_dyn_raw = run_dynamic_threshold(s1_img, detect_dark=True, bg_kernel=51, offset=18.0, min_area=30, max_area=5000)
    s1_otsu_m = match_detections(s1_otsu, s1_gt)
    s1_dyn_m = match_detections(s1_dyn, s1_gt)

    # Scene 2: OK 良品图（GT=0）
    s2_img = make_scene2_ok_good_part(rng)
    s2_otsu, _, s2_otsu_ms, s2_otsu_raw = run_current_otsu(s2_img, detect_dark=True, min_area=30, max_area=100000)
    s2_dyn, _, s2_dyn_ms, s2_dyn_raw = run_dynamic_threshold(s2_img, detect_dark=True, bg_kernel=51, offset=18.0, min_area=30, max_area=100000)

    # Scene 3: 粘连亮圆零件（GT=12）
    s3_img, s3_gt = make_scene3_touching_parts(rng)
    s3_otsu, _, s3_otsu_ms, _ = run_current_otsu(s3_img, detect_dark=False, min_area=200, max_area=50000)
    s3_ws, _, s3_ws_ms = run_dynamic_watershed(s3_img, detect_dark=False, bg_kernel=111, offset=25.0, min_peak_dist=23, min_dist_ratio=0.45, min_area=200, max_area=50000)
    s3_otsu_m = match_detections(s3_otsu, s3_gt, tol=16.0)
    s3_ws_m = match_detections(s3_ws, s3_gt, tol=16.0)

    # Scene 4: 旋转矩形芯片的矩形度稳定性
    s4_img, _ = make_scene4_rotated_rects(rng)
    s4_blobs, _, _, _ = run_current_otsu(s4_img, detect_dark=False, min_area=200, max_area=50000)
    aabb_vals = [b.rect_aabb for b in s4_blobs]
    obb_vals = [b.rect_obb for b in s4_blobs]
    aabb_pass85 = sum(v >= 0.85 for v in aabb_vals)
    obb_pass85 = sum(v >= 0.85 for v in obb_vals)

    print("=== BENCHMARK SUMMARY ===")
    print(f"[S1 Uneven+SmallDefects GT=8]  Current Otsu: TP={s1_otsu_m[0]} FP={s1_otsu_m[1]} FN={s1_otsu_m[2]} rawCC={s1_otsu_raw} ({s1_otsu_ms:.2f} ms) | DynThresh: TP={s1_dyn_m[0]} FP={s1_dyn_m[1]} FN={s1_dyn_m[2]} rawCC={s1_dyn_raw} ({s1_dyn_ms:.2f} ms)")
    print(f"[S2 GoodPart OK GT=0]          Current Otsu: FP={len(s2_otsu)} rawCC={s2_otsu_raw} ({s2_otsu_ms:.2f} ms) | DynThresh: FP={len(s2_dyn)} rawCC={s2_dyn_raw} ({s2_dyn_ms:.2f} ms)")
    print(f"[S3 TouchingParts GT=12]       Current Otsu: Count={len(s3_otsu)} TP={s3_otsu_m[0]} FP={s3_otsu_m[1]} FN={s3_otsu_m[2]} ({s3_otsu_ms:.2f} ms) | Dyn+Watershed: Count={len(s3_ws)} TP={s3_ws_m[0]} FP={s3_ws_m[1]} FN={s3_ws_m[2]} ({s3_ws_ms:.2f} ms)")
    print(
        f"[S4 RotatedRects 0-75deg GT=6] Current AABB Rect: mean={np.mean(aabb_vals):.3f} min={np.min(aabb_vals):.3f} std={np.std(aabb_vals):.3f} pass(>=0.85)={aabb_pass85}/6 | "
        f"OBB MinAreaRect: mean={np.mean(obb_vals):.3f} min={np.min(obb_vals):.3f} std={np.std(obb_vals):.3f} pass(>=0.85)={obb_pass85}/6"
    )

    # 绘制 4x2 直观对比图
    fig, axes = plt.subplots(4, 2, figsize=(13, 16), dpi=130)
    fig.suptitle("ClearVision BlobDetectionOperator: Current (Global Otsu / AABB) vs Industrial Upgrade", fontsize=14, fontweight="bold", y=0.995)

    panels = [
        (
            draw_overlay(s1_img, s1_otsu, (255, 80, 80)),
            f"S1 Current Otsu: TP={s1_otsu_m[0]}/8, FP={s1_otsu_m[1]}, rawCC={s1_otsu_raw} ({s1_otsu_ms:.1f} ms)",
            draw_overlay(s1_img, s1_dyn, (0, 230, 90)),
            f"S1 Dynamic Threshold: TP={s1_dyn_m[0]}/8, FP={s1_dyn_m[1]}, rawCC={s1_dyn_raw} ({s1_dyn_ms:.1f} ms)",
        ),
        (
            draw_overlay(s2_img, s2_otsu, (255, 80, 80)),
            f"S2 Good Part (GT=0) Current Otsu: FP={len(s2_otsu)}, rawCC={s2_otsu_raw} ({s2_otsu_ms:.1f} ms)",
            draw_overlay(s2_img, s2_dyn, (0, 230, 90)),
            f"S2 Good Part (GT=0) Dynamic Threshold: FP={len(s2_dyn)}, rawCC={s2_dyn_raw} ({s2_dyn_ms:.1f} ms)",
        ),
        (
            draw_overlay(s3_img, s3_otsu, (255, 160, 40)),
            f"S3 Touching (GT=12) Current Otsu+CC: Count={len(s3_otsu)}, TP={s3_otsu_m[0]}/12 ({s3_otsu_ms:.1f} ms)",
            draw_overlay(s3_img, s3_ws, (0, 230, 90)),
            f"S3 Touching (GT=12) Dyn+Watershed: Count={len(s3_ws)}, TP={s3_ws_m[0]}/12 ({s3_ws_ms:.1f} ms)",
        ),
        (
            draw_overlay(s4_img, s4_blobs, (255, 160, 40), show_rect=True),
            f"S4 Rotated Rects: AABB min={np.min(aabb_vals):.2f} (Pass>=0.85: {aabb_pass85}/6)",
            draw_overlay(s4_img, s4_blobs, (0, 230, 90), show_rect=True),
            f"S4 Rotated Rects: OBB MinAreaRect min={np.min(obb_vals):.2f} (Pass>=0.85: {obb_pass85}/6)",
        ),
    ]

    for row, (img_l, title_l, img_r, title_r) in enumerate(panels):
        axes[row, 0].imshow(img_l)
        axes[row, 0].set_title(title_l, fontsize=10.5)
        axes[row, 0].axis("off")
        axes[row, 1].imshow(img_r)
        axes[row, 1].set_title(title_r, fontsize=10.5)
        axes[row, 1].axis("off")

    plt.tight_layout(rect=[0, 0, 1, 0.985])
    out_png = out_dir / "comparison_results.png"
    plt.savefig(out_png, bbox_inches="tight")
    plt.close(fig)
    print(f"Saved {out_png}")


if __name__ == "__main__":
    main()
