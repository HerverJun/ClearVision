using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class BlobAnalysisEngineTests
{
    [Fact]
    public void SegmentDynamicLocal_WithStrongIlluminationGradientAndTinyDarkDefects_ShouldDetectAllDefects()
    {
        const int width = 200;
        const int height = 160;
        var gray = new byte[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // 从左 70 到右 210 的强线性斜射光照梯度
                var bg = 70.0 + (140.0 * x / (width - 1.0));
                gray[(y * width) + x] = (byte)Math.Clamp(Math.Round(bg), 0, 255);
            }
        }

        // 注入 4 个极小面积暗缺陷（总面积占比 < 0.5%），局部温差 -36 灰阶
        (int Cx, int Cy, int R)[] defects = [(35, 45, 4), (75, 110, 4), (125, 55, 5), (165, 120, 4)];
        foreach (var (cx, cy, r) in defects)
        {
            for (var y = cy - r; y <= cy + r; y++)
            {
                for (var x = cx - r; x <= cx + r; x++)
                {
                    if (((x - cx) * (x - cx)) + ((y - cy) * (y - cy)) <= r * r)
                    {
                        var idx = (y * width) + x;
                        gray[idx] = (byte)Math.Max(0, gray[idx] - 36);
                    }
                }
            }
        }

        var binary = BlobAnalysisEngine.SegmentDynamicLocal(
            gray,
            width,
            height,
            bgKernelSize: 41,
            dynamicOffset: 16.0,
            detectDarkObjects: true);

        var (_, count) = BlobAnalysisEngine.LabelConnectedComponents8(binary, width, height);
        count.Should().Be(4);
    }

    [Fact]
    public void SegmentDynamicLocal_OnDefectFreeVignettedNoisyBackground_ShouldReturnZeroFalsePositives()
    {
        const int width = 180;
        const int height = 140;
        var gray = new byte[width * height];
        var rng = new Random(20261209);

        for (var y = 0; y < height; y++)
        {
            var ny = (y - (height * 0.5)) / (height * 0.5);
            for (var x = 0; x < width; x++)
            {
                var nx = (x - (width * 0.5)) / (width * 0.5);
                var vignette = 165.0 - (24.0 * ((nx * nx) + (ny * ny)));
                // 均匀有界传感器噪声 [-6, +6]
                var noise = (rng.NextDouble() * 12.0) - 6.0;
                gray[(y * width) + x] = (byte)Math.Clamp(Math.Round(vignette + noise), 0, 255);
            }
        }

        var binary = BlobAnalysisEngine.SegmentDynamicLocal(
            gray,
            width,
            height,
            bgKernelSize: 35,
            dynamicOffset: 15.0,
            detectDarkObjects: true);

        var (_, count) = BlobAnalysisEngine.LabelConnectedComponents8(binary, width, height);
        count.Should().Be(0);
    }

    [Fact]
    public void SegmentDirectBinary_ShouldRespectColorPolarityWithoutSecondaryThresholdDrift()
    {
        const int width = 16;
        const int height = 16;
        var gray = new byte[width * height];
        // 仅 1 个亮像素（255），其余全 0
        gray[(8 * width) + 8] = 255;

        var whiteFg = BlobAnalysisEngine.SegmentDirectBinary(gray, width, height, detectDarkObjects: false);
        whiteFg.Count(v => v == 255).Should().Be(1);

        var darkFg = BlobAnalysisEngine.SegmentDirectBinary(gray, width, height, detectDarkObjects: true);
        darkFg.Count(v => v == 255).Should().Be((width * height) - 1);
    }

    [Fact]
    public void SplitTouchingBlobsWatershed_WithOverlappingCircles_ShouldSeparateIntoDistinctComponents()
    {
        const int width = 160;
        const int height = 100;
        var binary = new byte[width * height];

        // 两个半径 22、圆心间距 35（重叠粘连 9 px）的圆 + 一个独立圆
        (int Cx, int Cy, int R)[] circles = [(42, 50, 22), (77, 50, 22), (128, 50, 18)];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                foreach (var (cx, cy, r) in circles)
                {
                    if (((x - cx) * (x - cx)) + ((y - cy) * (y - cy)) <= r * r)
                    {
                        binary[(y * width) + x] = 255;
                        break;
                    }
                }
            }
        }

        // 普通 8 连通会将前两个粘连圆合并为 1 个（共 2 个连通域）
        var (_, ccCount) = BlobAnalysisEngine.LabelConnectedComponents8(binary, width, height);
        ccCount.Should().Be(2);

        // 分水岭应准确拆分为 3 个独立目标，且每个目标面积接近各自圆面积
        var (wsLabels, wsCount) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(
            binary,
            width,
            height,
            minPeakDistance: 17,
            minDistRatio: 0.45);

        wsCount.Should().Be(3);
        for (var lbl = 1; lbl <= wsCount; lbl++)
        {
            var area = wsLabels.Count(v => v == lbl);
            area.Should().BeGreaterThan(800);
        }
    }

    [Fact]
    public void SplitTouchingBlobsWatershed_WithEqualHeightClosePeaks_ShouldHonorMinPeakDistance()
    {
        // 复现两个半径 6、圆心仅相距 10 px 的等高重叠圆盘：(20, 22) 与 (30, 22)
        const int width = 55;
        const int height = 45;
        var binary = new byte[width * height];

        (int Cx, int Cy, int R)[] disks = [(20, 22, 6), (30, 22, 6)];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                foreach (var (cx, cy, r) in disks)
                {
                    if (((x - cx) * (x - cx)) + ((y - cy) * (y - cy)) <= r * r)
                    {
                        binary[(y * width) + x] = 255;
                        break;
                    }
                }
            }
        }

        // 当 minPeakDistance = 15 或 31（> 10 px）时，必须抑制近邻等高次峰，保持 1 个合并目标不过分割
        var (_, mergedCount15) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(binary, width, height, minPeakDistance: 15, minDistRatio: 0.45);
        mergedCount15.Should().Be(1);

        var (_, mergedCount31) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(binary, width, height, minPeakDistance: 31, minDistRatio: 0.45);
        mergedCount31.Should().Be(1);

        // 当 minPeakDistance = 7（<= 10 px）时，允许正常拆分为 2 个目标
        var (_, splitCount7) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(binary, width, height, minPeakDistance: 7, minDistRatio: 0.45);
        splitCount7.Should().Be(2);
    }

    [Fact]
    public void SplitTouchingBlobsWatershed_WithNearbyThickDisconnectedObject_ShouldNotSuppressThinDumbbellSeeds()
    {
        // 复现 100x80 掩码：(20,22) 与 (70,22) 两个半径 6 的圆盘通过 1px 细桥相连，紧邻下方 (10,31)-(85,65) 放一个独立厚矩形
        const int width = 100;
        const int height = 80;
        var binary = new byte[width * height];

        (int Cx, int Cy, int R)[] disks = [(20, 22, 6), (70, 22, 6)];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                foreach (var (cx, cy, r) in disks)
                {
                    if (((x - cx) * (x - cx)) + ((y - cy) * (y - cy)) <= r * r)
                    {
                        binary[(y * width) + x] = 255;
                        break;
                    }
                }
            }
        }

        for (var x = 20; x <= 70; x++)
        {
            binary[(22 * width) + x] = 255;
        }

        for (var y = 31; y <= 65; y++)
        {
            for (var x = 10; x <= 85; x++)
            {
                binary[(y * width) + x] = 255;
            }
        }

        var (_, wsCount) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(
            binary,
            width,
            height,
            minPeakDistance: 31,
            minDistRatio: 0.45);

        // 上方哑铃应正常拆分为 2 个目标，加上下方独立厚矩形共 3 个目标
        wsCount.Should().Be(3);
    }

    [Fact]
    public void SplitTouchingBlobsWatershed_WithNestedSparseConcentricFrames_ShouldAvoidOverlappingBoxQuadraticScan()
    {
        // 复现 1024x1024 内每隔 8 px 嵌套一个 1px 宽独立方形空心框（共 63 个全尺寸重叠外接框组件），验证纯前景区域极大值在毫秒级线性完成
        const int size = 1024;
        var binary = new byte[size * size];
        var expectedFrames = 0;

        for (var inset = 4; inset < (size / 2) - 4; inset += 8)
        {
            expectedFrames++;
            var min = inset;
            var max = size - 1 - inset;
            for (var x = min; x <= max; x++)
            {
                binary[(min * size) + x] = 255;
                binary[(max * size) + x] = 255;
            }

            for (var y = min; y <= max; y++)
            {
                binary[(y * size) + min] = 255;
                binary[(y * size) + max] = 255;
            }
        }

        var (_, wsCount) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(
            binary,
            size,
            size,
            minPeakDistance: 51,
            minDistRatio: 0.45);

        wsCount.Should().BeGreaterOrEqualTo(expectedFrames);
    }

    [Fact]
    public void SplitTouchingBlobsWatershed_WithThousandsOfDisconnectedNoiseRegions_ShouldScaleLinearly()
    {
        // 512x512 网格放置 64x64 = 4096 个独立 5x5 小方块，验证按连通分量分桶的种子抑制毫秒级完成
        const int width = 512;
        const int height = 512;
        var binary = new byte[width * height];

        for (var gy = 0; gy < height; gy += 8)
        {
            for (var gx = 0; gx < width; gx += 8)
            {
                for (var dy = 1; dy <= 5; dy++)
                {
                    for (var dx = 1; dx <= 5; dx++)
                    {
                        binary[((gy + dy) * width) + gx + dx] = 255;
                    }
                }
            }
        }

        var (_, wsCount) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(
            binary,
            width,
            height,
            minPeakDistance: 15,
            minDistRatio: 0.45);

        wsCount.Should().Be(4096);
    }

    [Fact]
    public void SplitTouchingBlobsWatershed_WithLollipopFlatRidgeLeadingIntoLargerHead_ShouldNotCreateSpuriousStemSeed()
    {
        // 复现 120x70 掩码：水平矩形柄 (10,29)-(90,41) 单调汇入圆头 (90,35, r=12)，整条平顶脊线均通向更高峰，不得被误拆为两个种子
        const int width = 120;
        const int height = 70;
        var binary = new byte[width * height];

        for (var y = 29; y <= 41; y++)
        {
            for (var x = 10; x <= 90; x++)
            {
                binary[(y * width) + x] = 255;
            }
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (((x - 90) * (x - 90)) + ((y - 35) * (y - 35)) <= 12 * 12)
                {
                    binary[(y * width) + x] = 255;
                }
            }
        }

        var (_, wsCount) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(
            binary,
            width,
            height,
            minPeakDistance: 15,
            minDistRatio: 0.45);

        wsCount.Should().Be(1);
    }

    [Fact]
    public void SplitTouchingBlobsWatershed_WithMixedLargeAndSmallBlobs_ShouldPreserveSmallComponent()
    {
        const int width = 140;
        const int height = 90;
        var binary = new byte[width * height];

        // 一个半径 26 的大圆 + 一个半径仅 4 的小圆（验证组件级自适应峰值比例不会丢弃小目标）
        (int Cx, int Cy, int R)[] circles = [(48, 45, 26), (112, 45, 4)];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                foreach (var (cx, cy, r) in circles)
                {
                    if (((x - cx) * (x - cx)) + ((y - cy) * (y - cy)) <= r * r)
                    {
                        binary[(y * width) + x] = 255;
                        break;
                    }
                }
            }
        }

        var (wsLabels, wsCount) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(
            binary,
            width,
            height,
            minPeakDistance: 15,
            minDistRatio: 0.5);

        wsCount.Should().Be(2);
        wsLabels.Count(v => v > 0).Should().Be(binary.Count(v => v > 0));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(22.5)]
    [InlineData(45.0)]
    [InlineData(67.5)]
    public void ComputeOrientedBoundingBox_WithRotatedRectangles_ShouldMaintainRotationInvariantRectangularity(double angleDeg)
    {
        const double cx = 80.0;
        const double cy = 80.0;
        const double halfMajor = 26.0;
        const double halfMinor = 11.0;
        var rad = angleDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        var points = new List<(double X, double Y)>();
        var pixelArea = 0;
        for (var y = 10; y < 150; y++)
        {
            for (var x = 10; x < 150; x++)
            {
                var dx = x - cx;
                var dy = y - cy;
                var u = (dx * cos) + (dy * sin);
                var v = (-dx * sin) + (dy * cos);
                if (Math.Abs(u) <= halfMajor && Math.Abs(v) <= halfMinor)
                {
                    pixelArea++;
                    // 仅收集边界像素或全部像素（凸包等价）
                    points.Add((x, y));
                }
            }
        }

        var metrics = BlobAnalysisEngine.ComputeOrientedBoundingBox(points.ToArray(), pixelArea);

        metrics.OrientedRectangularity.Should().BeGreaterThan(0.92);
        metrics.AspectRatio.Should().BeApproximately(halfMajor / halfMinor, 0.25);
        Math.Abs(metrics.AngleDegrees - angleDeg).Should().BeLessThan(2.5);
    }

    [Fact]
    public void ComputeOrientedBoundingBox_WithSinglePixelThinLine_ShouldNotCollapseAreaToZero()
    {
        var linePoints = Enumerable.Range(10, 20).Select(x => ((double)x, 15.0)).ToArray();
        var metrics = BlobAnalysisEngine.ComputeOrientedBoundingBox(linePoints, pixelArea: 20);

        metrics.MajorLength.Should().BeApproximately(20.0, 1e-6);
        metrics.MinorLength.Should().BeApproximately(1.0, 1e-6);
        metrics.OrientedRectangularity.Should().BeApproximately(1.0, 1e-6);
    }

    [Theory]
    [InlineData(0, 10, 5, 5, 100, 100, true)]
    [InlineData(10, 0, 5, 5, 100, 100, true)]
    [InlineData(95, 10, 5, 5, 100, 100, true)]
    [InlineData(10, 95, 5, 5, 100, 100, true)]
    [InlineData(1, 1, 98, 98, 100, 100, false)]
    public void TouchesImageBorder_ShouldClassifyCorrectly(
        int left,
        int top,
        int width,
        int height,
        int imageWidth,
        int imageHeight,
        bool expected)
    {
        BlobAnalysisEngine.TouchesImageBorder(left, top, width, height, imageWidth, imageHeight)
            .Should().Be(expected);
    }

    [Fact]
    public void ComputeExactEuclideanDistanceTransform_WithUltraWideLineScanOver46340Pixels_ShouldNotOverflowCoordinates()
    {
        // 宽度 50,000 > sqrt(int.MaxValue) ≈ 46,340.95，验证 1D 抛物线下包络不会因 int32 平方溢出或 float32 精度丢失而损坏距离场
        const int width = 50000;
        const int height = 7;
        var binary = new byte[width * height];

        // 在 x = [48000..49999], y = [1..5] 放置一条高 5 px 的水平前景带（中心行 y=3 到上下背景 y=0/y=6 的真实欧氏距离严格为 3.0）
        for (var y = 1; y <= 5; y++)
        {
            for (var x = 48000; x < 50000; x++)
            {
                binary[(y * width) + x] = 255;
            }
        }

        var dist = BlobAnalysisEngine.ComputeExactEuclideanDistanceTransform(binary, width, height);

        dist[(3 * width) + 49000].Should().BeApproximately(3.0f, 1e-4f);
        dist[(1 * width) + 49000].Should().BeApproximately(1.0f, 1e-4f);
        dist[(3 * width) + 100].Should().Be(0.0f);
    }

    [Fact]
    public void EngineOperations_WhenCancelled_ShouldThrowOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var gray = new byte[64 * 64];
        gray[100] = 255;

        Action actDynamic = () => BlobAnalysisEngine.SegmentDynamicLocal(gray, 64, 64, 15, 10.0, false, cts.Token);
        actDynamic.Should().Throw<OperationCanceledException>();

        Action actWatershed = () => BlobAnalysisEngine.SplitTouchingBlobsWatershed(gray, 64, 64, 9, 0.45, cts.Token);
        actWatershed.Should().Throw<OperationCanceledException>();
    }
}
