using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Infrastructure.Repositories;
using ClearVision.Product.Infrastructure.Security;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.TestSupport;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;

namespace ClearVision.Product.Tests.Integration;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.IntegrationEvidence, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
[Collection(AuthServiceStateTestCollections.InMemorySessionState)]
public sealed class UserAuthorityRepositoryTests
{
    [Fact]
    public async Task InitialSetup_ShouldPersistIrreversibleLatch_IndependentOfUserCount()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var repository = new UserRepository(context);
        var service = CreateAuthService(repository);

        (await service.GetInitialAdminSetupStatusAsync())
            .RequiresInitialAdminSetup.Should().BeTrue();

        var setup = await service.SetupInitialAdminAsync(new InitialAdminSetupRequest
        {
            Username = "factory-admin",
            Password = "Password123",
            ConfirmPassword = "Password123"
        });

        setup.Success.Should().BeTrue();
        (await service.GetInitialAdminSetupStatusAsync())
            .RequiresInitialAdminSetup.Should().BeFalse();

        // Simulate out-of-band data loss. Normal repository paths cannot remove the last Admin.
        await context.Database.ExecuteSqlRawAsync("DELETE FROM \"Users\";");

        (await service.GetInitialAdminSetupStatusAsync())
            .RequiresInitialAdminSetup.Should().BeFalse();
        var repeatedSetup = await service.SetupInitialAdminAsync(new InitialAdminSetupRequest
        {
            Username = "replacement-admin",
            Password = "Password123",
            ConfirmPassword = "Password123"
        });
        repeatedSetup.Success.Should().BeFalse();
        repeatedSetup.ErrorCode.Should().Be(AuthService.InstallationAlreadyCompletedCode);

        var reopen = () => context.Database.ExecuteSqlRawAsync(
            "UPDATE \"InstallationStates\" SET \"IsCompleted\" = 0 WHERE \"Id\" = 1;");
        await reopen.Should().ThrowAsync<SqliteException>()
            .WithMessage("*cannot be reopened*");
    }

    [Theory]
    [InlineData(UserRole.Admin, false)]
    [InlineData(UserRole.Engineer, true)]
    public async Task Update_ShouldRejectDisablingOrDowngradingOnlyActiveAdmin(
        UserRole requestedRole,
        bool requestedActive)
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var repository = new UserRepository(context);
        var admin = await CreateInitialAdminAsync(repository, "sole-admin");
        var service = new UserManagementService(repository, new PasswordHasher(), CreateConfigurationService());

        var result = await service.UpdateUserAsync(admin.Id.ToString(), new UpdateUserRequest
        {
            DisplayName = "Changed",
            Role = requestedRole,
            IsActive = requestedActive
        });

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(UserManagementErrorCodes.LastActiveAdmin);
        var persisted = await context.Users.AsNoTracking().SingleAsync(user => user.Id == admin.Id);
        persisted.Role.Should().Be(UserRole.Admin);
        persisted.IsActive.Should().BeTrue();
        persisted.DisplayName.Should().Be("sole-admin");
    }

    [Fact]
    public async Task PartialUpdate_DisplayNameOnly_ShouldPreserveConcurrentRoleDowngrade()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        Guid targetId;
        await using (var seedContext = database.CreateContext())
        {
            var seedRepository = new UserRepository(seedContext);
            await CreateInitialAdminAsync(seedRepository, "anchor-admin");
            var target = User.Create("target-admin", "hash", "Original Name", UserRole.Admin);
            await seedRepository.AddAsync(target);
            targetId = target.Id;
        }

        // B 先将目标用户从 Admin 降级为 Operator
        await using (var contextB = database.CreateContext())
        {
            var serviceB = new UserManagementService(new UserRepository(contextB), new PasswordHasher(), CreateConfigurationService());
            var downgrade = await serviceB.UpdateUserAsync(targetId.ToString(), new UpdateUserRequest
            {
                Role = UserRole.Operator
            });
            downgrade.Success.Should().BeTrue();
        }

        // A 持有旧快照（Admin），仅提交 DisplayName 局部更新
        await using (var contextA = database.CreateContext())
        {
            var serviceA = new UserManagementService(new UserRepository(contextA), new PasswordHasher(), CreateConfigurationService());
            var rename = await serviceA.UpdateUserAsync(targetId.ToString(), new UpdateUserRequest
            {
                DisplayName = "Renamed"
            });
            rename.Success.Should().BeTrue();
            rename.User!.DisplayName.Should().Be("Renamed");
            rename.User.Role.Should().Be(UserRole.Operator);
            rename.User.IsActive.Should().BeTrue();
        }

        await using var verifyContext = database.CreateContext();
        var persisted = await verifyContext.Users.AsNoTracking().SingleAsync(user => user.Id == targetId);
        persisted.DisplayName.Should().Be("Renamed");
        persisted.Role.Should().Be(UserRole.Operator);
        persisted.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task PartialUpdate_SoleActiveAdmin_ShouldAllowRenameAndRejectPartialAuthorityLoss()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var repository = new UserRepository(context);
        var admin = await CreateInitialAdminAsync(repository, "sole-admin");
        var service = new UserManagementService(repository, new PasswordHasher(), CreateConfigurationService());

        var renameResult = await service.UpdateUserAsync(admin.Id.ToString(), new UpdateUserRequest
        {
            DisplayName = "Sole Admin Renamed"
        });
        renameResult.Success.Should().BeTrue();
        renameResult.User!.DisplayName.Should().Be("Sole Admin Renamed");
        renameResult.User.Role.Should().Be(UserRole.Admin);
        renameResult.User.IsActive.Should().BeTrue();

        var roleOnlyDowngrade = await service.UpdateUserAsync(admin.Id.ToString(), new UpdateUserRequest
        {
            Role = UserRole.Operator
        });
        roleOnlyDowngrade.Success.Should().BeFalse();
        roleOnlyDowngrade.ErrorCode.Should().Be(UserManagementErrorCodes.LastActiveAdmin);

        var activeOnlyDisable = await service.UpdateUserAsync(admin.Id.ToString(), new UpdateUserRequest
        {
            IsActive = false
        });
        activeOnlyDisable.Success.Should().BeFalse();
        activeOnlyDisable.ErrorCode.Should().Be(UserManagementErrorCodes.LastActiveAdmin);

        var persisted = await context.Users.AsNoTracking().SingleAsync(user => user.Id == admin.Id);
        persisted.DisplayName.Should().Be("Sole Admin Renamed");
        persisted.Role.Should().Be(UserRole.Admin);
        persisted.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task PartialUpdate_RoleToAdminZero_ShouldPersistAdminAndPreserveIsActive()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var repository = new UserRepository(context);
        await CreateInitialAdminAsync(repository, "anchor-admin");

        var activeOperator = User.Create("active-op", "hash", "Active Op", UserRole.Operator);
        var inactiveOperator = User.Create("inactive-op", "hash", "Inactive Op", UserRole.Operator);
        inactiveOperator.Deactivate();
        await repository.AddAsync(activeOperator);
        await repository.AddAsync(inactiveOperator);

        var service = new UserManagementService(repository, new PasswordHasher(), CreateConfigurationService());

        var promoteActive = await service.UpdateUserAsync(activeOperator.Id.ToString(), new UpdateUserRequest
        {
            Role = UserRole.Admin
        });
        promoteActive.Success.Should().BeTrue();
        promoteActive.User!.Role.Should().Be(UserRole.Admin);
        promoteActive.User.IsActive.Should().BeTrue();

        var promoteInactive = await service.UpdateUserAsync(inactiveOperator.Id.ToString(), new UpdateUserRequest
        {
            Role = UserRole.Admin
        });
        promoteInactive.Success.Should().BeTrue();
        promoteInactive.User!.Role.Should().Be(UserRole.Admin);
        promoteInactive.User.IsActive.Should().BeFalse();

        var persistedActive = await context.Users.AsNoTracking().SingleAsync(user => user.Id == activeOperator.Id);
        persistedActive.Role.Should().Be(UserRole.Admin);
        persistedActive.IsActive.Should().BeTrue();
        persistedActive.DisplayName.Should().Be("Active Op");

        var persistedInactive = await context.Users.AsNoTracking().SingleAsync(user => user.Id == inactiveOperator.Id);
        persistedInactive.Role.Should().Be(UserRole.Admin);
        persistedInactive.IsActive.Should().BeFalse();
        persistedInactive.DisplayName.Should().Be("Inactive Op");
    }

    [Fact]
    public async Task Delete_ShouldRejectOnlyActiveAdmin_RegardlessOfUsername()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var repository = new UserRepository(context);
        var admin = await CreateInitialAdminAsync(repository, "line-supervisor");
        var service = new UserManagementService(repository, new PasswordHasher(), CreateConfigurationService());

        var result = await service.DeleteUserAsync(admin.Id.ToString());

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(UserManagementErrorCodes.LastActiveAdmin);
        (await context.Users.CountAsync(user =>
            user.Role == UserRole.Admin && user.IsActive && !user.IsDeleted)).Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentDowngradeOfFinalTwoAdmins_ShouldAllowAtMostOneAndPreserveOneAdmin()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        Guid firstId;
        Guid secondId;
        await using (var seedContext = database.CreateContext())
        {
            var repository = new UserRepository(seedContext);
            var first = await CreateInitialAdminAsync(repository, "admin-a");
            var second = User.Create("admin-b", "hash-b", "admin-b", UserRole.Admin);
            await repository.AddAsync(second);
            firstId = first.Id;
            secondId = second.Id;
        }

        var rendezvous = new AsyncRendezvous(participants: 2);
        var firstTask = DowngradeAfterRendezvousAsync(firstId);
        var secondTask = DowngradeAfterRendezvousAsync(secondId);

        var results = await Task.WhenAll(firstTask, secondTask);

        results.Count(result => result.Status == UserAuthorityMutationStatus.Success).Should().Be(1);
        results.Count(result => result.Status == UserAuthorityMutationStatus.LastActiveAdmin).Should().Be(1);
        await using var verifyContext = database.CreateContext();
        (await verifyContext.Users.AsNoTracking().CountAsync(user =>
            user.Role == UserRole.Admin && user.IsActive && !user.IsDeleted)).Should().Be(1);

        async Task<UserAuthorityMutationResult> DowngradeAfterRendezvousAsync(Guid userId)
        {
            await using var context = database.CreateContext();
            var repository = new UserRepository(context);
            await rendezvous.ArriveAsync();
            return await repository.TryUpdatePreservingActiveAdminAsync(
                userId,
                displayName: null,
                UserRole.Engineer,
                isActive: true);
        }
    }

    [Fact]
    public async Task ConcurrentSetupAdmin_ShouldSucceedAtMostOnce_WithSeparateSqliteContexts()
    {
        AuthService.ResetInMemoryStateForTests();
        await using var database = await AuthorityDatabase.CreateAsync();
        var rendezvous = new AsyncRendezvous(participants: 2);
        var firstTask = SetupAfterRendezvousAsync("setup-admin-a");
        var secondTask = SetupAfterRendezvousAsync("setup-admin-b");

        var results = await Task.WhenAll(firstTask, secondTask);

        results.Count(result => result.Success).Should().Be(1);
        results.Count(result => result.ErrorCode == AuthService.InstallationAlreadyCompletedCode)
            .Should().Be(1);
        await using var verifyContext = database.CreateContext();
        (await verifyContext.Users.AsNoTracking().CountAsync(user =>
            user.Role == UserRole.Admin && user.IsActive && !user.IsDeleted)).Should().Be(1);
        (await verifyContext.InstallationStates.AsNoTracking().SingleAsync()).IsCompleted.Should().BeTrue();

        async Task<AuthResult> SetupAfterRendezvousAsync(string username)
        {
            await using var context = database.CreateContext();
            var service = CreateAuthService(new UserRepository(context));
            await rendezvous.ArriveAsync();
            return await service.SetupInitialAdminAsync(new InitialAdminSetupRequest
            {
                Username = username,
                Password = "Password123",
                ConfirmPassword = "Password123"
            });
        }
    }

    [Fact]
    public async Task Migration_ShouldBackfillCompletedLatch_WhenLegacyDatabaseAlreadyHasUser()
    {
        await using var database = await AuthorityDatabase.CreateEmptyAsync();
        await using (var oldContext = database.CreateContext())
        {
            var migrator = oldContext.GetService<IMigrator>();
            await migrator.MigrateAsync("20260714000000_AddStationExecutionIdentity");
            oldContext.Users.Add(User.Create("legacy-user", "hash", "legacy-user", UserRole.Operator));
            await oldContext.SaveChangesAsync();
        }

        await using (var upgradedContext = database.CreateContext())
        {
            await upgradedContext.Database.MigrateAsync();
            var state = await upgradedContext.InstallationStates.AsNoTracking().SingleAsync();
            state.IsCompleted.Should().BeTrue();
            state.CompletedAtUtc.Should().NotBeNull();
            state.Revision.Should().Be(1);
        }
    }

    [Fact]
    public async Task LocalRecovery_ShouldRestoreAdminWithoutReopeningLatch()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        Guid userId;
        await using (var context = database.CreateContext())
        {
            var repository = new UserRepository(context);
            var admin = await CreateInitialAdminAsync(repository, "recovery-user");
            userId = admin.Id;
            await context.Database.ExecuteSqlRawAsync("DELETE FROM \"Users\";");
        }

        await using (var recoveryContext = database.CreateContext())
        {
            var recovery = new LocalAdminRecoveryService(recoveryContext);
            var result = await recovery.RecoverAsync("recovery-user", "new-password-hash");
            result.WasCreated.Should().BeTrue();
        }

        await using var verifyContext = database.CreateContext();
        var recovered = await verifyContext.Users.AsNoTracking().SingleAsync();
        recovered.Id.Should().NotBe(userId);
        recovered.Username.Should().Be("recovery-user");
        recovered.Role.Should().Be(UserRole.Admin);
        recovered.IsActive.Should().BeTrue();
        (await verifyContext.InstallationStates.AsNoTracking().SingleAsync()).IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task UserRepository_GetByIdAndGetAll_ShouldExcludeSoftDeletedUsers()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        Guid deletedUserId;
        Guid activeUserId;
        await using (var seedContext = database.CreateContext())
        {
            var repo = new UserRepository(seedContext);
            var admin = await CreateInitialAdminAsync(repo, "active-admin");
            activeUserId = admin.Id;
            var deletedUser = User.Create("deleted-op", "hash", "Deleted Op", UserRole.Operator);
            deletedUser.MarkAsDeleted();
            await seedContext.Users.AddAsync(deletedUser);
            await seedContext.SaveChangesAsync();
            deletedUserId = deletedUser.Id;
        }

        await using var verifyContext = database.CreateContext();
        var verifyRepo = new UserRepository(verifyContext);
        (await verifyRepo.GetByIdAsync(deletedUserId)).Should().BeNull();
        (await verifyRepo.ExistsAsync(deletedUserId)).Should().BeFalse();
        (await verifyRepo.GetAllAsync()).Select(u => u.Id).Should().Equal(activeUserId);
    }

    [Fact]
    public async Task UserRepository_TryCreateUserAsync_ShouldReturnUsernameAlreadyExistsOnUniqueConflict()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var repository = new UserRepository(context);
        await CreateInitialAdminAsync(repository, "dup-user");

        var duplicate = User.Create("dup-user", "hash-2", "Dup User", UserRole.Operator);
        var result = await repository.TryCreateUserAsync(duplicate);

        result.Status.Should().Be(UserAuthorityMutationStatus.UsernameAlreadyExists);
    }

    [Fact]
    public async Task LocalRecovery_ShouldHandleMultipleSoftDeletedRowsWithSameUsername()
    {
        await using var database = await AuthorityDatabase.CreateAsync();
        Guid latestDeletedId;
        await using (var seedContext = database.CreateContext())
        {
            var repo = new UserRepository(seedContext);
            await CreateInitialAdminAsync(repo, "anchor-admin");

            var olderDeleted = User.Create("recover-me", "old-hash-1", "Old 1", UserRole.Operator);
            olderDeleted.MarkAsDeleted();
            await seedContext.Users.AddAsync(olderDeleted);
            await seedContext.SaveChangesAsync();

            var newerDeleted = User.Create("recover-me", "old-hash-2", "Old 2", UserRole.Operator);
            newerDeleted.MarkAsDeleted();
            await seedContext.Users.AddAsync(newerDeleted);
            await seedContext.SaveChangesAsync();
            latestDeletedId = newerDeleted.Id;
        }

        await using (var recoveryContext = database.CreateContext())
        {
            var recovery = new LocalAdminRecoveryService(recoveryContext);
            var result = await recovery.RecoverAsync("recover-me", "restored-hash");
            result.WasCreated.Should().BeFalse();
            result.UserId.Should().Be(latestDeletedId);
        }

        await using var verifyContext = database.CreateContext();
        var active = await verifyContext.Users.AsNoTracking()
            .SingleAsync(u => u.Username == "recover-me" && !u.IsDeleted);
        active.Id.Should().Be(latestDeletedId);
        active.Role.Should().Be(UserRole.Admin);
        active.IsActive.Should().BeTrue();
        active.PasswordHash.Should().Be("restored-hash");
    }

    private static AuthService CreateAuthService(IUserRepository repository)
    {
        return new AuthService(repository, new PasswordHasher(), CreateConfigurationService());
    }

    private static IConfigurationService CreateConfigurationService()
    {
        var configuration = Substitute.For<IConfigurationService>();
        configuration.GetCurrent().Returns(new AppConfig
        {
            Security = new SecurityConfig
            {
                PasswordMinLength = 8,
                LoginFailureLockoutCount = 5
            }
        });
        return configuration;
    }

    private static async Task<User> CreateInitialAdminAsync(UserRepository repository, string username)
    {
        var admin = User.Create(username, "hash", username, UserRole.Admin);
        var result = await repository.TryCreateInitialAdminAsync(admin);
        result.Status.Should().Be(UserAuthorityMutationStatus.Success);
        return admin;
    }

    private sealed class AsyncRendezvous
    {
        private readonly int _participants;
        private readonly TaskCompletionSource _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public AsyncRendezvous(int participants)
        {
            _participants = participants;
        }

        public async Task ArriveAsync()
        {
            if (Interlocked.Increment(ref _arrivals) == _participants)
            {
                _completion.TrySetResult();
            }

            await _completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private sealed class AuthorityDatabase : IAsyncDisposable
    {
        private readonly string _root;

        private AuthorityDatabase(string root, DbContextOptions<VisionDbContext> options)
        {
            _root = root;
            Options = options;
        }

        public DbContextOptions<VisionDbContext> Options { get; }

        public static async Task<AuthorityDatabase> CreateAsync()
        {
            var database = await CreateEmptyAsync();
            await using var context = database.CreateContext();
            await context.Database.MigrateAsync();
            return database;
        }

        public static Task<AuthorityDatabase> CreateEmptyAsync()
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                "ClearVision.UserAuthority.Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "authority.db");
            var options = new DbContextOptionsBuilder<VisionDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False;Default Timeout=10")
                .Options;
            return Task.FromResult(new AuthorityDatabase(root, options));
        }

        public VisionDbContext CreateContext() => new(Options);

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }

            return ValueTask.CompletedTask;
        }
    }
}
