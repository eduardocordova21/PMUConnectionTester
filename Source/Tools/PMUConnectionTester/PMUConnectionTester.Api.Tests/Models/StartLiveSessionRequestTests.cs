using ConnectionTester.Api.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;

namespace PMUConnectionTester.Api.Tests.Models;

[TestClass]
public class StartLiveSessionRequestTests
{
    [TestMethod]
    public void OptionalFields_DefaultToNull()
    {
        StartLiveSessionRequest request = new();

        Assert.IsNull(request.FrameRate);
        Assert.IsNull(request.MinCommunicationWaitSeconds);
        Assert.IsNull(request.CaptureDurationSeconds);
        Assert.IsNull(request.CfgInitialWaitSeconds);
        Assert.IsNull(request.CfgMaxAttempts);
        Assert.IsNull(request.CfgRetryIntervalSeconds);
        Assert.IsNull(request.ConfigurationFrameVersion);
    }

    [DataTestMethod]
    [DataRow(nameof(StartLiveSessionRequest.CfgInitialWaitSeconds), 0, false)]
    [DataRow(nameof(StartLiveSessionRequest.CfgInitialWaitSeconds), 1, true)]
    [DataRow(nameof(StartLiveSessionRequest.CfgInitialWaitSeconds), 60, true)]
    [DataRow(nameof(StartLiveSessionRequest.CfgInitialWaitSeconds), 61, false)]
    [DataRow(nameof(StartLiveSessionRequest.CfgMaxAttempts), 0, false)]
    [DataRow(nameof(StartLiveSessionRequest.CfgMaxAttempts), 1, true)]
    [DataRow(nameof(StartLiveSessionRequest.CfgMaxAttempts), 10, true)]
    [DataRow(nameof(StartLiveSessionRequest.CfgMaxAttempts), 11, false)]
    [DataRow(nameof(StartLiveSessionRequest.CfgRetryIntervalSeconds), 0, false)]
    [DataRow(nameof(StartLiveSessionRequest.CfgRetryIntervalSeconds), 1, true)]
    [DataRow(nameof(StartLiveSessionRequest.CfgRetryIntervalSeconds), 30, true)]
    [DataRow(nameof(StartLiveSessionRequest.CfgRetryIntervalSeconds), 31, false)]
    [DataRow(nameof(StartLiveSessionRequest.ConfigurationFrameVersion), 0, false)]
    [DataRow(nameof(StartLiveSessionRequest.ConfigurationFrameVersion), 1, true)]
    [DataRow(nameof(StartLiveSessionRequest.ConfigurationFrameVersion), 3, true)]
    [DataRow(nameof(StartLiveSessionRequest.ConfigurationFrameVersion), 4, false)]
    public void Validate_CfgSettingsRange_RejectsOutOfRangeOnly(string property, int value, bool expectedValid)
    {
        StartLiveSessionRequest request = new()
        {
            TransportProtocol = "Tcp",
            Host = "10.20.30.40",
            Port = 4712,
            PhasorProtocol = "IEEEC37_118V2"
        };

        typeof(StartLiveSessionRequest).GetProperty(property).SetValue(request, value);

        List<ValidationResult> results = Validate(request);

        Assert.AreEqual(expectedValid, results.Count == 0);
        Assert.AreEqual(!expectedValid, results.Exists(r => r.MemberNames.Contains(property)));
    }

    [TestMethod]
    public void Validate_MissingRequiredFields_ReturnsErrorsForEach()
    {
        StartLiveSessionRequest request = new() { Port = 4712 };

        List<ValidationResult> results = Validate(request);

        Assert.IsTrue(results.Exists(r => r.MemberNames.Contains(nameof(StartLiveSessionRequest.TransportProtocol))));
        Assert.IsTrue(results.Exists(r => r.MemberNames.Contains(nameof(StartLiveSessionRequest.Host))));
        Assert.IsTrue(results.Exists(r => r.MemberNames.Contains(nameof(StartLiveSessionRequest.PhasorProtocol))));
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(65536)]
    public void Validate_PortOutOfRange_ReturnsError(int port)
    {
        StartLiveSessionRequest request = new()
        {
            TransportProtocol = "Tcp",
            Host = "10.20.30.40",
            PhasorProtocol = "IEEEC37_118V2",
            Port = port
        };

        List<ValidationResult> results = Validate(request);

        Assert.IsTrue(results.Exists(r => r.MemberNames.Contains(nameof(StartLiveSessionRequest.Port))));
    }

    [TestMethod]
    public void Validate_ValidRequest_HasNoErrors()
    {
        StartLiveSessionRequest request = new()
        {
            TransportProtocol = "Tcp",
            Host = "10.20.30.40",
            Port = 4712,
            PhasorProtocol = "IEEEC37_118V2"
        };

        List<ValidationResult> results = Validate(request);

        Assert.AreEqual(0, results.Count);
    }

    private static List<ValidationResult> Validate(StartLiveSessionRequest request)
    {
        List<ValidationResult> results = new();
        Validator.TryValidateObject(request, new ValidationContext(request), results, true);
        return results;
    }
}