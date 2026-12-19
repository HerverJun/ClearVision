using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Repositories;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ClearVision.Product.Tests.Repositories;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform")]
public sealed class RepositoryAuditFixesTests
{
    [Fact]
    public async Task ProjectRepository_GetWithFlowAsync_ShouldThrowForEmptyGuid()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateContext(connection);
        await db.Database.EnsureCreatedAsync();
        var repository = new ProjectRepository(db);

        var act = () => repository.GetWithFlowAsync(Guid.Empty);

        await act.Should().ThrowAsync<ArgumentException>()
            .WithParameterName("id");
    }

    [Fact]
    public async Task Users_UsernameUniqueIndex_ShouldAllowRecreatingSoftDeletedUser_AndRejectDuplicateActiveUser()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateContext(connection);
        await db.Database.EnsureCreatedAsync();
        var repository = new UserRepository(db);

        var first = User.Create("alice", "hash-1", "Alice 1", UserRole.Operator);
        await repository.AddAsync(first);

        var duplicateActive = User.Create("alice", "hash-2", "Alice Dup", UserRole.Operator);
        var duplicateAct = () => repository.AddAsync(duplicateActive);
        await duplicateAct.Should().ThrowAsync<DbUpdateException>();
        db.Entry(duplicateActive).State = EntityState.Detached;

        first.MarkAsDeleted();
        await repository.UpdateAsync(first);

        var recreated = User.Create("alice", "hash-3", "Alice 2", UserRole.Engineer);
        await repository.AddAsync(recreated);

        var loaded = await repository.GetByUsernameAsync("alice");
        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(recreated.Id);
        loaded.DisplayName.Should().Be("Alice 2");
    }

    [Fact]
    public async Task Users_FilterUsersUsernameUniqueIndexMigration_ShouldApplyCleanly()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateContext(connection);
        await db.Database.MigrateAsync();

        var first = User.Create("bob", "hash-1", "Bob 1", UserRole.Operator);
        db.Users.Add(first);
        await db.SaveChangesAsync();

        first.MarkAsDeleted();
        await db.SaveChangesAsync();

        var recreated = User.Create("bob", "hash-2", "Bob 2", UserRole.Operator);
        db.Users.Add(recreated);
        await db.SaveChangesAsync();

        var activeCount = await db.Users.CountAsync(u => u.Username == "bob" && !u.IsDeleted);
        activeCount.Should().Be(1);
    }

    [Theory]
    [InlineData(@"..\escape.json")]
    [InlineData("../escape.json")]
    [InlineData(@"sub\..\..\escape.json")]
    [InlineData(@"C:\temp\escape.json")]
    [InlineData("/tmp/escape.json")]
    public void PlanarScaleOffsetCalibrationService_ResolveCalibrationSavePath_ShouldRejectCrossPlatformTraversal(string path)
    {
        var act = () => PlanarScaleOffsetCalibrationService.ResolveCalibrationSavePath(path);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("fileName");
    }

    [Fact]
    public void GaussianBlurOperator_BorderTypeOptions_ShouldExcludeUnsupportedWrapMode()
    {
        var borderParam = typeof(GaussianBlurOperator)
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .Single(attr => attr.Name == "BorderType");

        borderParam.Options.Should().NotBeNull();
        borderParam.Options!.Should().NotContain(option => option.StartsWith("3|", StringComparison.Ordinal));
    }

    [Fact]
    public void OcrEngineProvider_ShouldNotExposeUnlockedGetEngineMethod()
    {
        var method = typeof(OcrEngineProvider).GetMethod("GetEngine", BindingFlags.Public | BindingFlags.Instance);
        method.Should().BeNull();
    }

    private static VisionDbContext CreateContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<VisionDbContext>()
            .UseSqlite(connection)
            .Options;
        return new VisionDbContext(options);
    }
}
