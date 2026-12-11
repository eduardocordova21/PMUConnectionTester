namespace ConnectionTester.Api.Models;

/// <summary>
/// Step a live capture session is currently in, or last reached before erroring out.
/// </summary>
public enum LiveSessionStep
{
    Conectando,
    AguardandoComunicacao,

    /// <summary>
    /// Waiting for the Configuration Frame (CFG). If it does not arrive spontaneously, the engine
    /// sends the "Send Configuration Frame" device command and retries up to the configured limit.
    /// </summary>
    RecebimentoCfg,
    CapturandoDados,
    EncerrandoCaptura,
    Concluido
}