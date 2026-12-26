using System.Net;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Infrastructure.AI.Unsupervised;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class UnsupervisedModelEndpointsTests
{
    [Fact]
    public async Task ModelsCrudAndFolderScan_ForEngineer_ShouldWorkEndToEnd()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cv-unsup-ep-{Guid.NewGuid():N}");
        var sampleDir = Path.Combine(tempRoot, "samples");
        Directory.CreateDirectory(sampleDir);
        await File.WriteAllBytesAsync(Path.Combine(sampleDir, "a.png"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(sampleDir, "b.jpg"), [4, 5, 6]);

        await using var host = await CreateHostAsync(tempRoot, role: "Engineer");
        try
        {
            // Seed a model into global store
            var dir = host.Store.AllocateModelDirectory("unsup_ep_1");
            var artifact = Path.Combine(dir, "variation_model.cvvar");
            await File.WriteAllTextAsync(artifact, "stub");
            host.Store.Upsert(new UnsupervisedModelRecord
            {
                Id = "unsup_ep_1",
                Name = "初始模板",
                Scenario = UnsupervisedScenario.VariationModel,
                OperatorType = "VariationModel",
                ArtifactFileName = "variation_model.cvvar",
                ArtifactPath = artifact,
                ArtifactSha256 = UnsupervisedModelStore.ComputeFileSha256(artifact),
                ArtifactSizeBytes = 4,
                RecommendedThreshold = 0.35,
                ActiveThreshold = 0.35,
                TrainingSampleCount = 12
            });

            // GET /api/unsupervised/models
            using var listRes = await host.Client.GetAsync("/api/unsupervised/models");
            listRes.StatusCode.Should().Be(HttpStatusCode.OK);
            var listJson = await listRes.Content.ReadAsStringAsync();
            listJson.Should().Contain("unsup_ep_1");

            // PUT /api/unsupervised/models/{id}
            using var putRes = await host.Client.PutAsync(
                "/api/unsupervised/models/unsup_ep_1",
                Json(new { name = "校准后模板", activeThreshold = 0.48 }));
            putRes.StatusCode.Should().Be(HttpStatusCode.OK);
            host.Store.GetById("unsup_ep_1")!.ActiveThreshold.Should().Be(0.48);

            // POST /api/unsupervised/folders/scan
            using var scanRes = await host.Client.PostAsync(
                "/api/unsupervised/folders/scan",
                Json(new { folderPath = sampleDir, recursive = false }));
            scanRes.StatusCode.Should().Be(HttpStatusCode.OK);
            using var scanDoc = JsonDocument.Parse(await scanRes.Content.ReadAsStringAsync());
            scanDoc.RootElement.GetProperty("count").GetInt32().Should().Be(2);

            // Reject UNC path
            using var uncRes = await host.Client.PostAsync(
                "/api/unsupervised/folders/scan",
                Json(new { folderPath = @"\\server\share" }));
            uncRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // DELETE /api/unsupervised/models/{id}
            using var delRes = await host.Client.DeleteAsync("/api/unsupervised/models/unsup_ep_1");
            delRes.StatusCode.Should().Be(HttpStatusCode.OK);
            host.Store.GetById("unsup_ep_1").Should().BeNull();
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task WriteEndpoints_ForOperatorRole_ShouldReturnForbidden()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cv-unsup-perm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        await using var host = await CreateHostAsync(tempRoot, role: "Operator");
        try
        {
            var dir = host.Store.AllocateModelDirectory("unsup_op_1");
            var artifact = Path.Combine(dir, "variation_model.cvvar");
            await File.WriteAllTextAsync(artifact, "stub");
            host.Store.Upsert(new UnsupervisedModelRecord
            {
                Id = "unsup_op_1",
                Name = "只读可见模板",
                Scenario = UnsupervisedScenario.VariationModel,
                OperatorType = "VariationModel",
                ArtifactFileName = "variation_model.cvvar",
                ArtifactPath = artifact,
                CompanionModelPath = Path.Combine(dir, "backbone.onnx"),
                CompanionManifestPath = Path.Combine(dir, "backbone.manifest.json"),
                ArtifactSha256 = UnsupervisedModelStore.ComputeFileSha256(artifact),
                ArtifactSizeBytes = 4,
                RecommendedThreshold = 0.35,
                ActiveThreshold = 0.35,
                TrainingSampleCount = 12
            });

            using var listRes = await host.Client.GetAsync("/api/unsupervised/models");
            listRes.StatusCode.Should().Be(HttpStatusCode.OK);
            using var listDoc = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync());
            var listedModel = listDoc.RootElement.GetProperty("models")[0];
            listedModel.GetProperty("artifactFileName").GetString().Should().Be("variation_model.cvvar");
            listedModel.GetProperty("artifactPath").GetString().Should().BeEmpty();
            listedModel.TryGetProperty("companionModelPath", out var listedCompanion).Should().BeTrue();
            listedCompanion.ValueKind.Should().Be(JsonValueKind.Null);

            using var detailRes = await host.Client.GetAsync("/api/unsupervised/models/unsup_op_1");
            detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
            using var detailDoc = JsonDocument.Parse(await detailRes.Content.ReadAsStringAsync());
            detailDoc.RootElement.GetProperty("artifactPath").GetString().Should().BeEmpty();
            detailDoc.RootElement.GetProperty("companionManifestPath").ValueKind.Should().Be(JsonValueKind.Null);

            using var delRes = await host.Client.DeleteAsync("/api/unsupervised/models/any");
            delRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

            using var jobRes = await host.Client.PostAsync(
                "/api/unsupervised/jobs",
                Json(new { name = "x", scenario = "variation_model", okImagePaths = Array.Empty<string>() }));
            jobRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static StringContent Json(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private static async Task<TestHost> CreateHostAsync(string rootDir, string role)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseTestServer();

        var store = new UnsupervisedModelStore(Path.Combine(rootDir, "models"));
        var service = new UnsupervisedTrainingService(store, NullLogger<UnsupervisedTrainingService>.Instance, Path.Combine(rootDir, "uploads"));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(service);

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Items["CurrentUser"] = new UserSession
            {
                UserId = "u1",
                Username = "u1",
                Role = role
            };
            await next();
        });
        app.MapUnsupervisedModelEndpoints();
        await app.StartAsync();
        return new TestHost(app, store);
    }

    private sealed class TestHost(WebApplication app, UnsupervisedModelStore store) : IAsyncDisposable
    {
        public HttpClient Client { get; } = app.GetTestClient();
        public UnsupervisedModelStore Store { get; } = store;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
