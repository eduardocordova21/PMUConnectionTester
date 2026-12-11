namespace ConnectionTester.Api.Models;

/// <summary>
/// How the Configuration Frame (CFG) of a live session was received.
/// </summary>
public enum CfgReceiveMode
{
    /// <summary>
    /// The CFG arrived spontaneously, without the device command being sent.
    /// </summary>
    Automatico,

    /// <summary>
    /// The CFG only arrived after the "Send Configuration Frame" command was sent.
    /// </summary>
    SendCfg
}
