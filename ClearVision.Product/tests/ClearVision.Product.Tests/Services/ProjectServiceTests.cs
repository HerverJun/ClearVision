using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Exceptions;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.Operators;
using ClearVision.Product.Tests.TestData;
using ClearVision.Product.Tests.TestSupport;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
[Collection(ProjectSaveCoordinatorTestCollections.ProjectSaveCoordinatorState)]
public class ProjectServiceTests
{
    [Fact]
    public async Task ListSearchAndRecent_ShouldSkipRecoveryRequiredProjectAndReturnHealthyProjects()
    {
        var root = CreateTempPath();
        ProjectSaveCoordinator.ResetStaticStateForTests();
        try
        {
            var repository = Substitute.For<IProjectRepository>();
            var storage = Substitute.For<IProjectFlowStorage>();
            var factory = new OperatorFactory();
            var badProject = new Project("bad");
            var healthyProject = new Project("healthy");
            repository.GetByIdAsync(badProject.Id).Returns(Task.FromResult<Project?>(badProject));
            repository.GetByIdAsync(healthyProject.Id).Returns(Task.FromResult<Project?>(healthyProject));
            repository.GetByIdFreshAsync(badProject.Id).Returns(Task.FromResult<Project?>(badProject));
            repository.GetByIdFreshAsync(healthyProject.Id).Returns(Task.FromResult<Project?>(healthyProject));
            repository.GetByIdForUpdateAsync(badProject.Id).Returns(Task.FromResult<Project?>(badProject));
            repository.GetByIdForUpdateAsync(healthyProject.Id).Returns(Task.FromResult<Project?>(healthyProject));
            repository.GetAllAsync().Returns(Task.FromResult<IEnumerable<Project>>([badProject, healthyProject]));
            repository.SearchAsync("project").Returns(Task.FromResult<IEnumerable<Project>>([badProject, healthyProject]));
            repository.GetRecentlyOpenedAsync(10).Returns(Task.FromResult<IEnumerable<Project>>([badProject, healthyProject]));
            repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
            storage.LoadFlowJsonAsync(Arg.Any<Guid>()).Returns(Task.FromResult<string?>(null));
            var failure = new ThrowingProjectSaveFailureInjector(ProjectSaveFailurePoint.AfterProjectApply, failAlways: true);
            var coordinator = new ProjectSaveCoordinator(repository, storage, transactionRoot: root, failureInjector: failure);
            var service = new ProjectService(repository, storage, factory, null, null, coordinator);
            await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.SaveExistingProjectAsync(new ProjectSaveRequest(
                badProject,
                badProject.PersistenceRevision,
                "bad-renamed",
                null,
                new ProjectGlobalVariableSchema(),
                new ProjectGlobalVariableSchema(),
                null,
                null,
                null)));

            var all = (await service.GetAllAsync()).ToList();
            var search = (await service.SearchAsync("project")).ToList();
            var recent = (await service.GetRecentlyOpenedAsync()).ToList();

            all.Should().ContainSingle(item => item.Id == healthyProject.Id);
            search.Should().ContainSingle(item => item.Id == healthyProject.Id);
            recent.Should().ContainSingle(item => item.Id == healthyProject.Id);
            all.Should().NotContain(item => item.Id == badProject.Id);
            search.Should().NotContain(item => item.Id == badProject.Id);
            recent.Should().NotContain(item => item.Id == badProject.Id);
        }
        finally
        {
            ProjectSaveCoordinator.ResetStaticStateForTests();
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public async Task GetByIdAsync_WhenFlowJsonIsCorrupt_ShouldLogWarningAndFallBackToDatabase()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var logger = new RecordingLogger<ProjectService>();
        var factory = new OperatorFactory();
        var project = new Project("demo");

        repository.GetByIdAsync(Arg.Any<Guid>()).Returns(Task.FromResult<Project?>(project));
        storage.LoadFlowJsonAsync(Arg.Any<Guid>()).Returns(Task.FromResult<string?>("{ invalid json"));

        var sut = new ProjectService(repository, storage, factory, logger);

        var dto = await sut.GetByIdAsync(project.Id);

        dto.Should().NotBeNull();
        dto!.Flow.Should().NotBeNull();
        logger.Entries.Should().Contain(entry =>
            entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning &&
            entry.Message.Contains("Failed to deserialize flow JSON"));
    }

    [Fact]
    public async Task GetByIdAsync_LegacyPixelStatisticsPortsAndDecisionBinding_ShouldMigrateWithoutBreakingIdsOrFractionalResults()
    {
        var project = new Project("legacy-pixel-statistics");
        var pixelOperatorId = Guid.NewGuid();
        var minPortId = Guid.NewGuid();
        var maxPortId = Guid.NewGuid();
        var medianPortId = Guid.NewGuid();
        var nonZeroPortId = Guid.NewGuid();
        var targetOperatorId = Guid.NewGuid();
        var targetInputId = Guid.NewGuid();
        var legacy = new OperatorFlowDto
        {
            Name = "legacy-pixel-statistics-flow",
            Operators =
            [
                new OperatorDto
                {
                    Id = pixelOperatorId,
                    Name = "Pixel Statistics",
                    Type = OperatorType.PixelStatistics,
                    OutputPorts =
                    [
                        Port(Guid.NewGuid(), "Mean", PortDirection.Output, PortDataType.Float),
                        Port(Guid.NewGuid(), "StdDev", PortDirection.Output, PortDataType.Float),
                        Port(minPortId, "Min", PortDirection.Output, PortDataType.Integer),
                        Port(maxPortId, "Max", PortDirection.Output, PortDataType.Integer),
                        Port(medianPortId, "Median", PortDirection.Output, PortDataType.Integer),
                        Port(nonZeroPortId, "NonZeroCount", PortDirection.Output, PortDataType.Integer)
                    ]
                },
                new OperatorDto
                {
                    Id = targetOperatorId,
                    Name = "Legacy Branch",
                    Type = OperatorType.ConditionalBranch,
                    InputPorts = [Port(targetInputId, "Value", PortDirection.Input, PortDataType.Any)]
                }
            ],
            Connections =
            [
                new OperatorConnectionDto
                {
                    Id = Guid.NewGuid(),
                    SourceOperatorId = pixelOperatorId,
                    SourcePortId = minPortId,
                    TargetOperatorId = targetOperatorId,
                    TargetPortId = targetInputId
                }
            ],
            DecisionConfiguration = new DecisionConfiguration
            {
                FinalDecisionBinding = new FinalDecisionBinding
                {
                    SourceOperatorId = pixelOperatorId,
                    SourceOutputPortId = minPortId,
                    SourceOutputName = "Min",
                    DataType = DecisionValueType.Integer,
                    Rule = DecisionInterpretationRule.NumericComparison,
                    Comparator = DecisionComparator.LessThan,
                    Threshold = 0.5
                }
            }
        };
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(JsonSerializer.Serialize(legacy)));
        var service = new ProjectService(repository, storage, new OperatorFactory());

        var loaded = await service.GetByIdAsync(project.Id);

        var migratedPixel = loaded!.Flow!.Operators.Single(op => op.Id == pixelOperatorId);
        migratedPixel.OutputPorts.Single(port => port.Name == "Min").Should().Match<PortDto>(port => port.Id == minPortId && port.DataType == PortDataType.Float);
        migratedPixel.OutputPorts.Single(port => port.Name == "Max").Should().Match<PortDto>(port => port.Id == maxPortId && port.DataType == PortDataType.Float);
        migratedPixel.OutputPorts.Single(port => port.Name == "Median").Should().Match<PortDto>(port => port.Id == medianPortId && port.DataType == PortDataType.Float);
        migratedPixel.OutputPorts.Single(port => port.Name == "NonZeroCount").Should().Match<PortDto>(port => port.Id == nonZeroPortId && port.DataType == PortDataType.Integer);
        loaded.Flow.Connections.Should().ContainSingle(connection => connection.SourcePortId == minPortId && connection.TargetPortId == targetInputId);
        loaded.Flow.DecisionConfiguration!.FinalDecisionBinding!.DataType.Should().Be(DecisionValueType.Float);

        var savedJson = JsonSerializer.Serialize(loaded.Flow);
        var reloadedFlow = JsonSerializer.Deserialize<OperatorFlowDto>(savedJson)!.ToEntity();
        var reloadedPixel = reloadedFlow.Operators.Single(op => op.Id == pixelOperatorId);
        reloadedPixel.OutputPorts.Single(port => port.Name == "Min").Id.Should().Be(minPortId);
        reloadedFlow.Connections.Should().ContainSingle(connection => connection.SourcePortId == minPortId);
        FinalDecisionResolver.Validate(reloadedFlow).Should().BeEmpty();

        using var image = new ImageWrapper(new Mat(2, 2, MatType.CV_32FC1));
        image.GetMat().Set(0, 0, 0.25f);
        image.GetMat().Set(0, 1, 1.25f);
        image.GetMat().Set(1, 0, 2.50f);
        image.GetMat().Set(1, 1, 3.75f);
        var execution = await new PixelStatisticsOperator(Substitute.For<ILogger<PixelStatisticsOperator>>())
            .ExecuteAsync(reloadedPixel, TestHelpers.CreateImageInputs(image));
        execution.IsSuccess.Should().BeTrue(execution.ErrorMessage);
        Convert.ToDouble(execution.OutputData!["Min"]).Should().Be(0.25);

        var decision = FinalDecisionResolver.Resolve(reloadedFlow, new FlowExecutionResult
        {
            IsSuccess = true,
            OperatorResults =
            [
                new OperatorExecutionResult
                {
                    OperatorId = pixelOperatorId,
                    IsSuccess = true,
                    OutputData = execution.OutputData
                }
            ]
        });
        decision.Decision.Should().Be(DecisionOutcome.Ok);
    }

    [Fact]
    public async Task GetByIdAsync_LegacyPlaceholderPorts_ShouldPreserveIdsAndConnectionSemantics()
    {
        var project = new Project("legacy-placeholder-ports");
        var sourceOperatorId = Guid.NewGuid();
        var sourcePortId = Guid.NewGuid();
        var targetOperatorId = Guid.NewGuid();
        var firstTargetPortId = Guid.NewGuid();
        var secondTargetPortId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var legacy = new OperatorFlowDto
        {
            Name = "legacy-placeholder-flow",
            Operators =
            [
                new OperatorDto
                {
                    Id = sourceOperatorId,
                    Name = "Image Acquisition",
                    Type = OperatorType.ImageAcquisition,
                    OutputPorts = [Port(sourcePortId, "Image", PortDirection.Output, PortDataType.Image)]
                },
                new OperatorDto
                {
                    Id = targetOperatorId,
                    Name = "String Format",
                    Type = OperatorType.StringFormat,
                    InputPorts =
                    [
                        Port(firstTargetPortId, "input", PortDirection.Input, PortDataType.Any),
                        Port(secondTargetPortId, "input", PortDirection.Input, PortDataType.Any)
                    ]
                }
            ],
            Connections =
            [
                new OperatorConnectionDto
                {
                    Id = connectionId,
                    SourceOperatorId = sourceOperatorId,
                    SourcePortId = sourcePortId,
                    TargetOperatorId = targetOperatorId,
                    TargetPortId = secondTargetPortId
                }
            ]
        };
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(JsonSerializer.Serialize(legacy)));
        var service = new ProjectService(repository, storage, new OperatorFactory());

        var loaded = await service.GetByIdAsync(project.Id);

        var target = loaded!.Flow!.Operators.Single(op => op.Id == targetOperatorId);
        target.InputPorts.Select(port => (port.Id, port.Name)).Should().Equal(
            (firstTargetPortId, "Arg1"),
            (secondTargetPortId, "Arg2"));
        loaded.Flow.Connections.Should().ContainSingle(connection =>
            connection.Id == connectionId && connection.TargetPortId == secondTargetPortId);

        var entity = loaded.Flow.ToEntity();
        entity.Connections.Should().ContainSingle(connection => connection.TargetPortId == secondTargetPortId);
    }

    [Fact]
    public async Task GetByIdAsync_WhenConnectionPortCannotBeMapped_ShouldFailClosed()
    {
        var project = new Project("unmappable-port");
        var sourceOperatorId = Guid.NewGuid();
        var sourcePortId = Guid.NewGuid();
        var targetOperatorId = Guid.NewGuid();
        var missingTargetPortId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var legacy = new OperatorFlowDto
        {
            Name = "unmappable-port-flow",
            Operators =
            [
                new OperatorDto
                {
                    Id = sourceOperatorId,
                    Name = "Image Acquisition",
                    Type = OperatorType.ImageAcquisition,
                    OutputPorts = [Port(sourcePortId, "Image", PortDirection.Output, PortDataType.Image)]
                },
                new OperatorDto
                {
                    Id = targetOperatorId,
                    Name = "String Format",
                    Type = OperatorType.StringFormat,
                    InputPorts = []
                }
            ],
            Connections =
            [
                new OperatorConnectionDto
                {
                    Id = connectionId,
                    SourceOperatorId = sourceOperatorId,
                    SourcePortId = sourcePortId,
                    TargetOperatorId = targetOperatorId,
                    TargetPortId = missingTargetPortId
                }
            ]
        };
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(JsonSerializer.Serialize(legacy)));
        var service = new ProjectService(repository, storage, new OperatorFactory());

        var act = () => service.GetByIdAsync(project.Id);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"*input port ID '{missingTargetPortId}'*historical port list is empty*");
    }

    [Fact]
    public async Task GetByIdAsync_WhenProjectHasNoAssets_ShouldReturnEmptyProjectAssets()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var assets = new RecordingProjectAssetStorage();
        var project = new Project("demo");
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(null));
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, projectAssetStorage: assets);

        var dto = await sut.GetByIdAsync(project.Id);

        dto.Should().NotBeNull();
        dto!.Assets.Should().NotBeNull();
        dto.Assets.CalibrationAssets.Should().BeEmpty();
        dto.Assets.SpatialAssets.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAndLoadAsync_ShouldCanonicalizeCameraAliasBeforeRealExecute()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        Project? persistedProject = null;
        string? persistedFlowJson = null;
        repository.AddAsync(Arg.Do<Project>(project => persistedProject = project))
            .Returns(callInfo => Task.FromResult(callInfo.Arg<Project>()));
        storage.SaveFlowJsonAsync(
                Arg.Any<Guid>(),
                Arg.Do<string>(json => persistedFlowJson = json),
                Arg.Any<long>())
            .Returns(Task.CompletedTask);
        var service = new ProjectService(repository, storage, new OperatorFactory());
        var request = new CreateProjectRequest
        {
            Name = "camera-alias-round-trip",
            Flow = new OperatorFlowDto
            {
                Name = "camera-alias-flow",
                Operators =
                [
                    new OperatorDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "camera",
                        Type = OperatorType.ImageAcquisition,
                        Parameters =
                        [
                            new ParameterDto
                            {
                                Id = Guid.NewGuid(),
                                Name = "SourceType",
                                DisplayName = "SourceType",
                                DataType = "enum",
                                Value = "Camera",
                                DefaultValue = "File"
                            },
                            new ParameterDto
                            {
                                Id = Guid.NewGuid(),
                                Name = "CameraBindingId",
                                DisplayName = "CameraBindingId",
                                DataType = "string",
                                Value = "line-camera-01"
                            }
                        ]
                    }
                ]
            }
        };

        var created = await service.CreateAsync(request);
        persistedProject.Should().NotBeNull();
        persistedFlowJson.Should().NotBeNullOrWhiteSpace();
        persistedFlowJson.Should().NotContain("CameraBindingId");
        repository.GetByIdAsync(created.Id).Returns(Task.FromResult<Project?>(persistedProject));
        storage.LoadFlowJsonAsync(created.Id).Returns(Task.FromResult(persistedFlowJson));

        var loaded = await service.GetByIdAsync(created.Id);
        var cameraOperator = loaded!.Flow!.ToEntity().Operators.Single();
        cameraOperator.Parameters.Should().ContainSingle(parameter => parameter.Name == "CameraId")
            .Which.Value.Should().Be("line-camera-01");

        using var cameraMat = new Mat(5, 7, MatType.CV_8UC3, new Scalar(10, 20, 30));
        var camera = Substitute.For<ICamera>();
        camera.SetExposureTimeAsync(Arg.Any<double>()).Returns(Task.CompletedTask);
        camera.SetGainAsync(Arg.Any<double>()).Returns(Task.CompletedTask);
        camera.AcquireSingleFrameAsync().Returns(Task.FromResult(cameraMat.ToBytes(".png")));
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns(
        [
            new CameraBindingConfig
            {
                Id = "line-camera-01",
                SerialNumber = "SN-CANONICAL",
                IsEnabled = true
            }
        ]);
        var cameraLease = Substitute.For<ICameraLease>();
        cameraLease.Camera.Returns(camera);
        cameraManager.AcquireByBindingLeaseAsync(
                "line-camera-01",
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(cameraLease));
        var executor = new ImageAcquisitionOperator(
            Substitute.For<ILogger<ImageAcquisitionOperator>>(),
            cameraManager);

        var execution = await executor.ExecuteAsync(cameraOperator, new Dictionary<string, object>());

        execution.IsSuccess.Should().BeTrue(execution.ErrorMessage);
        await cameraManager.Received(1).AcquireByBindingLeaseAsync(
            "line-camera-01",
            Arg.Any<CancellationToken>());
        (execution.OutputData!["Image"] as ImageWrapper)?.Release();
    }

    [Fact]
    public async Task CreateAndLoadAsync_ShouldKeepExplicitCanonicalCameraDefaultOverConflictingAlias()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        Project? persistedProject = null;
        string? persistedFlowJson = null;
        repository.AddAsync(Arg.Do<Project>(project => persistedProject = project))
            .Returns(callInfo => Task.FromResult(callInfo.Arg<Project>()));
        storage.SaveFlowJsonAsync(
                Arg.Any<Guid>(),
                Arg.Do<string>(json => persistedFlowJson = json),
                Arg.Any<long>())
            .Returns(Task.CompletedTask);
        var service = new ProjectService(repository, storage, new OperatorFactory());
        var request = new CreateProjectRequest
        {
            Name = "camera-canonical-default-round-trip",
            Flow = new OperatorFlowDto
            {
                Name = "camera-canonical-default-flow",
                Operators =
                [
                    new OperatorDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "camera",
                        Type = OperatorType.ImageAcquisition,
                        Parameters =
                        [
                            new ParameterDto
                            {
                                Id = Guid.NewGuid(),
                                Name = "SourceType",
                                DisplayName = "SourceType",
                                DataType = "enum",
                                Value = "Camera",
                                DefaultValue = "File"
                            },
                            new ParameterDto
                            {
                                Id = Guid.NewGuid(),
                                Name = "CameraId",
                                DisplayName = "CameraId",
                                DataType = "cameraBinding",
                                Value = string.Empty,
                                DefaultValue = string.Empty
                            },
                            new ParameterDto
                            {
                                Id = Guid.NewGuid(),
                                Name = "CameraBindingId",
                                DisplayName = "CameraBindingId",
                                DataType = "string",
                                Value = "line-camera-01"
                            }
                        ]
                    }
                ]
            }
        };

        var created = await service.CreateAsync(request);
        persistedProject.Should().NotBeNull();
        persistedFlowJson.Should().NotContain("CameraBindingId");
        repository.GetByIdAsync(created.Id).Returns(Task.FromResult<Project?>(persistedProject));
        storage.LoadFlowJsonAsync(created.Id).Returns(Task.FromResult(persistedFlowJson));

        var loaded = await service.GetByIdAsync(created.Id);
        var cameraOperator = loaded!.Flow!.ToEntity().Operators.Single();
        cameraOperator.Parameters.Should().ContainSingle(parameter => parameter.Name == "CameraId")
            .Which.Value.Should().Be(string.Empty);
        cameraOperator.Parameters.Should().NotContain(parameter => parameter.Name == "CameraBindingId");
    }

    [Fact]
    public async Task ImageAcquisitionRuntime_ShouldKeepARealCanonicalDefaultOverAConflictingAlias()
    {
        var @operator = new Operator("camera", OperatorType.ImageAcquisition, 0, 0);
        @operator.AddParameter(new Parameter(
            Guid.NewGuid(), "SourceType", "SourceType", string.Empty, "enum", "Camera"));
        @operator.AddParameter(new Parameter(
            Guid.NewGuid(), "CameraId", "CameraId", string.Empty, "cameraBinding", string.Empty));
        @operator.AddParameter(new Parameter(
            Guid.NewGuid(), "CameraBindingId", "CameraBindingId", string.Empty, "cameraBinding", "line-camera-01"));

        var cameraManager = Substitute.For<ICameraManager>();
        var executor = new ImageAcquisitionOperator(
            Substitute.For<ILogger<ImageAcquisitionOperator>>(),
            cameraManager);

        var execution = await executor.ExecuteAsync(@operator, new Dictionary<string, object>());

        execution.IsSuccess.Should().BeFalse();
        execution.ErrorMessage.Should().Contain("未选择相机");
        await cameraManager.DidNotReceive().GetOrCreateByBindingAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task CreateAndLoadAsync_ShouldCanonicalizeImageSaveAliasesBeforeRealExecute()
    {
        var outputDirectory = CreateTempPath();
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        Project? persistedProject = null;
        string? persistedFlowJson = null;
        repository.AddAsync(Arg.Do<Project>(project => persistedProject = project))
            .Returns(callInfo => Task.FromResult(callInfo.Arg<Project>()));
        storage.SaveFlowJsonAsync(
                Arg.Any<Guid>(),
                Arg.Do<string>(json => persistedFlowJson = json),
                Arg.Any<long>())
            .Returns(Task.CompletedTask);
        var service = new ProjectService(repository, storage, new OperatorFactory());
        var request = new CreateProjectRequest
        {
            Name = "image-save-alias-round-trip",
            Flow = new OperatorFlowDto
            {
                Name = "image-save-alias-flow",
                Operators =
                [
                    new OperatorDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "save-image",
                        Type = OperatorType.ImageSave,
                        Parameters =
                        [
                            LegacyParameter("FolderPath", "string", outputDirectory),
                            LegacyParameter("FileName", "string", "round_trip_{Guid}.jpg"),
                            LegacyParameter("JpegQuality", "int", 82)
                        ]
                    }
                ]
            }
        };

        var created = await service.CreateAsync(request);
        persistedProject.Should().NotBeNull();
        persistedFlowJson.Should().NotBeNullOrWhiteSpace();
        persistedFlowJson.Should().NotContain("\"FolderPath\"");
        persistedFlowJson.Should().NotContain("\"FileName\"");
        persistedFlowJson.Should().NotContain("\"JpegQuality\"");
        repository.GetByIdAsync(created.Id).Returns(Task.FromResult<Project?>(persistedProject));
        storage.LoadFlowJsonAsync(created.Id).Returns(Task.FromResult(persistedFlowJson));

        var loaded = await service.GetByIdAsync(created.Id);
        var saveOperator = loaded!.Flow!.ToEntity().Operators.Single();
        saveOperator.Parameters.Should().ContainSingle(parameter => parameter.Name == "Directory")
            .Which.Value.Should().Be(outputDirectory);
        saveOperator.Parameters.Should().ContainSingle(parameter => parameter.Name == "FileNameTemplate")
            .Which.Value.Should().Be("round_trip_{Guid}.jpg");
        saveOperator.Parameters.Should().ContainSingle(parameter => parameter.Name == "Quality")
            .Which.Value.Should().Be(82L);

        var image = TestHelpers.CreateTestImage(12, 8);
        try
        {
            var executor = new ImageSaveOperator(Substitute.For<ILogger<ImageSaveOperator>>());
            executor.ValidateParameters(saveOperator).IsValid.Should().BeTrue();

            var execution = await executor.ExecuteAsync(
                saveOperator,
                TestHelpers.CreateImageInputs(image));

            execution.IsSuccess.Should().BeTrue(execution.ErrorMessage);
            var filePath = execution.OutputData!["FilePath"].Should().BeOfType<string>().Subject;
            Path.GetDirectoryName(filePath).Should().Be(outputDirectory);
            Path.GetFileName(filePath).Should().MatchRegex("^round_trip_[0-9a-f]{32}\\.jpg$");
            File.Exists(filePath).Should().BeTrue();
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }

            DeleteDirectoryIfExists(outputDirectory);
        }

        static ParameterDto LegacyParameter(string name, string dataType, object value) => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            DisplayName = name,
            DataType = dataType,
            Value = value
        };
    }

    [Fact]
    public async Task CreateAndLoadAsync_WhenResetThresholdIsAbsent_ShouldExecuteWithMetadataDefault()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        Project? persistedProject = null;
        string? persistedFlowJson = null;
        repository.AddAsync(Arg.Do<Project>(project => persistedProject = project))
            .Returns(callInfo => Task.FromResult(callInfo.Arg<Project>()));
        storage.SaveFlowJsonAsync(
                Arg.Any<Guid>(),
                Arg.Do<string>(json => persistedFlowJson = json),
                Arg.Any<long>())
            .Returns(Task.CompletedTask);
        var service = new ProjectService(repository, storage, new OperatorFactory());
        var request = new CreateProjectRequest
        {
            Name = "default-fallback-round-trip",
            Flow = new OperatorFlowDto
            {
                Name = "default-fallback-flow",
                Operators =
                [
                    new OperatorDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "counter",
                        Type = OperatorType.VariableIncrement,
                        Parameters =
                        [
                            Parameter("Scope", "enum", "Run"),
                            Parameter("VariableName", "string", "counter"),
                            Parameter("Delta", "int", 1),
                            Parameter("ResetCondition", "enum", "GreaterThan"),
                            Parameter("ResetValue", "int", 0)
                        ]
                    }
                ]
            }
        };

        var created = await service.CreateAsync(request);
        persistedProject.Should().NotBeNull();
        persistedFlowJson.Should().NotBeNullOrWhiteSpace();
        repository.GetByIdAsync(created.Id).Returns(Task.FromResult<Project?>(persistedProject));
        storage.LoadFlowJsonAsync(created.Id).Returns(Task.FromResult(persistedFlowJson));

        var loaded = await service.GetByIdAsync(created.Id);
        var counterOperator = loaded!.Flow!.ToEntity().Operators.Single();
        counterOperator.Parameters.Should().ContainSingle(parameter => parameter.Name == "ResetThreshold")
            .Which.Value.Should().Be(100L);
        var context = new VariableContext();
        context.SetValue("counter", 50L);
        var executor = new VariableIncrementOperator(
            Substitute.For<ILogger<VariableIncrementOperator>>(),
            context);

        var execution = await executor.ExecuteAsync(counterOperator);

        execution.IsSuccess.Should().BeTrue(execution.ErrorMessage);
        execution.OutputData!["WasReset"].Should().Be(false);
        execution.OutputData["NewValue"].Should().Be(51L);

        static ParameterDto Parameter(string name, string dataType, object value) => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            DisplayName = name,
            DataType = dataType,
            Value = value
        };
    }

    [Fact]
    public async Task GetByIdAsync_WhenProjectIsNotActive_ShouldNotLoadFlowJsonOrAssets()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var assets = Substitute.For<IProjectAssetStorage>();
        var projectId = Guid.NewGuid();
        repository.GetByIdAsync(projectId).Returns(Task.FromResult<Project?>(null));
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, projectAssetStorage: assets);

        var dto = await sut.GetByIdAsync(projectId);

        dto.Should().BeNull();
        await storage.DidNotReceive().LoadFlowJsonAsync(projectId);
        await assets.DidNotReceive().LoadAssetsAsync(projectId);
    }

    [Fact]
    public async Task ProjectJsonSerializer_WhenAssetsFieldIsMissing_ShouldDeserializeEmptyAssets()
    {
        var serializer = new ProjectJsonSerializer();
        var bytes = Encoding.UTF8.GetBytes("""
            {
              "id": "11111111-1111-1111-1111-111111111111",
              "name": "legacy",
              "version": "1.0.0",
              "persistenceRevision": 7,
              "globalSettings": {},
              "globalVariables": { "variables": [] },
              "createdAt": "2026-07-04T00:00:00Z"
            }
            """);

        var dto = await serializer.DeserializeAsync(bytes);

        dto.Should().NotBeNull();
        dto!.Assets.Should().NotBeNull();
        dto.Assets.CalibrationAssets.Should().BeEmpty();
        dto.Assets.SpatialAssets.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveCalibrationAssetAsync_WhenDraftCandidateIsAccepted_ShouldPersistAuthorityAsset()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var assetStorage = new RecordingProjectAssetStorage();
        var project = new Project("demo");
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(null));
        var coordinator = new ProjectSaveCoordinator(repository, storage, projectAssetStorage: assetStorage);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, coordinator, assetStorage);
        var payload = CreateCalibrationPayload();

        var response = await sut.SaveCalibrationAssetAsync(project.Id, new ProjectCalibrationAssetSaveRequest
        {
            ExpectedPersistenceRevision = 0,
            SourceDraftSessionId = "draft-1",
            TargetNodeId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            ImageIdentity = "image-hash",
            Payload = payload
        });

        response.PersistenceRevision.Should().Be(1);
        response.Asset.AssetId.Should().NotBeNullOrWhiteSpace();
        response.Asset.SourceDraftSessionId.Should().Be("draft-1");
        response.Asset.ContentHash.Should().Be(ProjectAssetJson.ComputePayloadHash(payload));
        assetStorage.Metadata!.PersistenceRevision.Should().Be(1);
        assetStorage.Assets.CalibrationAssets.Should().ContainSingle()
            .Which.Status.Should().Be("authority");
    }

    [Fact]
    public async Task CreateAsync_ShouldPersistImportedAssetsAndStationUiProfile()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var assetStorage = new RecordingProjectAssetStorage();
        Project? persistedProject = null;
        repository.AddAsync(Arg.Do<Project>(p => persistedProject = p))
            .Returns(ci => Task.FromResult(ci.Arg<Project>()));

        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, projectAssetStorage: assetStorage);
        var request = new CreateProjectRequest
        {
            Name = "imported-project-with-assets",
            Description = "with calibration & ui profile",
            Assets = new ProjectAssetsDto
            {
                CalibrationAssets =
                [
                    new ProjectCalibrationAssetDto
                    {
                        AssetId = "cal-1",
                        Kind = "CalibrationBundleV2",
                        Version = "1",
                        Payload = CreateCalibrationPayload()
                    }
                ]
            },
            StationUiProfile = new StationUiProfile
            {
                Preset = StationUiPreset.Operator,
                HighlightedOutputs = ["WidthMm"]
            }
        };

        var created = await sut.CreateAsync(request);

        created.Assets.CalibrationAssets.Should().ContainSingle(a => a.AssetId == "cal-1");
        assetStorage.Assets.CalibrationAssets.Should().ContainSingle(a => a.AssetId == "cal-1");
        created.StationUiProfile.Should().NotBeNull();
        created.StationUiProfile!.Preset.Should().Be(StationUiPreset.Operator);
        created.StationUiProfile.HighlightedOutputs.Should().Equal("WidthMm");
        persistedProject.Should().NotBeNull();
        persistedProject!.GetStationUiProfile()!.Preset.Should().Be(StationUiPreset.Operator);
    }

    [Fact]
    public async Task CloneProjectAsync_ShouldDeepCopyFlowVariablesAssetsAndStationUiProfile()
    {
        var root = CreateTempPath();
        try
        {
            var repository = Substitute.For<IProjectRepository>();
            var storage = new JsonFileProjectFlowStorage(Path.Combine(root, "flows"));
            var assetStorage = new JsonFileProjectAssetStorage(Path.Combine(root, "assets"));
            var coordinator = new ProjectSaveCoordinator(
                repository,
                storage,
                transactionRoot: Path.Combine(root, "tx"),
                projectAssetStorage: assetStorage);
            var sourceProject = new Project("source-project", "source-desc");
            sourceProject.SetStationUiProfile(new StationUiProfile
            {
                Preset = StationUiPreset.Engineer,
                HighlightedOutputs = ["Score"]
            });
            sourceProject.SetGlobalSetting("CustomKey", "CustomValue");
            var sourceFlow = new OperatorFlowDto
            {
                Id = sourceProject.Id,
                Name = "MainFlow",
                Operators =
                [
                    new OperatorDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "Comment",
                        Type = OperatorType.Comment
                    }
                ]
            };
            await storage.SaveFlowJsonAsync(sourceProject.Id, JsonSerializer.Serialize(sourceFlow), 0);
            var initialAssets = new ProjectAssetsDto
            {
                CalibrationAssets =
                [
                    new ProjectCalibrationAssetDto
                    {
                        AssetId = "cal-clone",
                        Kind = "CalibrationBundleV2",
                        Version = "1",
                        Payload = CreateCalibrationPayload()
                    }
                ]
            };
            await assetStorage.SaveAssetsAsync(
                sourceProject.Id,
                initialAssets,
                0,
                Guid.NewGuid(),
                ProjectAssetJson.ComputeAssetsHash(initialAssets));

            Project? clonedEntity = null;
            repository.GetByIdAsync(sourceProject.Id).Returns(Task.FromResult<Project?>(sourceProject));
            repository.GetByIdForUpdateAsync(Arg.Any<Guid>())
                .Returns(ci => ci.Arg<Guid>() == sourceProject.Id ? sourceProject : clonedEntity);
            repository.FindConflictingFlowIdentitiesAsync(
                    Arg.Any<Guid>(),
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<IReadOnlyCollection<Guid>>())
                .Returns(ci => Task.FromResult(new FlowIdentityConflicts(
                    sourceFlow.Operators.Select(o => o.Id).ToHashSet(),
                    new HashSet<Guid>(),
                    new HashSet<Guid>(),
                    new HashSet<Guid>())));
            repository.AddAsync(Arg.Do<Project>(p => clonedEntity = p))
                .Returns(ci => Task.FromResult(ci.Arg<Project>()));
            repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);

            var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, coordinator, assetStorage);

            var cloned = await sut.CloneProjectAsync(sourceProject.Id, new CloneProjectRequest
            {
                Name = "cloned-project"
            });

            cloned.Id.Should().NotBe(sourceProject.Id);
            cloned.Name.Should().Be("cloned-project");
            cloned.Flow!.Operators.Should().ContainSingle();
            cloned.Flow.Operators[0].Id.Should().NotBe(sourceFlow.Operators[0].Id);
            cloned.Assets.CalibrationAssets.Should().ContainSingle(a => a.AssetId == "cal-clone");
            cloned.StationUiProfile.Should().NotBeNull();
            cloned.StationUiProfile!.Preset.Should().Be(StationUiPreset.Engineer);
            cloned.GlobalSettings.Should().ContainKey("CustomKey").WhoseValue.Should().Be("CustomValue");
        }
        finally
        {
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public async Task SaveProjectBundleAsync_ShouldPersistStationUiProfileAndCheckRevision()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var project = new Project("bundle-project");
        project.SetPersistenceRevision(2);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);

        var sut = new ProjectService(repository, storage, new OperatorFactory());

        var staleAct = () => sut.SaveProjectBundleAsync(project.Id, new SaveProjectBundleRequest
        {
            ExpectedPersistenceRevision = 1,
            StationUiProfile = new StationUiProfile { Preset = StationUiPreset.Operator }
        });
        await staleAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*PSV011*");

        var updated = await sut.SaveProjectBundleAsync(project.Id, new SaveProjectBundleRequest
        {
            ExpectedPersistenceRevision = 2,
            Name = "bundle-renamed",
            StationUiProfile = new StationUiProfile
            {
                Preset = StationUiPreset.Operator,
                HighlightedOutputs = ["Diameter"]
            }
        });

        updated.Name.Should().Be("bundle-renamed");
        updated.PersistenceRevision.Should().Be(3);
        updated.StationUiProfile.Should().NotBeNull();
        updated.StationUiProfile!.Preset.Should().Be(StationUiPreset.Operator);
        project.GetStationUiProfile()!.HighlightedOutputs.Should().Equal("Diameter");
    }

    [Fact]
    public async Task SaveProjectBundleAsync_WhenProjectHasCalibrationAssetsAndOnlyStationUiProfileChanges_ShouldAdvanceAssetMetadataAndAllowSubsequentContentSave()
    {
        var root = CreateTempPath();
        ProjectSaveCoordinator.ResetStaticStateForTests();
        try
        {
            var repository = Substitute.For<IProjectRepository>();
            var storage = new RecordingProjectFlowStorage();
            var assetStorage = new RecordingProjectAssetStorage();
            var coordinator = new ProjectSaveCoordinator(
                repository,
                storage,
                transactionRoot: root,
                projectAssetStorage: assetStorage);
            Project? persisted = null;
            repository.AddAsync(Arg.Do<Project>(p => persisted = p))
                .Returns(ci => Task.FromResult(ci.Arg<Project>()));
            repository.GetByIdAsync(Arg.Any<Guid>()).Returns(_ => Task.FromResult(persisted));
            repository.GetByIdForUpdateAsync(Arg.Any<Guid>()).Returns(_ => Task.FromResult(persisted));
            repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
            repository.FindConflictingFlowIdentitiesAsync(
                    Arg.Any<Guid>(),
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<IReadOnlyCollection<Guid>>())
                .Returns(FlowIdentityConflicts.Empty);

            var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, coordinator, assetStorage);
            var created = await sut.CreateAsync(new CreateProjectRequest
            {
                Name = "bundle-assets-project",
                Flow = new OperatorFlowDto
                {
                    Name = "MainFlow",
                    Operators =
                    [
                        new OperatorDto
                        {
                            Id = Guid.NewGuid(),
                            Name = "Comment",
                            Type = OperatorType.Comment
                        }
                    ]
                },
                Assets = new ProjectAssetsDto
                {
                    CalibrationAssets =
                    [
                        new ProjectCalibrationAssetDto
                        {
                            AssetId = "cal-bundle-1",
                            Kind = "CalibrationBundleV2",
                            Version = "1",
                            Payload = CreateCalibrationPayload()
                        }
                    ]
                }
            });

            created.PersistenceRevision.Should().Be(0);
            assetStorage.Metadata.Should().NotBeNull();
            assetStorage.Metadata!.PersistenceRevision.Should().Be(0);

            var afterUiSave = await sut.SaveProjectBundleAsync(created.Id, new SaveProjectBundleRequest
            {
                ExpectedPersistenceRevision = 0,
                StationUiProfile = new StationUiProfile
                {
                    Preset = StationUiPreset.Operator,
                    HighlightedOutputs = ["WidthMm"]
                }
            });

            afterUiSave.PersistenceRevision.Should().Be(1);
            afterUiSave.StationUiProfile.Should().NotBeNull();
            afterUiSave.StationUiProfile!.Preset.Should().Be(StationUiPreset.Operator);
            assetStorage.Metadata!.PersistenceRevision.Should().Be(1);
            assetStorage.Assets.CalibrationAssets.Should().ContainSingle()
                .Which.ProjectRevision.Should().Be(1);

            var afterContentSave = await sut.UpdateAsync(created.Id, new UpdateProjectRequest
            {
                ExpectedPersistenceRevision = afterUiSave.PersistenceRevision,
                Name = "bundle-assets-renamed",
                Flow = new OperatorFlowDto
                {
                    Id = created.Id,
                    Name = "UpdatedFlow",
                    Operators =
                    [
                        new OperatorDto
                        {
                            Id = Guid.NewGuid(),
                            Name = "ResultOutput",
                            Type = OperatorType.ResultOutput
                        }
                    ]
                }
            });

            afterContentSave.Name.Should().Be("bundle-assets-renamed");
            afterContentSave.PersistenceRevision.Should().Be(2);
            assetStorage.Metadata!.PersistenceRevision.Should().Be(2);
            assetStorage.Assets.CalibrationAssets.Should().ContainSingle()
                .Which.ProjectRevision.Should().Be(2);
        }
        finally
        {
            ProjectSaveCoordinator.ResetStaticStateForTests();
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public async Task SaveProjectBundleAsync_WhenStaleOrConcurrentRevisionWithContentAndProfile_ShouldReturnPsv011WithoutOverwriting()
    {
        var root = CreateTempPath();
        ProjectSaveCoordinator.ResetStaticStateForTests();
        try
        {
            var repository = Substitute.For<IProjectRepository>();
            var storage = new RecordingProjectFlowStorage();
            var coordinator = new ProjectSaveCoordinator(repository, storage, transactionRoot: root);
            var project = new Project("bundle-concurrency");
            project.SetPersistenceRevision(2);
            project.SetStationUiProfile(new StationUiProfile
            {
                Preset = StationUiPreset.Engineer,
                HighlightedOutputs = ["Initial"]
            });

            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var getForUpdateCount = 0;

            repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
            repository.GetByIdForUpdateAsync(project.Id).Returns(async _ =>
            {
                if (Interlocked.Increment(ref getForUpdateCount) == 2)
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task;
                }

                return project;
            });
            repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);

            var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, coordinator);

            var staleAct = () => sut.SaveProjectBundleAsync(project.Id, new SaveProjectBundleRequest
            {
                ExpectedPersistenceRevision = 1,
                Name = "stale-name",
                StationUiProfile = new StationUiProfile
                {
                    Preset = StationUiPreset.Operator,
                    HighlightedOutputs = ["Stale"]
                }
            });
            await staleAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*PSV011*");
            project.Name.Should().Be("bundle-concurrency");
            project.PersistenceRevision.Should().Be(2);
            project.GetStationUiProfile()!.Preset.Should().Be(StationUiPreset.Engineer);

            var winnerTask = sut.SaveProjectBundleAsync(project.Id, new SaveProjectBundleRequest
            {
                ExpectedPersistenceRevision = 2,
                Name = "winner-name",
                StationUiProfile = new StationUiProfile
                {
                    Preset = StationUiPreset.Operator,
                    HighlightedOutputs = ["Winner"]
                }
            });

            await firstEntered.Task;

            var loserTask = sut.SaveProjectBundleAsync(project.Id, new SaveProjectBundleRequest
            {
                ExpectedPersistenceRevision = 2,
                Name = "loser-name",
                StationUiProfile = new StationUiProfile
                {
                    Preset = StationUiPreset.Engineer,
                    HighlightedOutputs = ["Loser"]
                }
            });

            releaseFirst.TrySetResult();

            var winner = await winnerTask;
            winner.Name.Should().Be("winner-name");
            winner.PersistenceRevision.Should().Be(3);
            winner.StationUiProfile!.Preset.Should().Be(StationUiPreset.Operator);

            Func<Task> loserAct = async () => await loserTask;
            await loserAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*PSV011*");

            project.Name.Should().Be("winner-name");
            project.PersistenceRevision.Should().Be(3);
            project.GetStationUiProfile()!.Preset.Should().Be(StationUiPreset.Operator);
            project.GetStationUiProfile()!.HighlightedOutputs.Should().Equal("Winner");
        }
        finally
        {
            ProjectSaveCoordinator.ResetStaticStateForTests();
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public async Task SaveCalibrationAssetAsync_WhenChecksumDoesNotMatch_ShouldFailWithoutChangingAuthority()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var assetStorage = new RecordingProjectAssetStorage();
        var project = new Project("demo");
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(null));
        var coordinator = new ProjectSaveCoordinator(repository, storage, projectAssetStorage: assetStorage);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, coordinator, assetStorage);

        var act = async () => await sut.SaveCalibrationAssetAsync(project.Id, new ProjectCalibrationAssetSaveRequest
        {
            ExpectedPersistenceRevision = 0,
            ExpectedContentHash = "sha256:0000",
            Payload = CreateCalibrationPayload()
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*PSV019*");
        project.PersistenceRevision.Should().Be(0);
        assetStorage.Metadata.Should().BeNull();
        await repository.DidNotReceive().UpdateAsync(Arg.Any<Project>());
    }

    [Fact]
    public async Task UpdateGlobalVariablesAsync_WhenCompatibleSchemaChanges_ShouldMigrateCurrentValue()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var factory = new OperatorFactory();
        using var registryScope = CreateRegistryWithStateStore();
        var registry = registryScope.Registry;
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        project.UpdateGlobalVariables(CreateSchema(variableId, 1));

        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(callInfo => Task.FromResult(callInfo.Arg<Project>()));
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(null));

        var existingSession = registry.GetOrCreate(project.Id, project.GlobalVariables);
        existingSession.SetValue(variableId, 7L, ProjectVariableUpdatedBy.StudioManual);

        var sut = new ProjectService(repository, storage, factory, null, registry);

        await sut.UpdateGlobalVariablesAsync(project.Id, new UpdateProjectGlobalVariablesRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Schema = CreateSchema(variableId, 3)
        });

        var refreshedSession = registry.GetOrCreate(project.Id, project.GlobalVariables);
        refreshedSession.Should().NotBeSameAs(existingSession);
        refreshedSession.TryGetSnapshot(variableId, out var snapshot).Should().BeTrue();
        Convert.ToInt64(ProjectVariableValueConverter.ToObject(snapshot.Value)).Should().Be(7L);
        snapshot.Version.Should().Be(1);
    }

    [Fact]
    public async Task UpdateGlobalVariablesAsync_WhenRepositorySaveFails_ShouldFenceAndKeepExistingSession()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var registry = new ProjectVariableSessionRegistry();
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        project.UpdateGlobalVariables(CreateSchema(variableId, 1));
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository
            .When(item => item.UpdateAsync(Arg.Any<Project>()))
            .Do(_ => throw new InvalidOperationException("save failed"));
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(null));
        var oldSession = registry.GetOrCreate(project.Id, project.GlobalVariables);
        oldSession.SetValue(variableId, 9L, ProjectVariableUpdatedBy.StudioManual);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry);

        var act = async () => await sut.UpdateGlobalVariablesAsync(project.Id, new UpdateProjectGlobalVariablesRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Schema = CreateSchema(variableId, 5)
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*save failed*");
        project.GlobalVariables.Variables.Single().InitialValue.GetInt64().Should().Be(1L);
        registry.GetOrCreate(project.Id, project.GlobalVariables).Should().BeSameAs(oldSession);
        oldSession.TryGetValue(variableId, out var value).Should().BeTrue();
        ProjectVariableValueConverter.ToObject(value).Should().Be(9L);
    }

    [Fact]
    public async Task UpdateGlobalVariablesAsync_WhenStatePersistFailsAfterRepositorySave_ShouldFenceAndKeepExistingSession()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var registry = new ProjectVariableSessionRegistry(new FailingProjectVariableStateStore());
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        project.UpdateGlobalVariables(CreateSchema(variableId, 1));
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(null));
        var oldSession = registry.GetOrCreate(project.Id, project.GlobalVariables);
        oldSession.SetValue(variableId, 9L, ProjectVariableUpdatedBy.StudioManual);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry);

        var act = async () => await sut.UpdateGlobalVariablesAsync(project.Id, new UpdateProjectGlobalVariablesRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Schema = CreateSchema(variableId, 5, "stats.renamed")
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*PSV012*state failed*");
        project.GlobalVariables.Variables.Single().Name.Should().Be("stats.renamed");
        project.GlobalVariables.Variables.Single().InitialValue.GetInt64().Should().Be(5L);
        project.PersistenceRevision.Should().Be(1);
        await repository.Received(1).UpdateAsync(project);
        registry.GetOrCreate(project.Id, project.GlobalVariables).Should().BeSameAs(oldSession);
        oldSession.TryGetValue(variableId, out var value).Should().BeTrue();
        ProjectVariableValueConverter.ToObject(value).Should().Be(9L);
    }

    [Fact]
    public async Task DedicatedSchemaThenFlowPatch_WhenFlowReferencesNewVariable_ShouldSaveByRevision()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var factory = new OperatorFactory();
        using var registryScope = CreateRegistryWithStateStore();
        var registry = registryScope.Registry;
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, factory, null, registry);
        var schema = CreateSchema(variableId, 3);
        var flow = CreateVariableReadFlow(variableId, "stats.count");

        var schemaSaved = await sut.UpdateGlobalVariablesAsync(project.Id, new UpdateProjectGlobalVariablesRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Schema = schema
        });
        var saved = await sut.UpdateAsync(project.Id, new UpdateProjectRequest
        {
            ExpectedPersistenceRevision = schemaSaved.PersistenceRevision,
            Description = "updated",
            Flow = flow
        });

        saved.Flow.Should().NotBeNull();
        project.Description.Should().Be("updated");
        project.GlobalVariables.Variables.Single().Id.Should().Be(variableId);
        storage.LastSavedFlowJson.Should().Contain("VariableRead");
        storage.LastPersistenceRevision.Should().Be(2);
        await repository.Received(2).UpdateAsync(project);
    }

    [Fact]
    public async Task UpdateAsync_WhenExpectedPersistenceRevisionIsStale_ShouldReturnPsv011WithoutWrite()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var factory = new OperatorFactory();
        var project = new Project("demo");
        project.SetPersistenceRevision(2);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, factory);

        var act = async () => await sut.UpdateAsync(project.Id, new UpdateProjectRequest
        {
            Name = "renamed",
            Description = "stale",
            ExpectedPersistenceRevision = 1
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*PSV011*");
        project.Name.Should().Be("demo");
        project.Description.Should().BeNull();
        project.PersistenceRevision.Should().Be(2);
        storage.SaveCount.Should().Be(0);
        await repository.DidNotReceive().UpdateAsync(Arg.Any<Project>());
    }

    [Fact]
    public async Task UpdateAsync_WhenExpectedPersistenceRevisionOmitted_ShouldRejectPatch()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var factory = new OperatorFactory();
        var project = new Project("demo");
        project.SetPersistenceRevision(2);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, factory);

        var act = async () => await sut.UpdateAsync(project.Id, new UpdateProjectRequest
        {
            Name = "renamed",
            Description = "compatible"
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*PMU003*");
        project.PersistenceRevision.Should().Be(2);
        project.Name.Should().Be("demo");
        project.Description.Should().BeNull();
        await repository.DidNotReceive().UpdateAsync(project);
    }

    [Fact]
    public async Task UpdateFlowAsync_WhenSchemaUnchanged_ShouldKeepCurrentVariableValueAndVersion()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        using var registryScope = CreateRegistryWithStateStore();
        var registry = registryScope.Registry;
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        project.UpdateGlobalVariables(CreateSchema(variableId, 1));
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var session = registry.GetOrCreate(project.Id, project.GlobalVariables);
        session.SetValue(variableId, 128L, ProjectVariableUpdatedBy.StudioManual);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry);

        await sut.UpdateFlowAsync(project.Id, new UpdateFlowRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Operators =
            [
                new OperatorDto
                {
                    Id = Guid.NewGuid(),
                    Name = "ReadCount",
                    Type = ClearVision.Product.Core.Enums.OperatorType.VariableRead,
                    X = 40,
                    Y = 20
                }
            ],
            Connections = []
        });

        var after = registry.GetOrCreate(project.Id, project.GlobalVariables);
        after.Should().BeSameAs(session);
        after.TryGetSnapshot(variableId, out var snapshot).Should().BeTrue();
        ProjectVariableValueConverter.ToObject(snapshot.Value).Should().Be(128L);
        snapshot.Version.Should().Be(1);
    }

    [Fact]
    public async Task UpdateFlowAsync_WhenExpectedPersistenceRevisionMatches_ShouldAdvanceRevisionAndPersistFlow()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var project = new Project("demo");
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, new OperatorFactory());

        var saved = await sut.UpdateFlowAsync(project.Id, new UpdateFlowRequest
        {
            Name = "InspectionFlow",
            ExpectedPersistenceRevision = 0,
            Operators =
            [
                new OperatorDto
                {
                    Id = Guid.NewGuid(),
                    Name = "Threshold",
                    Type = ClearVision.Product.Core.Enums.OperatorType.Thresholding
                }
            ],
            Connections = []
        });

        saved.PersistenceRevision.Should().Be(1);
        project.PersistenceRevision.Should().Be(1);
        storage.SaveCount.Should().Be(1);
        storage.LastPersistenceRevision.Should().Be(1);
        DeserializeFlow(storage.LastSavedFlowJson!).Name.Should().Be("InspectionFlow");
        await repository.Received(1).UpdateAsync(project);
    }

    [Fact]
    public async Task UpdateFlowAsync_ShouldPersistAndReturnFinalDecisionConfiguration()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var project = new Project("decision-project");
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var operatorId = Guid.NewGuid();
        var portId = Guid.NewGuid();
        var configuration = new DecisionConfiguration
        {
            FinalDecisionBinding = new FinalDecisionBinding
            {
                SourceOperatorId = operatorId,
                SourceOutputPortId = portId,
                SourceOutputName = "IsOk",
                DataType = DecisionValueType.Boolean,
                Rule = DecisionInterpretationRule.Boolean,
                TrueMeansOk = true
            },
            MissingDecisionPolicy = MissingDecisionPolicy.Invalid
        };
        var sut = new ProjectService(repository, storage, new OperatorFactory());

        var saved = await sut.UpdateFlowAsync(project.Id, new UpdateFlowRequest
        {
            ExpectedPersistenceRevision = 0,
            DecisionConfiguration = configuration,
            Operators =
            [
                new OperatorDto
                {
                    Id = operatorId,
                    Name = "FinalJudge",
                    Type = OperatorType.ResultJudgment,
                    OutputPorts =
                    [
                        new PortDto
                        {
                            Id = portId,
                            Name = "IsOk",
                            Direction = PortDirection.Output,
                            DataType = PortDataType.Boolean
                        }
                    ]
                }
            ]
        });

        saved.Flow!.DecisionConfiguration.Should().BeEquivalentTo(configuration);
        DeserializeFlow(storage.LastSavedFlowJson!).DecisionConfiguration.Should().BeEquivalentTo(configuration);
    }

    [Fact]
    public async Task UpdateFlowAsync_WhenExpectedPersistenceRevisionIsStale_ShouldFailWithoutWriting()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var project = new Project("demo");
        project.SetPersistenceRevision(2);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, new OperatorFactory());

        var act = async () => await sut.UpdateFlowAsync(project.Id, new UpdateFlowRequest
        {
            Name = "StaleFlow",
            ExpectedPersistenceRevision = 1,
            Operators = [],
            Connections = []
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*PSV011*");
        project.PersistenceRevision.Should().Be(2);
        storage.SaveCount.Should().Be(0);
        await repository.DidNotReceive().UpdateAsync(Arg.Any<Project>());
    }

    [Fact]
    public async Task UpdateFlowAsync_WhenNameIsOmitted_ShouldPreserveStoredFlowName()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var project = new Project("demo");
        project.UpdateFlow(new OperatorFlow("DbOnlyFlow"));
        storage.Seed(project.Id, SerializeFlow(new OperatorFlowDto { Name = "ExistingFlow" }), 0);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, new OperatorFactory());

        await sut.UpdateFlowAsync(project.Id, new UpdateFlowRequest
        {
            ExpectedPersistenceRevision = 0,
            Operators =
            [
                new OperatorDto
                {
                    Id = Guid.NewGuid(),
                    Name = "ResultOutput",
                    Type = ClearVision.Product.Core.Enums.OperatorType.ResultOutput
                }
            ],
            Connections = []
        });

        DeserializeFlow(storage.LastSavedFlowJson!).Name.Should().Be("ExistingFlow");
        DeserializeFlow(storage.LastSavedFlowJson!).Name.Should().NotBe("MainFlow");
    }

    [Fact]
    public async Task UpdateFlowAsync_WhenNameIsOmittedAndStoredFlowMissing_ShouldPreserveDatabaseFlowName()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var project = new Project("demo");
        project.UpdateFlow(new OperatorFlow("DbOnlyFlow"));
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, new OperatorFactory());

        await sut.UpdateFlowAsync(project.Id, new UpdateFlowRequest
        {
            ExpectedPersistenceRevision = 0,
            Operators =
            [
                new OperatorDto
                {
                    Id = Guid.NewGuid(),
                    Name = "ResultOutput",
                    Type = ClearVision.Product.Core.Enums.OperatorType.ResultOutput
                }
            ],
            Connections = []
        });

        DeserializeFlow(storage.LastSavedFlowJson!).Name.Should().Be("DbOnlyFlow");
        DeserializeFlow(storage.LastSavedFlowJson!).Name.Should().NotBe("MainFlow");
    }

    [Fact]
    public async Task UpdateFlowAsync_WhenNameIsProvided_ShouldPersistRequestedFlowName()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var project = new Project("demo");
        storage.Seed(project.Id, SerializeFlow(new OperatorFlowDto { Name = "ExistingFlow" }), 0);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, new OperatorFactory());

        await sut.UpdateFlowAsync(project.Id, new UpdateFlowRequest
        {
            Name = "RequestedFlow",
            ExpectedPersistenceRevision = 0,
            Operators =
            [
                new OperatorDto
                {
                    Id = Guid.NewGuid(),
                    Name = "ResultOutput",
                    Type = ClearVision.Product.Core.Enums.OperatorType.ResultOutput
                }
            ],
            Connections = []
        });

        DeserializeFlow(storage.LastSavedFlowJson!).Name.Should().Be("RequestedFlow");
    }

    [Fact]
    public async Task UpdateFlowAsync_ShouldPreserveFlowJsonContract()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var project = new Project("demo");
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, new OperatorFactory());
        var sourceOperatorId = Guid.NewGuid();
        var targetOperatorId = Guid.NewGuid();
        var sourcePortId = Guid.NewGuid();
        var targetPortId = Guid.NewGuid();
        var parameterId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();

        await sut.UpdateFlowAsync(project.Id, new UpdateFlowRequest
        {
            Name = "ContractFlow",
            ExpectedPersistenceRevision = 0,
            Operators =
            [
                new OperatorDto
                {
                    Id = sourceOperatorId,
                    Name = "Source",
                    Type = ClearVision.Product.Core.Enums.OperatorType.ResultOutput,
                    IsEnabled = false,
                    OutputPorts =
                    [
                        new PortDto
                        {
                            Id = sourcePortId,
                            Name = "SourcePort",
                            Direction = ClearVision.Product.Core.Enums.PortDirection.Output,
                            DataType = ClearVision.Product.Core.Enums.PortDataType.String
                        }
                    ],
                    Parameters =
                    [
                        new ParameterDto
                        {
                            Id = parameterId,
                            Name = "FilePath",
                            DisplayName = "File Path",
                            DataType = "string",
                            Value = "D:/vision/output.txt",
                            IsRequired = true
                        }
                    ]
                },
                new OperatorDto
                {
                    Id = targetOperatorId,
                    Name = "Target",
                    Type = ClearVision.Product.Core.Enums.OperatorType.ResultOutput,
                    InputPorts =
                    [
                        new PortDto
                        {
                            Id = targetPortId,
                            Name = "TargetPort",
                            Direction = ClearVision.Product.Core.Enums.PortDirection.Input,
                            DataType = ClearVision.Product.Core.Enums.PortDataType.String,
                            IsRequired = true
                        }
                    ]
                }
            ],
            Connections =
            [
                new OperatorConnectionDto
                {
                    Id = connectionId,
                    SourceOperatorId = sourceOperatorId,
                    SourcePortId = sourcePortId,
                    TargetOperatorId = targetOperatorId,
                    TargetPortId = targetPortId
                }
            ]
        });

        var savedFlow = DeserializeFlow(storage.LastSavedFlowJson!);
        savedFlow.Name.Should().Be("ContractFlow");
        savedFlow.Operators.Should().HaveCount(2);
        var source = savedFlow.Operators.Single(op => op.Id == sourceOperatorId);
        source.IsEnabled.Should().BeFalse();
        source.OutputPorts.Should().ContainSingle(port => port.Id == sourcePortId)
            .Which.Name.Should().Be("SourcePort");
        var parameter = source.Parameters.Should().ContainSingle(param => param.Id == parameterId).Subject;
        parameter.Value.Should().BeAssignableTo<JsonElement>()
            .Which.GetString().Should().Be("D:/vision/output.txt");
        var target = savedFlow.Operators.Single(op => op.Id == targetOperatorId);
        target.InputPorts.Should().ContainSingle(port => port.Id == targetPortId)
            .Which.Name.Should().Be("TargetPort");
        savedFlow.Connections.Should().ContainSingle(connection =>
            connection.Id == connectionId &&
            connection.SourceOperatorId == sourceOperatorId &&
            connection.SourcePortId == sourcePortId &&
            connection.TargetOperatorId == targetOperatorId &&
            connection.TargetPortId == targetPortId);
    }

    [Fact]
    public async Task UpdateGlobalVariablesAsync_WhenVariableIsRenamed_ShouldNotRewriteStoredFlow()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        using var registryScope = CreateRegistryWithStateStore();
        var registry = registryScope.Registry;
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        project.UpdateGlobalVariables(CreateSchema(variableId, 1, "stats.old"));
        var storedFlow = CreateVariableReadFlow(variableId, "stats.old");
        var storedFlowJson = JsonSerializer.Serialize(storedFlow);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        storage.Seed(project.Id, storedFlowJson, 0);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry);

        await sut.UpdateGlobalVariablesAsync(project.Id, new UpdateProjectGlobalVariablesRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Schema = CreateSchema(variableId, 1, "stats.current")
        });

        storage.SaveCount.Should().Be(0);
        storage.LastSavedFlowJson.Should().Be(storedFlowJson);
    }

    [Fact]
    public async Task UpdateGlobalVariablesAsync_WhenStoredFlowUsesOnlyVariableName_ShouldNotOpportunisticallyAddVariableId()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var registry = new ProjectVariableSessionRegistry();
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        project.UpdateGlobalVariables(CreateSchema(variableId, 1, "stats.count"));
        var storedFlow = CreateLegacyVariableReadFlow("stats.count");
        var storedFlowJson = JsonSerializer.Serialize(storedFlow);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        storage.Seed(project.Id, storedFlowJson, 0);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry);

        await sut.UpdateGlobalVariablesAsync(project.Id, new UpdateProjectGlobalVariablesRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Schema = CreateSchema(variableId, 1, "stats.count")
        });

        storage.SaveCount.Should().Be(0);
        storage.LastSavedFlowJson.Should().Be(storedFlowJson);
    }

    [Fact]
    public async Task UpdateGlobalVariablesAsync_WhenStoredFlowNeedsNoNormalization_ShouldNotRewriteFlow()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var registry = new ProjectVariableSessionRegistry();
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        project.UpdateGlobalVariables(CreateSchema(variableId, 1, "stats.count"));
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry);
        await sut.UpdateAsync(project.Id, new UpdateProjectRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Name = "demo",
            Flow = CreateVariableReadFlow(variableId, "stats.count")
        });
        var saveCount = storage.SaveCount;
        storage.LastSavedFlowJson.Should().NotBeNull();
        repository.ClearReceivedCalls();

        await sut.UpdateGlobalVariablesAsync(project.Id, new UpdateProjectGlobalVariablesRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Schema = CreateSchema(variableId, 1, "stats.count")
        });

        storage.SaveCount.Should().Be(saveCount);
        await repository.DidNotReceive().UpdateAsync(project);
    }

    [Fact]
    public async Task UpdateAsync_WhenVariableIdAndNamePointToDifferentVariables_ShouldReturnGv026()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var registry = new ProjectVariableSessionRegistry();
        var firstVariableId = Guid.NewGuid();
        var secondVariableId = Guid.NewGuid();
        var schema = CreateTwoVariableSchema(firstVariableId, secondVariableId);
        var project = new Project("demo");
        project.UpdateGlobalVariables(schema);
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        storage.LoadFlowJsonAsync(project.Id).Returns(Task.FromResult<string?>(null));
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry);

        var act = async () => await sut.UpdateAsync(project.Id, new UpdateProjectRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Name = "demo",
            Flow = CreateVariableReadFlow(firstVariableId, "stats.second")
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*GV026*");
        await storage.DidNotReceive().SaveFlowJsonAsync(project.Id, Arg.Any<string>());
        await repository.DidNotReceive().UpdateAsync(Arg.Any<Project>());
    }

    [Fact]
    public async Task UpdateAsync_WhenRepositoryFailsAfterCommitIntent_ShouldFenceWithoutSavingFlowOrPublishingSession()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = new RecordingProjectFlowStorage();
        var registry = new ProjectVariableSessionRegistry();
        var variableId = Guid.NewGuid();
        var project = new Project("demo");
        project.UpdateGlobalVariables(CreateSchema(variableId, 1));
        const string oldFlowJson = "{\"name\":\"old\",\"operators\":[],\"connections\":[]}";
        repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository
            .When(item => item.UpdateAsync(Arg.Any<Project>()))
            .Do(_ => throw new InvalidOperationException("db failed"));
        storage.Seed(project.Id, oldFlowJson, 0);
        var oldSession = registry.GetOrCreate(project.Id, project.GlobalVariables);
        oldSession.SetValue(variableId, 8L, ProjectVariableUpdatedBy.StudioManual);
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry);

        var act = async () => await sut.UpdateAsync(project.Id, new UpdateProjectRequest
        {
            ExpectedPersistenceRevision = project.PersistenceRevision,
            Name = "renamed",
            Flow = CreateVariableReadFlow(variableId, "stats.count")
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*db failed*");
        project.Name.Should().Be("demo");
        project.GlobalVariables.Variables.Single().InitialValue.GetInt64().Should().Be(1L);
        storage.LastSavedFlowJson.Should().Be(oldFlowJson);
        storage.SaveCount.Should().Be(0);
        registry.GetOrCreate(project.Id, project.GlobalVariables).Should().BeSameAs(oldSession);
    }

    [Fact]
    public async Task UpdateEntrypoints_WhenProjectIsNotActive_ShouldRejectWithoutLoadingDerivedState()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var projectId = Guid.NewGuid();
        repository.GetByIdAsync(projectId).Returns(Task.FromResult<Project?>(null));
        var sut = new ProjectService(repository, storage, new OperatorFactory());

        var update = async () => await sut.UpdateAsync(projectId, new UpdateProjectRequest
        {
            ExpectedPersistenceRevision = 0,
            Name = "deleted"
        });
        var updateFlow = async () => await sut.UpdateFlowAsync(projectId, new UpdateFlowRequest
        {
            ExpectedPersistenceRevision = 0
        });
        var updateGlobalVariables = async () => await sut.UpdateGlobalVariablesAsync(
            projectId,
            new UpdateProjectGlobalVariablesRequest
            {
                ExpectedPersistenceRevision = 0,
                Schema = new ProjectGlobalVariableSchema()
            });

        await update.Should().ThrowAsync<ProjectNotFoundException>();
        await updateFlow.Should().ThrowAsync<ProjectNotFoundException>();
        await updateGlobalVariables.Should().ThrowAsync<ProjectNotFoundException>();
        await storage.DidNotReceive().LoadFlowJsonAsync(projectId);
        await repository.DidNotReceive().UpdateAsync(Arg.Any<Project>());
    }

    [Fact]
    public async Task DeleteAsync_WhenProjectVariableStateExists_ShouldDeletePersistedStateFilesAndDropRegistrySession()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionProjectDeleteState", Guid.NewGuid().ToString("N"));
        try
        {
            var repository = Substitute.For<IProjectRepository>();
            var storage = new RecordingProjectFlowStorage();
            var assetStorage = new RecordingProjectAssetStorage();
            var registry = new ProjectVariableSessionRegistry(new JsonFileProjectVariableStateStore(root));
            var variableId = Guid.NewGuid();
            var project = new Project("demo");
            project.UpdateGlobalVariables(CreateSchema(variableId, 1));

            repository.GetByIdAsync(project.Id).Returns(Task.FromResult<Project?>(project));
            repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
            repository.UpdateAsync(Arg.Any<Project>()).Returns(callInfo => Task.FromResult(callInfo.Arg<Project>()));
            storage.Seed(project.Id, JsonSerializer.Serialize(CreateVariableReadFlow(variableId, "stats.count")), 0);
            var assets = new ProjectAssetsDto
            {
                CalibrationAssets =
                [
                    new ProjectCalibrationAssetDto
                    {
                        AssetId = "calibration-a",
                        Kind = "CalibrationBundleV2",
                        Version = "1",
                        Status = "authority",
                        Payload = CreateCalibrationPayload()
                    }
                ]
            };
            await assetStorage.SaveAssetsAsync(
                project.Id,
                assets,
                0,
                Guid.NewGuid(),
                ProjectAssetJson.ComputeAssetsHash(assets));

            var authoritative = registry.GetOrCreate(project.Id, project.GlobalVariables);
            authoritative.SetValue(variableId, 9L, ProjectVariableUpdatedBy.StudioManual);
            registry.TryMutateAndPersist(
                    project.Id,
                    project.GlobalVariables,
                    session => session.SetValue(variableId, 9L, ProjectVariableUpdatedBy.StudioManual),
                    out authoritative,
                    out var seedError)
                .Should()
                .BeTrue(seedError);
            Directory.EnumerateFileSystemEntries(root).Should().NotBeEmpty();

            var coordinator = new ProjectSaveCoordinator(repository, storage, registry, projectAssetStorage: assetStorage);
            await coordinator.SaveExistingProjectAsync(new ProjectSaveRequest(
                project,
                project.PersistenceRevision,
                "demo-renamed",
                null,
                project.GlobalVariables,
                project.GlobalVariables,
                storage.LastSavedFlowJson,
                null,
                null));
            ProjectSaveCoordinator.HasProjectStateForTests(project.Id).Should().BeTrue();
            repository.ClearReceivedCalls();
            var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry, coordinator, assetStorage);

            await sut.DeleteAsync(project.Id);

            project.IsDeleted.Should().BeTrue();
            registry.GetOrCreate(project.Id, project.GlobalVariables).Should().NotBeSameAs(authoritative);
            registry.GetOrCreate(project.Id, project.GlobalVariables).TryGetSnapshot(variableId, out var snapshot).Should().BeTrue();
            Convert.ToInt64(ProjectVariableValueConverter.ToObject(snapshot.Value)).Should().Be(1L);
            snapshot.Version.Should().Be(0);
            Directory.EnumerateFileSystemEntries(root).Should().BeEmpty();
            storage.DeleteCount.Should().Be(1);
            storage.LastSavedFlowJson.Should().BeNull();
            assetStorage.DeleteCount.Should().Be(1);
            assetStorage.Assets.CalibrationAssets.Should().BeEmpty();
            ProjectSaveCoordinator.HasProjectStateForTests(project.Id).Should().BeFalse();
            ProjectSaveCoordinator.HasRecoveryRequiredForTests(project.Id).Should().BeFalse();
            ProjectSaveCoordinator.HasProjectGateForTests(project.Id).Should().BeFalse();
            await repository.Received(1).UpdateAsync(project);
        }
        finally
        {
            ProjectSaveCoordinator.ResetStaticStateForTests();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DeleteAsync_WhenDerivedCleanupFails_ShouldStillSucceedAndContinueRemainingCleanup()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var assets = Substitute.For<IProjectAssetStorage>();
        var variableStore = Substitute.For<IProjectVariableStateStore>();
        variableStore
            .When(s => s.Delete(Arg.Any<string>()))
            .Do(_ => throw new DirectoryNotFoundException("legacy variable dir missing"));
        var registry = new ProjectVariableSessionRegistry(variableStore);
        var project = new Project("demo");
        repository.GetByIdForUpdateAsync(project.Id).Returns(Task.FromResult<Project?>(project));
        repository.GetByIdAsync(project.Id).Returns(_ => Task.FromResult<Project?>(project.IsDeleted ? null : project));
        repository.UpdateAsync(Arg.Any<Project>()).Returns(Task.CompletedTask);
        storage.DeleteFlowJsonAsync(project.Id).Returns(_ => Task.FromException(new IOException("flow cleanup failed")));
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, registry, projectAssetStorage: assets);

        var act = async () => await sut.DeleteAsync(project.Id);

        await act.Should().NotThrowAsync();
        project.IsDeleted.Should().BeTrue();
        await repository.Received(1).UpdateAsync(project);
        await storage.Received(1).DeleteFlowJsonAsync(project.Id);
        await assets.Received(1).DeleteAssetsAsync(project.Id);
        (await sut.GetByIdAsync(project.Id)).Should().BeNull();
    }

    [Fact]
    public async Task DeleteAsync_WhenProjectAlreadyDeleted_ShouldReturnProjectNotFoundWithoutCleanup()
    {
        var repository = Substitute.For<IProjectRepository>();
        var storage = Substitute.For<IProjectFlowStorage>();
        var assets = Substitute.For<IProjectAssetStorage>();
        var projectId = Guid.NewGuid();
        repository.GetByIdForUpdateAsync(projectId).Returns(Task.FromResult<Project?>(null));
        var sut = new ProjectService(repository, storage, new OperatorFactory(), null, null, projectAssetStorage: assets);

        var act = async () => await sut.DeleteAsync(projectId);

        await act.Should().ThrowAsync<ProjectNotFoundException>();
        await repository.DidNotReceive().UpdateAsync(Arg.Any<Project>());
        await storage.DidNotReceive().DeleteFlowJsonAsync(projectId);
        await assets.DidNotReceive().DeleteAssetsAsync(projectId);
    }

    private static ProjectGlobalVariableSchema CreateSchema(Guid variableId, long initialValue, string name = "stats.count")
    {
        return new ProjectGlobalVariableSchema
        {
            Variables =
            [
                new ProjectGlobalVariableDefinition
                {
                    Id = variableId,
                    Name = name,
                    DisplayName = "Count",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    InitialValue = JsonSerializer.SerializeToElement(initialValue),
                    ManualWriteAllowed = true
                }
            ]
        };
    }

    private static ProjectGlobalVariableSchema CreateTwoVariableSchema(Guid firstVariableId, Guid secondVariableId)
    {
        return new ProjectGlobalVariableSchema
        {
            Variables =
            [
                new ProjectGlobalVariableDefinition
                {
                    Id = firstVariableId,
                    Name = "stats.first",
                    DisplayName = "First",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    InitialValue = JsonSerializer.SerializeToElement(1L),
                    ManualWriteAllowed = true
                },
                new ProjectGlobalVariableDefinition
                {
                    Id = secondVariableId,
                    Name = "stats.second",
                    DisplayName = "Second",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    InitialValue = JsonSerializer.SerializeToElement(2L),
                    ManualWriteAllowed = true
                }
            ]
        };
    }

    private static OperatorFlowDto CreateVariableReadFlow(Guid variableId, string variableName)
    {
        return new OperatorFlowDto
        {
            Name = "MainFlow",
            Operators =
            [
                new OperatorDto
                {
                    Id = Guid.NewGuid(),
                    Name = "ReadCount",
                    Type = ClearVision.Product.Core.Enums.OperatorType.VariableRead,
                    Parameters =
                    [
                        new ParameterDto { Id = Guid.NewGuid(), Name = "Scope", DisplayName = "Scope", DataType = "enum", Value = "Project" },
                        new ParameterDto { Id = Guid.NewGuid(), Name = "VariableId", DisplayName = "VariableId", DataType = "string", Value = variableId.ToString() },
                        new ParameterDto { Id = Guid.NewGuid(), Name = "VariableName", DisplayName = "VariableName", DataType = "string", Value = variableName },
                        new ParameterDto { Id = Guid.NewGuid(), Name = "DataType", DisplayName = "DataType", DataType = "enum", Value = "Int" }
                    ]
                }
            ],
            Connections = []
        };
    }

    private static OperatorFlowDto CreateLegacyVariableReadFlow(string variableName)
    {
        return new OperatorFlowDto
        {
            Name = "MainFlow",
            Operators =
            [
                new OperatorDto
                {
                    Id = Guid.NewGuid(),
                    Name = "ReadCount",
                    Type = ClearVision.Product.Core.Enums.OperatorType.VariableRead,
                    Parameters =
                    [
                        new ParameterDto { Id = Guid.NewGuid(), Name = "Scope", DisplayName = "Scope", DataType = "enum", Value = "Project" },
                        new ParameterDto { Id = Guid.NewGuid(), Name = "VariableName", DisplayName = "VariableName", DataType = "string", Value = variableName },
                        new ParameterDto { Id = Guid.NewGuid(), Name = "DataType", DisplayName = "DataType", DataType = "enum", Value = "Int" }
                    ]
                }
            ],
            Connections = []
        };
    }

    private static string SerializeFlow(OperatorFlowDto flow) =>
        JsonSerializer.Serialize(flow, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters =
            {
                new System.Text.Json.Serialization.JsonStringEnumConverter()
            }
        });

    private static OperatorFlowDto DeserializeFlow(string flowJson) =>
        JsonSerializer.Deserialize<OperatorFlowDto>(flowJson, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters =
            {
                new System.Text.Json.Serialization.JsonStringEnumConverter()
            }
        }) ?? throw new InvalidOperationException("Unable to deserialize test flow JSON.");

    private static JsonElement CreateCalibrationPayload()
    {
        using var document = JsonDocument.Parse(CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson());
        return document.RootElement.Clone();
    }

    private sealed class FailingProjectVariableStateStore : IProjectVariableStateStore
    {
        public IReadOnlyList<ProjectVariableValueSnapshot> Load(string scopeId, ProjectGlobalVariableSchema schema) => [];

        public void Save(string scopeId, ProjectGlobalVariableSchema schema, IReadOnlyList<ProjectVariableValueSnapshot> snapshots)
        {
            throw new IOException("state failed");
        }

        public void Delete(string scopeId)
        {
        }
    }

    private sealed class RecordingProjectAssetStorage : IProjectAssetStorage
    {
        public ProjectAssetsDto Assets { get; private set; } = new();

        public ProjectAssetStorageMetadata? Metadata { get; private set; }

        public int DeleteCount { get; private set; }

        public Task<ProjectAssetsDto> LoadAssetsAsync(Guid projectId) =>
            Task.FromResult(ProjectAssetJson.Clone(Assets));

        public Task<ProjectAssetStorageMetadata?> LoadMetadataAsync(Guid projectId) =>
            Task.FromResult(Metadata);

        public Task SaveAssetsAsync(
            Guid projectId,
            ProjectAssetsDto assets,
            long persistenceRevision,
            Guid saveId,
            string assetsHash)
        {
            Assets = ProjectAssetJson.Clone(assets);
            Metadata = new ProjectAssetStorageMetadata(
                1,
                projectId,
                persistenceRevision,
                assetsHash,
                saveId,
                DateTimeOffset.UtcNow);
            return Task.CompletedTask;
        }

        public Task DeleteAssetsAsync(Guid projectId)
        {
            DeleteCount += 1;
            Assets = new ProjectAssetsDto();
            Metadata = null;
            return Task.CompletedTask;
        }
    }

    private static RegistryScope CreateRegistryWithStateStore()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVision.ProjectServiceTests.VariableState", Guid.NewGuid().ToString("N"));
        return new RegistryScope(root);
    }

    private static string CreateTempPath() =>
        Path.Combine(Path.GetTempPath(), "ClearVision.ProjectServiceTests", Guid.NewGuid().ToString("N"));

    private static void DeleteDirectoryIfExists(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class ThrowingProjectSaveFailureInjector : IProjectSaveFailureInjector
    {
        private readonly ProjectSaveFailurePoint _point;
        private readonly bool _failAlways;
        private bool _hasFailed;

        public ThrowingProjectSaveFailureInjector(ProjectSaveFailurePoint point, bool failAlways)
        {
            _point = point;
            _failAlways = failAlways;
        }

        public Task OnPointAsync(ProjectSaveFailurePoint point, ProjectSaveManifest manifest)
        {
            if (point == _point && (_failAlways || !_hasFailed))
            {
                _hasFailed = true;
                throw new InvalidOperationException($"injected failure at {point}");
            }

            return Task.CompletedTask;
        }
    }

    private static PortDto Port(Guid id, string name, PortDirection direction, PortDataType dataType) => new()
    {
        Id = id,
        Name = name,
        Direction = direction,
        DataType = dataType,
        IsRequired = false
    };

    private sealed class RegistryScope : IDisposable
    {
        private readonly string _root;

        public RegistryScope(string root)
        {
            _root = root;
            Registry = new ProjectVariableSessionRegistry(new JsonFileProjectVariableStateStore(root));
        }

        public ProjectVariableSessionRegistry Registry { get; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }

    private sealed class RecordingProjectFlowStorage : IProjectFlowStorage
    {
        private string? _flowJson;
        private ProjectFlowStorageMetadata? _metadata;

        public string? LastSavedFlowJson { get; private set; }

        public long LastPersistenceRevision { get; private set; }

        public int SaveCount { get; private set; }

        public int DeleteCount { get; private set; }

        public void Seed(Guid projectId, string flowJson, long persistenceRevision)
        {
            _flowJson = flowJson;
            LastSavedFlowJson = flowJson;
            LastPersistenceRevision = persistenceRevision;
            _metadata = CreateMetadata(projectId, flowJson, persistenceRevision);
        }

        public Task SaveFlowJsonAsync(Guid projectId, string flowJson)
        {
            Seed(projectId, flowJson, 0);
            return Task.CompletedTask;
        }

        public Task SaveFlowJsonAsync(Guid projectId, string flowJson, long persistenceRevision)
        {
            SaveCount += 1;
            Seed(projectId, flowJson, persistenceRevision);
            return Task.CompletedTask;
        }

        public Task<string?> LoadFlowJsonAsync(Guid projectId) => Task.FromResult(_flowJson);

        public Task DeleteFlowJsonAsync(Guid projectId)
        {
            DeleteCount += 1;
            _flowJson = null;
            _metadata = null;
            LastSavedFlowJson = null;
            LastPersistenceRevision = 0;
            return Task.CompletedTask;
        }

        public Task<ProjectFlowStorageMetadata?> LoadMetadataAsync(Guid projectId) => Task.FromResult(_metadata);

        private static ProjectFlowStorageMetadata CreateMetadata(Guid projectId, string flowJson, long revision) =>
            new(1, projectId, revision, ComputeSha256(flowJson), DateTimeOffset.UtcNow);

        private static string ComputeSha256(string value)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            return "sha256:" + Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}
