using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Data;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ClearVision.Product.Tests.Integration;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.IntegrationEvidence, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public sealed class VisionDbContextUtcTimestampTests : IDisposable
{
    private readonly string _root;
    private readonly DbContextOptions<VisionDbContext> _options;

    public VisionDbContextUtcTimestampTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ClearVision.UtcTimestampTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        var dbPath = Path.Combine(_root, "vision.db");
        _options = new DbContextOptionsBuilder<VisionDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False")
            .Options;

        using var db = new VisionDbContext(_options);
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task SqliteDateTimeProperties_ShouldMaterializeAsUtcKindAndSerializeWithZ()
    {
        var project = new Project("utc-test-project", "verify utc kind");
        var result = new InspectionResult(project.Id);
        result.SetResult(InspectionStatus.OK, processingTimeMs: 12);

        await using (var writeDb = new VisionDbContext(_options))
        {
            writeDb.Projects.Add(project);
            writeDb.InspectionResults.Add(result);
            await writeDb.SaveChangesAsync();
        }

        await using (var readDb = new VisionDbContext(_options))
        {
            var loadedProject = await readDb.Projects.AsNoTracking().SingleAsync(p => p.Id == project.Id);
            var loadedResult = await readDb.InspectionResults.AsNoTracking().SingleAsync(r => r.Id == result.Id);

            loadedProject.CreatedAt.Kind.Should().Be(DateTimeKind.Utc);
            loadedProject.ModifiedAt.Should().NotBeNull();
            loadedProject.ModifiedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
            loadedResult.InspectionTime.Kind.Should().Be(DateTimeKind.Utc);

            JsonSerializer.Serialize(loadedProject.ModifiedAt.Value).Should().EndWith("Z\"");
            JsonSerializer.Serialize(loadedResult.InspectionTime).Should().EndWith("Z\"");
        }
    }
}
