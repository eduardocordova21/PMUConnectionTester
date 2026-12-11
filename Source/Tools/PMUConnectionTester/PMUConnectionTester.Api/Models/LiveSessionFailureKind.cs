namespace ConnectionTester.Api.Models;

/// <summary>
/// Kind of failure that ended a live session in the <see cref="LiveSessionStep.RecebimentoCfg"/> step.
/// Reported apart from the message so the caller never has to decide by parsing text.
/// </summary>
public enum LiveSessionFailureKind
{
    /// <summary>
    /// No CFG arrived after the initial wait and every send attempt.
    /// </summary>
    CfgNaoRecebido,

    /// <summary>
    /// Sending the "Send Configuration Frame" command failed (e.g. the device does not accept commands).
    /// </summary>
    FalhaEnvioComando
}
