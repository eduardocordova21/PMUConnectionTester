using System.ComponentModel.DataAnnotations;

namespace ConnectionTester.Api.Models;

/// <summary>
/// Request body for <c>POST /api/pmuconnectiontester/live/sessions</c>.
/// </summary>
public class StartLiveSessionRequest
{
    /// <summary>
    /// Duration of the capture window. Clamped to at most the configured ceiling.
    /// </summary>
    public int? CaptureDurationSeconds { get; set; }

    /// <summary>
    /// Seconds to wait for a spontaneous Configuration Frame before forcing the "Send Configuration
    /// Frame" command. Falls back to the configured default when omitted.
    /// </summary>
    [Range(1, 60)]
    public int? CfgInitialWaitSeconds { get; set; }

    /// <summary>
    /// Maximum number of "Send Configuration Frame" attempts. Falls back to the configured default when omitted.
    /// </summary>
    [Range(1, 10)]
    public int? CfgMaxAttempts { get; set; }

    /// <summary>
    /// Seconds to wait for the Configuration Frame after each send, before the next attempt. Falls back
    /// to the configured default when omitted.
    /// </summary>
    [Range(1, 30)]
    public int? CfgRetryIntervalSeconds { get; set; }

    /// <summary>
    /// Configuration Frame version (1, 2 or 3) to request when the device does not send the
    /// Configuration Frame spontaneously (<c>SendConfigurationFrame1/2/3</c>). When omitted, the
    /// protocol's "latest version" command is sent, as before.
    /// </summary>
    [Range(1, 3)]
    public int? ConfigurationFrameVersion { get; set; }

    /// <summary>
    /// idCode of the target device.
    /// </summary>
    public ushort DeviceIdCode { get; set; }

    /// <summary>
    /// Expected frame rate (frames/second). Falls back to <c>LiveDefaultFrameRate</c> when omitted.
    /// </summary>
    public int? FrameRate { get; set; }

    /// <summary>
    /// IP address or hostname of the target PMU/PDC.
    /// </summary>
    [Required]
    public string Host { get; set; }

    /// <summary>
    /// Minimum time to wait for communication before failing. Clamped to at least the configured floor.
    /// </summary>
    public int? MinCommunicationWaitSeconds { get; set; }

    /// <summary>
    /// One of the <see cref="GSF.PhasorProtocols.PhasorProtocol"/> enumeration names (e.g. "IEEEC37_118V2").
    /// </summary>
    [Required]
    public string PhasorProtocol { get; set; }

    /// <summary>
    /// Port to connect to.
    /// </summary>
    [Range(1, 65535)]
    public int Port { get; set; }

    /// <summary>
    /// One of "Tcp" or "Udp" ( <see cref="GSF.Communication.TransportProtocol"/> - other values are rejected).
    /// </summary>
    [Required]
    public string TransportProtocol { get; set; }
}