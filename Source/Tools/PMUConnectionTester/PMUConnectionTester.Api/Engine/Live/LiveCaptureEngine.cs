using ConnectionTester.Api.Models;
using GSF.PhasorProtocols;
using GSF.Units.EE;
using System;
using System.Collections.Generic;
using System.Threading;

namespace ConnectionTester.Api.Engine.Live;

/// <summary>
/// Headless orchestration of <see cref="MultiProtocolFrameParser"/> for a live capture session.
/// Drives the Conectando -&gt; AguardandoComunicacao -&gt; CapturandoDados -&gt; EncerrandoCaptura
/// -&gt; Concluido state machine, mutating <see cref="LiveSession"/> as it progresses. Runs on its
/// own dedicated thread (started by <see cref="LiveSessionOrchestrator"/> via <c>Task.Run</c>) for
/// the life of the session.
/// </summary>
internal class LiveCaptureEngine : ILiveCaptureEngine
{
    public void Run(LiveSession session, LiveCaptureRequest request)
    {
        using MultiProtocolFrameParser parser = new();
        session.Parser = parser;

        CancellationToken cancellationToken = session.CancellationSource.Token;
        ManualResetEventSlim phaseGate = new(false);

        // Latches for the phases that follow the connection. Each one is set by a parser event and
        // never reset, so an event that fires before the engine starts waiting is not lost.
        ManualResetEventSlim communicationGate = new(false);
        ManualResetEventSlim configurationGate = new(false);
        ManualResetEventSlim dataGate = new(false);
        int terminalFlag = 0;
        bool connectionEstablished = false;
        bool capturing = false;
        bool waitingForConfiguration = false;
        LiveSessionStep waitingStep = LiveSessionStep.AguardandoComunicacao;

        void Fail(LiveSessionStep step, string message, LiveSessionFailureKind? failureKind = null)
        {
            if (Interlocked.CompareExchange(ref terminalFlag, 1, 0) == 0)
                session.Fail(step, message, failureKind);

            phaseGate.Set();
            communicationGate.Set();
            configurationGate.Set();
            dataGate.Set();
        }

        parser.ConnectionEstablished += (_, _) =>
        {
            connectionEstablished = true;
            phaseGate.Set();
        };

        parser.ConnectionException += (_, e) =>
        {
            if (!connectionEstablished)
                Fail(LiveSessionStep.Conectando, $"Falha ao conectar no dispositivo: {e.Argument1?.Message ?? "erro desconhecido"}.");
            else if (waitingForConfiguration)
                Fail(waitingStep, "Conexão perdida antes do recebimento do Configuration Frame.");
            else
                Fail(LiveSessionStep.CapturandoDados, "Conexão perdida durante a captura.");
        };

        parser.ConnectionTerminated += (_, _) =>
        {
            if (waitingForConfiguration)
                Fail(waitingStep, "Conexão encerrada antes do recebimento do Configuration Frame.");
            else if (capturing)
                Fail(LiveSessionStep.CapturandoDados, "Conexão perdida durante a captura.");
        };

        parser.ReceivedConfigurationFrame += (_, e) =>
        {
            session.SetConfiguration(LiveDtoMapper.BuildConfiguration(e.Argument));

            // Signals only the CFG latches, NOT dataGate: with AutoStartDataParsingSequence (GSF
            // default), this config frame only triggers the parser to send EnableRealTimeData next -
            // actual continuous data streaming starts some round-trips later. Gating the capture start
            // on this frame used to burn part of the fixed capture window as dead time before any data
            // frame arrived and silently deflate the measured FPS.
            communicationGate.Set();
            configurationGate.Set();
        };

        // Any raw frame (even one the parser cannot decode yet because the CFG is missing) proves the
        // device is talking, which ends the AguardandoComunicacao step.
        parser.ReceivedFrameBufferImage += (_, _) => communicationGate.Set();

        parser.ReceivedDataFrame += (_, e) =>
        {
            communicationGate.Set();
            dataGate.Set();

            if (capturing)
                RecordDataFrame(session, e.Argument);
        };

        parser.PhasorProtocol = request.PhasorProtocol;
        parser.TransportProtocol = request.TransportProtocol;
        parser.ConnectionString = request.ConnectionString;
        parser.DeviceID = request.DeviceIdCode;
        parser.DefinedFrameRate = request.FrameRate;
        parser.AutoRepeatCapturedPlayback = request.AutoRepeat;
        parser.MaximumConnectionAttempts = 1;

        try
        {
            // Phase 1: Conectando - wait for the socket/handshake-level connection to complete.
            session.AdvanceStep(LiveSessionStep.Conectando);
            parser.Start();

            bool signaled = phaseGate.Wait(TimeSpan.FromSeconds(request.MinCommunicationWaitSeconds), cancellationToken);

            if (Volatile.Read(ref terminalFlag) == 1)
                return;

            if (!signaled)
            {
                Fail(LiveSessionStep.Conectando, "Falha ao conectar no dispositivo: tempo excedido.");
                return;
            }

            // Phase 2: AguardandoComunicacao - connected, wait for the first frame of any kind, but no
            // longer than the initial CFG wait: a device that stays silent until it is commanded must
            // reach the forced send instead of timing out here.
            session.AdvanceStep(LiveSessionStep.AguardandoComunicacao);
            waitingForConfiguration = true;
            DateTime initialWaitStart = DateTime.UtcNow;

            communicationGate.Wait(TimeSpan.FromSeconds(request.CfgInitialWaitSeconds), cancellationToken);

            if (Volatile.Read(ref terminalFlag) == 1)
                return;

            // Phase 3: RecebimentoCfg - the CFG is needed to decode any data frame. Wait out what is left
            // of the initial wait for a spontaneous CFG; if it never arrives, force it.
            waitingStep = LiveSessionStep.RecebimentoCfg;
            session.AdvanceStep(LiveSessionStep.RecebimentoCfg);

            TimeSpan remainingInitialWait = TimeSpan.FromSeconds(request.CfgInitialWaitSeconds) - (DateTime.UtcNow - initialWaitStart);

            if (remainingInitialWait < TimeSpan.Zero)
                remainingInitialWait = TimeSpan.Zero;

            bool configurationReceived = configurationGate.Wait(remainingInitialWait, cancellationToken);
            CfgReceiveMode receiveMode = CfgReceiveMode.Automatico;

            if (Volatile.Read(ref terminalFlag) == 1)
                return;

            if (!configurationReceived)
            {
                if (!parser.DeviceSupportsCommands)
                {
                    Fail(
                        LiveSessionStep.RecebimentoCfg,
                        "Falha ao enviar o comando Send Configuration Frame: o dispositivo não aceita comandos nesta conexão.",
                        LiveSessionFailureKind.FalhaEnvioComando);

                    return;
                }

                for (int attempt = 1; attempt <= request.CfgMaxAttempts && !configurationReceived; attempt++)
                {
                    try
                    {
                        // The version registered for the flow (when sent) maps to SendConfigurationFrame1/2/3,
                        // like the desktop app's "Configuration Frame Version" setting. Without it, the parser
                        // default ("latest for the protocol") is sent, as the desktop does with version -1.
                        parser.SendDeviceCommand(ResolveConfigurationFrameCommand(request.ConfigurationFrameVersion, parser.ConfigurationFrameVersion));
                    }
                    catch (Exception ex)
                    {
                        Fail(
                            LiveSessionStep.RecebimentoCfg,
                            $"Falha ao enviar o comando Send Configuration Frame (tentativa {attempt} de {request.CfgMaxAttempts}): {ex.Message}.",
                            LiveSessionFailureKind.FalhaEnvioComando);

                        return;
                    }

                    receiveMode = CfgReceiveMode.SendCfg;
                    configurationReceived = configurationGate.Wait(TimeSpan.FromSeconds(request.CfgRetryIntervalSeconds), cancellationToken);

                    if (Volatile.Read(ref terminalFlag) == 1)
                        return;
                }

                if (!configurationReceived)
                {
                    Fail(
                        LiveSessionStep.RecebimentoCfg,
                        $"Configuration Frame não recebido após {request.CfgMaxAttempts} tentativa(s) de envio do comando.",
                        LiveSessionFailureKind.CfgNaoRecebido);

                    return;
                }
            }

            waitingForConfiguration = false;
            session.SetReceiveMode(receiveMode);

            // With the CFG in hand, wait for the first data frame (same ceiling as before this step
            // existed) so the capture clock starts at the first frame and never deflates the FPS.
            signaled = dataGate.Wait(TimeSpan.FromSeconds(request.MinCommunicationWaitSeconds), cancellationToken);

            if (Volatile.Read(ref terminalFlag) == 1)
                return;

            if (!signaled)
            {
                Fail(LiveSessionStep.AguardandoComunicacao, $"Nenhuma comunicação recebida em {request.MinCommunicationWaitSeconds}s.");
                return;
            }

            // Phase 4: CapturandoDados - accumulate measurements for the capture window.
            phaseGate.Reset();
            DateTime captureStartTime = DateTime.UtcNow;
            capturing = true;
            session.AdvanceStep(LiveSessionStep.CapturandoDados);

            phaseGate.Wait(TimeSpan.FromSeconds(request.CaptureDurationSeconds), cancellationToken);
            capturing = false;

            if (Volatile.Read(ref terminalFlag) == 1)
                return;

            DateTime captureEndTime = DateTime.UtcNow;

            // Phase 5: EncerrandoCaptura
            session.AdvanceStep(LiveSessionStep.EncerrandoCaptura);

            try
            {
                parser.Stop();
            }
            catch (Exception ex)
            {
                Fail(LiveSessionStep.EncerrandoCaptura, $"Falha ao encerrar a captura: {ex.Message}.");
                return;
            }

            // Read GSF's own frame-rate/missing-frame counters right after Stop() (same pattern
            // already used by PmuConnectionTestEngine for the older, non-live test flow) - this is
            // the exact metric the desktop app's status bar shows continuously while connected, as
            // opposed to the RecordDataFrame-based ReceivedFrameCount/FpsWindowSeconds average above,
            // which is a single average across the whole fixed window and never recovers from a stall.
            double calculatedFrameRate = parser.CalculatedFrameRate;
            long totalMissingFrames = parser.TotalMissingFrames;

            session.Complete(captureStartTime, captureEndTime, request.CaptureDurationSeconds, calculatedFrameRate, totalMissingFrames);
        }
        catch (OperationCanceledException)
        {
            // Session was cancelled (DELETE) - no error state to record, just clean up below.
        }
        finally
        {
            try { parser.Stop(); } catch { /* already stopping/stopped */ }
        }
    }

    /// <summary>
    /// Resolves the command used to force the Configuration Frame: the requested version (1, 2 or 3) maps
    /// to <c>SendConfigurationFrame1/2/3</c>, mirroring the desktop app's "Configuration Frame Version"
    /// setting; null or any other value keeps the parser default (latest version for the protocol).
    /// </summary>
    internal static DeviceCommand ResolveConfigurationFrameCommand(int? requestedVersion, DeviceCommand parserDefault)
    {
        return requestedVersion switch
        {
            1 => DeviceCommand.SendConfigurationFrame1,
            2 => DeviceCommand.SendConfigurationFrame2,
            3 => DeviceCommand.SendConfigurationFrame3,
            _ => parserDefault
        };
    }

    private static void RecordDataFrame(LiveSession session, IDataFrame frame)
    {
        DateTime timestamp = frame.Timestamp;

        // Stamped here, synchronously, as the frame is handed off by the parser - this is the
        // closest this process gets to "when the frame actually arrived", used by the consumer to
        // compute real per-frame latency instead of comparing every sample against a single "now"
        // taken after the whole capture window ends.
        DateTime receivedAtUtc = DateTime.UtcNow;

        foreach (IDataCell cell in frame.Cells)
        {
            double frequency = cell.FrequencyValue?.Frequency ?? 0.0D;
            double rocof = cell.FrequencyValue?.DfDt ?? 0.0D;

            List<PmuPhasorMeasurementDto> phasors = new();
            IPhasorValue firstVoltage = null;
            IPhasorValue firstCurrent = null;

            if (cell.PhasorValues is not null)
            {
                foreach (IPhasorValue phasor in cell.PhasorValues)
                {
                    if (phasor?.Definition is null)
                        continue;

                    bool isVoltage = phasor.Definition.PhasorType == PhasorType.Voltage;

                    phasors.Add(new PmuPhasorMeasurementDto
                    {
                        Label = phasor.Definition.Label,
                        Type = isVoltage ? "FV" : "FA",
                        Magnitude = phasor.AdjustedMagnitude(),
                        Angle = phasor.AdjustedAngle().ToDegrees()
                    });

                    if (isVoltage)
                        firstVoltage ??= phasor;
                    else
                        firstCurrent ??= phasor;
                }
            }

            double? activePower = null;
            double? reactivePower = null;

            if (firstVoltage is not null && firstCurrent is not null)
            {
                activePower = PhasorValueBase.CalculatePower(firstVoltage, firstCurrent) / 1000000.0D;
                reactivePower = PhasorValueBase.CalculateVars(firstVoltage, firstCurrent) / 1000000.0D;
            }

            session.AppendMeasurement(cell.IDCode, new PmuMeasurementSampleDto
            {
                Timestamp = timestamp,
                ReceivedAtUtc = receivedAtUtc,
                Frequency = frequency,
                Rocof = rocof,
                ActivePower = activePower,
                ReactivePower = reactivePower,
                Phasors = phasors,
                Stat = cell.StatusFlags
            });
        }
    }
}