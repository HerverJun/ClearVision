using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Sprint6_Phase3")]
public class PointSetToolOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBePointSetTool()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.PointSetTool, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_Merge_ShouldReturnCombinedCount()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Operation", "Merge" } });

        var inputs = new Dictionary<string, object>
        {
            { "Points1", new List<Position> { new(0, 0), new(1, 1) } },
            { "Points2", new List<Position> { new(2, 2), new(3, 3) } }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(4, Convert.ToInt32(result.OutputData!["Count"]));
    }

    [Fact]
    public async Task ExecuteAsync_FilterWithoutBoundaries_ShouldUseMetadataDefaults()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Operation", "Filter" } });
        var inputs = new Dictionary<string, object>
        {
            {
                "Points1",
                new List<Position>
                {
                    new(0, 0),
                    new(1000000001.0, 0),
                    new(0, -1000000001.0)
                }
            }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(1, Convert.ToInt32(result.OutputData!["Count"]));
        var points = Assert.IsType<List<Position>>(result.OutputData["Points"]);
        Assert.Equal(new Position(0, 0), Assert.Single(points));
    }

    [Fact]
    public void ValidateParameters_WithInvalidOperation_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Operation", "Cluster" } });
        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public async Task ValidateParametersAndExecuteAsync_ModeIsolation_ShouldIsolateInactiveParametersAndFailClosedOnActiveViolations()
    {
        var sut = CreateSut();
        var inputs = new Dictionary<string, object>
        {
            { "Points1", new List<Position> { new(1.0, 2.0), new(3.0, 4.0) } }
        };

        // Merge 模式下隐藏的非法 SortBy 与反转 FilterMinX > FilterMaxX 不得阻断当前活跃模式
        var mergeWithInactiveDirty = CreateOperator(new Dictionary<string, object>
        {
            { "Operation", "Merge" },
            { "SortBy", "InvalidAxis" },
            { "FilterMinX", 100.0 },
            { "FilterMaxX", -100.0 }
        });
        Assert.True(sut.ValidateParameters(mergeWithInactiveDirty).IsValid);
        var mergeRes = await sut.ExecuteAsync(mergeWithInactiveDirty, inputs);
        Assert.True(mergeRes.IsSuccess, mergeRes.ErrorMessage);
        Assert.Equal(2, Convert.ToInt32(mergeRes.OutputData!["Count"]));

        // Filter 模式下反转区间必须在 ValidateParameters 与 ExecuteAsync 中同步失败关闭
        var filterInverted = CreateOperator(new Dictionary<string, object>
        {
            { "Operation", "Filter" },
            { "FilterMinX", 10.0 },
            { "FilterMaxX", 5.0 }
        });
        Assert.False(sut.ValidateParameters(filterInverted).IsValid);
        var filterRes = await sut.ExecuteAsync(filterInverted, inputs);
        Assert.False(filterRes.IsSuccess);

        // 非法 Operation 在 ExecuteAsync 中同样严格失败关闭（不得静默回退 Merge）
        var badOperation = CreateOperator(new Dictionary<string, object> { { "Operation", "Cluster" } });
        var badOpRes = await sut.ExecuteAsync(badOperation, inputs);
        Assert.False(badOpRes.IsSuccess);

        // Sort 模式下非法 SortBy 在 ValidateParameters 与 ExecuteAsync 中严格失败关闭
        var badSort = CreateOperator(new Dictionary<string, object>
        {
            { "Operation", "Sort" },
            { "SortBy", "PolarAngle" }
        });
        Assert.False(sut.ValidateParameters(badSort).IsValid);
        var badSortRes = await sut.ExecuteAsync(badSort, inputs);
        Assert.False(badSortRes.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_ConvexHull_SubpixelAndLargeCoordinates_ShouldPreserveDoublePrecisionWithoutNativeRounding()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Operation", "ConvexHull" } });

        // 1. 亚像素矩形点群 + 内部点与边上共线点
        var subpixelInputs = new Dictionary<string, object>
        {
            {
                "Points1",
                new List<Position>
                {
                    new(0.1, 0.1),
                    new(0.4, 0.1),
                    new(0.4, 0.4),
                    new(0.1, 0.4),
                    new(0.25, 0.25),
                    new(0.25, 0.1)
                }
            }
        };

        var subpixelResult = await sut.ExecuteAsync(op, subpixelInputs);
        Assert.True(subpixelResult.IsSuccess, subpixelResult.ErrorMessage);
        var subpixelHull = Assert.IsType<List<Position>>(subpixelResult.OutputData!["Points"]);
        Assert.Equal(
            new List<Position>
            {
                new(0.1, 0.1),
                new(0.4, 0.1),
                new(0.4, 0.4),
                new(0.1, 0.4)
            },
            subpixelHull);

        var subpixelBbox = Assert.IsType<Dictionary<string, object>>(subpixelResult.OutputData["BoundingBox"]);
        Assert.Equal(0.1, Convert.ToDouble(subpixelBbox["X"], CultureInfo.InvariantCulture), 12);
        Assert.Equal(0.3, Convert.ToDouble(subpixelBbox["Width"], CultureInfo.InvariantCulture), 12);
        Assert.Equal(0.4, Convert.ToDouble(subpixelBbox["MaxX"], CultureInfo.InvariantCulture), 12);

        // 2. 超过 Int32.MaxValue 的大世界坐标三角形
        const double worldOffset = 1.0e10;
        var largeInputs = new Dictionary<string, object>
        {
            {
                "Points1",
                new List<Position>
                {
                    new(worldOffset, worldOffset),
                    new(worldOffset + 6.0, worldOffset),
                    new(worldOffset, worldOffset + 8.0),
                    new(worldOffset + 2.0, worldOffset + 2.0)
                }
            }
        };

        var largeResult = await sut.ExecuteAsync(op, largeInputs);
        Assert.True(largeResult.IsSuccess, largeResult.ErrorMessage);
        Assert.Equal(3, Convert.ToInt32(largeResult.OutputData!["Count"]));
        var largeBbox = Assert.IsType<Dictionary<string, object>>(largeResult.OutputData["BoundingBox"]);
        Assert.Equal(worldOffset, Convert.ToDouble(largeBbox["X"], CultureInfo.InvariantCulture), 4);
        Assert.Equal(6.0, Convert.ToDouble(largeBbox["Width"], CultureInfo.InvariantCulture), 4);
        Assert.Equal(8.0, Convert.ToDouble(largeBbox["Height"], CultureInfo.InvariantCulture), 4);
    }

    [Fact]
    public async Task ExecuteAsync_SortDistance_ShouldAvoidOverflowAbove1e155AndBreakTiesDeterministically()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Operation", "Sort" },
            { "SortBy", "Distance" }
        });

        var inputs = new Dictionary<string, object>
        {
            {
                "Points1",
                new List<Position>
                {
                    new(3.0e200, 4.0e200),
                    new(3.0, 4.0),
                    new(-4.0, 3.0),
                    new(1.0e200, 2.0e200)
                }
            }
        };

        var result = await sut.ExecuteAsync(op, inputs);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        var sorted = Assert.IsType<List<Position>>(result.OutputData!["Points"]);
        Assert.Equal(
            new List<Position>
            {
                new(-4.0, 3.0),
                new(3.0, 4.0),
                new(1.0e200, 2.0e200),
                new(3.0e200, 4.0e200)
            },
            sorted);
    }

    [Fact]
    public async Task ExecuteAsync_BoundingRect_ShouldOutputExactDoubleCornersAndEmptyListWhenCollinear()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Operation", "BoundingRect" } });

        var rectInputs = new Dictionary<string, object>
        {
            { "Points1", new List<Position> { new(1.25, -2.5), new(4.75, 3.5), new(2.0, 0.0) } }
        };
        var rectResult = await sut.ExecuteAsync(op, rectInputs);
        Assert.True(rectResult.IsSuccess, rectResult.ErrorMessage);
        Assert.Equal(4, Convert.ToInt32(rectResult.OutputData!["Count"]));

        var center = Assert.IsType<Position>(rectResult.OutputData["Center"]);
        Assert.Equal(3.0, center.X, 12);
        Assert.Equal(0.5, center.Y, 12);

        // 亚像素共线点集：高为 0，应输出空点集与 (0,0) 中心
        var collinearInputs = new Dictionary<string, object>
        {
            { "Points1", new List<Position> { new(0.2, 0.5), new(2.8, 0.5) } }
        };
        var collinearResult = await sut.ExecuteAsync(op, collinearInputs);
        Assert.True(collinearResult.IsSuccess, collinearResult.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(collinearResult.OutputData!["Count"]));
        Assert.Empty(Assert.IsType<List<Position>>(collinearResult.OutputData["Points"]));
        Assert.Equal(new Position(0, 0), Assert.IsType<Position>(collinearResult.OutputData["Center"]));
    }

    [Fact]
    public async Task ExecuteAsync_CorruptOrNonFinitePointsAndCancellation_ShouldFailClosedOrPropagateCancellation()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Operation", "Merge" } });

        var nanInPoints1 = new Dictionary<string, object>
        {
            { "Points1", new List<Position> { new(0, 0), new(double.NaN, 1.0) } }
        };
        Assert.False((await sut.ExecuteAsync(op, nanInPoints1)).IsSuccess);

        var nullInPoints2 = new Dictionary<string, object>
        {
            { "Points1", new List<Position> { new(0, 0) } },
            { "Points2", new object?[] { new Position(1, 1), null } }
        };
        Assert.False((await sut.ExecuteAsync(op, nullInPoints2)).IsSuccess);

        var infInPoints2 = new Dictionary<string, object>
        {
            { "Points1", new List<Position> { new(0, 0) } },
            { "Points2", new List<Position> { new(1.0, double.NegativeInfinity) } }
        };
        Assert.False((await sut.ExecuteAsync(op, infInPoints2)).IsSuccess);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.ExecuteAsync(op, new Dictionary<string, object> { { "Points1", new List<Position> { new(0, 0) } } }, cts.Token));
    }

    private static PointSetToolOperator CreateSut()
    {
        return new PointSetToolOperator(Substitute.For<ILogger<PointSetToolOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("PointSetTool", OperatorType.PointSetTool, 0, 0);
        if (parameters != null)
        {
            foreach (var (k, v) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
            }
        }

        return op;
    }
}
