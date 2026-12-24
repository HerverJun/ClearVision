using ClearVision.Product.Core.Entities;
using FluentAssertions;

namespace ClearVision.Product.Tests.Configuration;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class TcpCommunicationConfigTests
{
    [Fact]
    public void AppConfigNormalize_ShouldInitializeExecutionResourcesTcpProfiles()
    {
        var config = new AppConfig
        {
            ExecutionResources = null!
        };

        config.Normalize();

        config.ExecutionResources.Should().NotBeNull();
        config.ExecutionResources.TcpProfiles.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void TcpProfileNormalize_ShouldTrimAndNormalizeEnumsWithoutFabricatingInvalidHostOrPort()
    {
        var profile = new TcpCommunicationProfile
        {
            Id = " robot ",
            Name = " Main Robot ",
            Mode = "server",
            RemoteHost = "",
            LocalHost = "",
            RemotePort = 70000,
            LocalPort = -1,
            Encoding = "utf-8",
            FrameMode = "fixed-length",
            LineEnding = "crlf",
            TimeoutMs = 10
        };

        profile.Normalize();

        profile.Id.Should().Be("robot");
        profile.Name.Should().Be("Main Robot");
        profile.Mode.Should().Be(TcpCommunicationProfile.ModeServer);
        profile.RemoteHost.Should().BeEmpty("规范化不应静默伪造默认主机地址");
        profile.LocalHost.Should().BeEmpty("规范化不应静默伪造默认监听地址");
        profile.RemotePort.Should().Be(70000, "越界端口应保留以便校验器显式拒绝");
        profile.LocalPort.Should().Be(-1, "非法端口应保留以便校验器显式拒绝");
        profile.Encoding.Should().Be(TcpCommunicationProfile.EncodingUtf8);
        profile.FrameMode.Should().Be(TcpCommunicationProfile.FrameModeFixedLength);
        profile.LineEnding.Should().Be(TcpCommunicationProfile.LineEndingCrlf);
        profile.TimeoutMs.Should().Be(10, "越界超时应保留以便校验器显式拒绝");
    }

    [Fact]
    public void TcpConfigValidator_ShouldRejectEmptyRemoteHostRatherThanDefaultingToLoopback()
    {
        var profile = new TcpCommunicationProfile
        {
            Id = "client-empty-host",
            Name = "Client",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "   ",
            RemotePort = 9000,
            TimeoutMs = 5000
        };

        var result = TcpCommunicationConfigValidator.Validate([profile]);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Field == "remoteHost");
    }

    [Fact]
    public void TcpConfigValidator_ShouldRejectInvalidClientProfileAndOversizeFixedLength()
    {
        var profile = new TcpCommunicationProfile
        {
            Id = "client",
            Name = "Client",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "bad host!",
            RemotePort = 0,
            FrameMode = TcpCommunicationProfile.FrameModeFixedLength,
            FixedLength = TcpCommunicationProfile.MaxFrameBytes + 1,
            TimeoutMs = 50
        };

        var result = TcpCommunicationConfigValidator.Validate([profile]);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Field == "remoteHost");
        result.Errors.Should().Contain(error => error.Field == "remotePort");
        result.Errors.Should().Contain(error => error.Field == "fixedLength");
        result.Errors.Should().Contain(error => error.Field == "timeoutMs");
    }

    [Fact]
    public void TcpConfigValidator_ShouldRejectEmptyLocalHostForServerProfile()
    {
        var profile = new TcpCommunicationProfile
        {
            Id = "server",
            Name = "Server",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeServer,
            LocalHost = "",
            LocalPort = 9001,
            TimeoutMs = 5000
        };

        var result = TcpCommunicationConfigValidator.Validate([profile]);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Field == "localHost");
    }

    [Fact]
    public void TcpConfigValidator_ShouldRejectDuplicateProfileIds()
    {
        var profiles = new[]
        {
            CreateValidClientProfile("robot"),
            CreateValidClientProfile("ROBOT")
        };

        var result = TcpCommunicationConfigValidator.Validate(profiles);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Field == "id");
    }

    [Fact]
    public void ValidateProfileForOperation_ShouldRejectDisabledProfile()
    {
        var profile = CreateValidClientProfile("robot");
        profile.Enabled = false;

        var result = TcpCommunicationConfigValidator.ValidateProfileForOperation(profile);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Field == "enabled");
    }

    [Fact]
    public void EndpointEquals_ShouldDetectEndpointAndRuntimeSettingChanges()
    {
        var original = CreateValidClientProfile("robot");
        var same = original.CloneNormalized();
        var changedPort = original.CloneNormalized();
        changedPort.RemotePort = 9001;
        var changedEncoding = original.CloneNormalized();
        changedEncoding.Encoding = TcpCommunicationProfile.EncodingGbk;

        original.EndpointEquals(same).Should().BeTrue();
        original.EndpointEquals(changedPort).Should().BeFalse();
        original.EndpointEquals(changedEncoding).Should().BeFalse();
    }

    private static TcpCommunicationProfile CreateValidClientProfile(string id)
    {
        return new TcpCommunicationProfile
        {
            Id = id,
            Name = id,
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = 9000,
            TimeoutMs = 5000
        };
    }
}
