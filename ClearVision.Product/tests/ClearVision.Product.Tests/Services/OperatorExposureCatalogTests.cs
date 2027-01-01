using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public sealed class OperatorExposureCatalogTests
{
    [Fact]
    public void Catalog_ShouldClassifyEveryEnumExactlyOnceAndFailClosedForUnknownValues()
    {
        var enumValues = Enum.GetValues<OperatorType>();
        var entries = OperatorExposureCatalog.Entries;

        entries.Should().HaveCount(enumValues.Length);
        entries.Select(entry => entry.OperatorType).Should().OnlyHaveUniqueItems();
        entries.Select(entry => entry.OperatorType).Should().BeEquivalentTo(enumValues);
        OperatorExposureCatalog.PopulationFingerprint.Should().MatchRegex("^sha256:[0-9a-f]{64}$");

        var action = () => OperatorExposureCatalog.GetExposure((OperatorType)9999);
        action.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Catalog_ShouldKeepGovernedBoundaryAndFactoryProjection()
    {
        OperatorExposureCatalog.GetExposure(OperatorType.MqttPublish).Should().Be(OperatorExposure.Disabled);
        OperatorExposureCatalog.GetExposure(OperatorType.ModbusRtuCommunication).Should().Be(OperatorExposure.Disabled);
        OperatorTypeAliasResolver.IsLegacyAlias(OperatorType.ModbusRtuCommunication).Should().BeFalse();
        OperatorTypeAliasResolver.Resolve(OperatorType.ModbusRtuCommunication).Should().Be(OperatorType.ModbusRtuCommunication);
        OperatorExposureCatalog.GetExposure(OperatorType.FrameChangeTrigger).Should().Be(OperatorExposure.PackageInternal);
        OperatorExposureCatalog.GetExposure(OperatorType.Preprocessing).Should().Be(OperatorExposure.LegacyAlias);
        OperatorExposureCatalog.GetExposure(OperatorType.RobotPoseFormat).Should().Be(OperatorExposure.PackagePublic);
        OperatorExposureCatalog.GetExposure(OperatorType.HandEyeTransform).Should().Be(OperatorExposure.PackagePublic);
        OperatorExposureCatalog.GetExposure(OperatorType.PoseConvert).Should().Be(OperatorExposure.PackagePublic);

        var visible = new OperatorFactory().GetAllMetadata().Select(metadata => metadata.Type).ToArray();
        visible.Should().NotContain(OperatorType.MqttPublish);
        visible.Should().NotContain(OperatorType.ModbusRtuCommunication);
        visible.Should().NotContain(OperatorType.Preprocessing);
        visible.Should().Contain(OperatorType.FrameChangeTrigger);
        visible.Should().OnlyContain(type => OperatorExposureCatalog.IsProductVisible(type));
    }
}
