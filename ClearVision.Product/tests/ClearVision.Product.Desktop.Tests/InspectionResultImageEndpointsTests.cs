using System.Net;
using System.Net.Http.Headers;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class InspectionResultImageEndpointsTests
{
    private static readonly byte[] MinimalJpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];

    [Fact]
    public async Task GetResultImage_WhenLruCacheMisses_ShouldFallbackToDiskUsingSavedImagePath()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var project = new Project("SavedPathProject");
            var result = new InspectionResult(project.Id, imageId: Guid.NewGuid());
            result.SetResult(InspectionStatus.NG, 10);
            var relativePath = InspectionImagePersistencePolicy.BuildDeterministicRelativePath(result, ".jpg");
            result.SetSavedImagePath(relativePath);

            var diskFile = Path.Combine(tempRoot, InspectionImagePersistencePolicy.ToPlatformRelativePath(relativePath));
            Directory.CreateDirectory(Path.GetDirectoryName(diskFile)!);
            await File.WriteAllBytesAsync(diskFile, MinimalJpegBytes);

            await using var host = await ImageEndpointTestHost.CreateAsync(tempRoot, project, result);
            using var response = await SendAuthorizedGetAsync(host.Client, project.Id, result.Id);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Content.Headers.ContentType?.MediaType.Should().Be("image/jpeg");
            var payload = await response.Content.ReadAsByteArrayAsync();
            payload.Should().Equal(MinimalJpegBytes);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task GetResultImage_WhenSavedImagePathEmpty_ShouldFallbackToDeterministicDiskProbe()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var project = new Project("DeterministicProbeProject");
            var result = new InspectionResult(project.Id, imageId: null);
            result.SetResult(InspectionStatus.NG, 12);
            var relativePath = InspectionImagePersistencePolicy.BuildDeterministicRelativePath(result, ".jpg");

            var managedDiskFile = Path.Combine(
                tempRoot,
                InspectionImagePersistencePolicy.ManagedSubdirectoryName,
                InspectionImagePersistencePolicy.ToPlatformRelativePath(relativePath));
            Directory.CreateDirectory(Path.GetDirectoryName(managedDiskFile)!);
            await File.WriteAllBytesAsync(managedDiskFile, MinimalJpegBytes);

            await using var host = await ImageEndpointTestHost.CreateAsync(tempRoot, project, result);
            using var response = await SendAuthorizedGetAsync(host.Client, project.Id, result.Id);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var payload = await response.Content.ReadAsByteArrayAsync();
            payload.Should().Equal(MinimalJpegBytes);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task GetResultImage_WhenSavedImagePathAttemptsTraversal_ShouldReturnNotFound()
    {
        var tempRoot = CreateTempDirectory();
        var parentSecret = Path.Combine(Path.GetDirectoryName(tempRoot)!, $"secret-{Guid.NewGuid():N}.jpg");
        try
        {
            await File.WriteAllBytesAsync(parentSecret, MinimalJpegBytes);
            var project = new Project("TraversalProject");
            var result = new InspectionResult(project.Id, imageId: null);
            result.SetResult(InspectionStatus.NG, 10);
            result.SetSavedImagePath($"../{Path.GetFileName(parentSecret)}");

            await using var host = await ImageEndpointTestHost.CreateAsync(tempRoot, project, result);
            using var response = await SendAuthorizedGetAsync(host.Client, project.Id, result.Id);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            if (File.Exists(parentSecret))
            {
                File.Delete(parentSecret);
            }

            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task GetResultImage_WhenLruCacheHitsWithMatchingAuthority_ShouldReturnCachedImage()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var project = new Project("CacheHitProject");
            var imageId = Guid.NewGuid();
            var result = new InspectionResult(project.Id, imageId: imageId);
            result.SetResult(InspectionStatus.OK, 8);

            var cache = Substitute.For<IImageCacheRepository>();
            cache.GetEntryAsync(imageId).Returns(new CachedImage(
                MinimalJpegBytes,
                "jpg",
                new ResultImageCacheAuthority(project.Id, result.Id)));

            await using var host = await ImageEndpointTestHost.CreateAsync(tempRoot, project, result, cache);
            using var response = await SendAuthorizedGetAsync(host.Client, project.Id, result.Id);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var payload = await response.Content.ReadAsByteArrayAsync();
            payload.Should().Equal(MinimalJpegBytes);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    private static Task<HttpResponseMessage> SendAuthorizedGetAsync(HttpClient client, Guid projectId, Guid resultId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/projects/{projectId}/inspection-results/{resultId}/image");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "desktop-token");
        return client.SendAsync(request);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "ClearVisionImageEndpointTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class ImageEndpointTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private ImageEndpointTestHost(WebApplication app, HttpClient client)
        {
            _app = app;
            Client = client;
        }

        public HttpClient Client { get; }

        public static async Task<ImageEndpointTestHost> CreateAsync(
            string imageSaveRoot,
            Project project,
            InspectionResult result,
            IImageCacheRepository? cache = null)
        {
            var projectRepo = Substitute.For<IProjectRepository>();
            projectRepo.GetByIdAsync(project.Id).Returns(project);

            var resultRepo = Substitute.For<IInspectionResultRepository>();
            resultRepo.GetByIdAsync(result.Id).Returns(result);

            var authService = Substitute.For<IAuthService>();
            authService.GetSessionAsync("desktop-token").Returns(Task.FromResult<ClearVision.Product.Application.Services.UserSession?>(new ClearVision.Product.Application.Services.UserSession
            {
                UserId = "engineer-1",
                Username = "engineer",
                Role = "Engineer",
                ExpiresAt = DateTime.UtcNow.AddMinutes(30)
            }));

            var configService = Substitute.For<IConfigurationService>();
            configService.GetCurrent().Returns(new AppConfig
            {
                Storage = new StorageConfig { ImageSavePath = imageSaveRoot }
            });

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development
            });
            builder.WebHost.UseTestServer();
            builder.Services.AddLogging();
            builder.Services.AddSingleton(authService);
            builder.Services.AddSingleton(projectRepo);
            builder.Services.AddSingleton(resultRepo);
            builder.Services.AddSingleton(cache ?? Substitute.For<IImageCacheRepository>());
            builder.Services.AddSingleton(configService);
            builder.Services.AddSingleton<IInspectionResultImageResolver>(new InspectionResultImageResolver(configService));

            var app = builder.Build();
            app.UseMiddleware<AuthMiddleware>();
            app.MapInspectionResultImageEndpoints();
            await app.StartAsync();

            return new ImageEndpointTestHost(app, app.GetTestClient());
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
