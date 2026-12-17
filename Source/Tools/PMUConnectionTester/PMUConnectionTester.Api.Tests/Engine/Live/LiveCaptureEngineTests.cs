using ConnectionTester.Api.Engine.Live;
using ConnectionTester.Api.Models;
using GSF.Communication;
using GSF.PhasorProtocols;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace PMUConnectionTester.Api.Tests.Engine.Live;

/// <summary>
/// Drives the real <see cref="LiveCaptureEngine"/> state machine against the existing sample
/// capture file (via <see cref="TransportProtocol.File"/>, bypassing the public controller's
/// Tcp/Udp-only restriction - the engine itself is transport-agnostic). This is the only practical
/// way to exercise the frame-parsing/DTO-building logic without live PMU hardware.
/// </summary>
[TestClass]
public class LiveCaptureEngineTests
{
    private static readonly string SampleCapturePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TestData", "Sample1344.PmuCapture");

    [TestMethod]
    public void Run_Cancelled_StopsWithoutThrowing()
    {
        LiveSession session = new();
        LiveCaptureEngine engine = new();

        session.Cancel();
        engine.Run(session, FileRequest());

        // No assertion beyond "didn't throw" - cancellation before Run() starts should exit cleanly.
    }

    [TestMethod]
    public void Run_UnresolvableHost_FailsAtConectandoStep()
    {
        LiveCaptureRequest request = new()
        {
            PhasorProtocol = PhasorProtocol.IEEEC37_118V2,
            TransportProtocol = TransportProtocol.Tcp,
            ConnectionString = "server=127.0.0.1; port=1; interface=0.0.0.0; islistener=false",
            DeviceIdCode = 1,
            FrameRate = 30,
            MinCommunicationWaitSeconds = 3,
            CaptureDurationSeconds = 3
        };

        LiveSession session = new();
        LiveCaptureEngine engine = new();

        engine.Run(session, request);

        LiveSessionStatusDto status = session.ToStatusDto();
        Assert.AreEqual(LiveSessionStatus.Erro, status.Status);
        Assert.AreEqual(LiveSessionStep.Conectando, status.Step);
        StringAssert.Contains(status.ErrorMessage, "Falha ao conectar");
    }

    [TestMethod]
    public void Run_ValidSampleCapture_ReachesConcluidoWithRealMeasurements()
    {
        Assert.IsTrue(System.IO.File.Exists(SampleCapturePath), $"Test capture file not found at {SampleCapturePath}");

        LiveSession session = new();
        LiveCaptureEngine engine = new();

        engine.Run(session, FileRequest());

        LiveSessionStatusDto status = session.ToStatusDto();
        Assert.AreEqual(LiveSessionStatus.Concluida, status.Status, status.ErrorMessage);
        Assert.AreEqual(LiveSessionStep.Concluido, status.Step);

        // The sample capture carries its own CFG, so no device command is involved: Automatico.
        Assert.AreEqual(CfgReceiveMode.Automatico, status.ReceiveMode);
        Assert.IsNull(status.FailureKind);

        Assert.IsTrue(session.TryGetConfiguration(out PmuConfigurationDto configuration));
        Assert.AreEqual("Success", configuration.Result);
        Assert.IsTrue(configuration.Cells.Count > 0);
        Assert.IsFalse(string.IsNullOrWhiteSpace(configuration.Cells[0].StationName));
        Assert.IsTrue(configuration.Cells[0].Phasors.Count > 0);

        Assert.IsTrue(session.TryGetMeasurements(out var series));
        Assert.IsTrue(series.Count > 0);

        PmuMeasurementSeriesDto deviceSeries = series[0];
        Assert.IsTrue(deviceSeries.Measurements.Count > 0);
        Assert.AreEqual(deviceSeries.Measurements.Count, deviceSeries.ReceivedFrameCount);

        // GSF's own live frame-rate/missing-frame counters, read from the same MultiProtocolFrameParser
        // instance right after it stops - the same CalculatedFrameRate the desktop app's status bar
        // shows continuously while connected for a real Tcp/Udp device (the only transports the live
        // controller accepts - see LiveConnectionTesterController.TryParseTransportProtocol). Empirically,
        // GSF does not populate CalculatedFrameRate for TransportProtocol.File playback (used only by
        // this test harness), so this asserts the value is read/plumbed through without throwing rather
        // than asserting a specific magnitude.
        Assert.IsTrue(deviceSeries.CalculatedFrameRate >= 0.0D);
        Assert.IsTrue(deviceSeries.TotalMissingFrames >= 0L);

        PmuMeasurementSampleDto sample = deviceSeries.Measurements[0];
        Assert.AreNotEqual(0.0D, sample.Frequency);
        Assert.IsTrue(sample.Phasors.Count > 0);
        Assert.IsTrue(sample.Phasors.All(p => p.Type == "FV" || p.Type == "FA"));

        // ReceivedAtUtc is stamped independently from the frame's own source timestamp - it must be
        // populated (not the default DateTime) and, since it reflects wall-clock time at parse time
        // while the sample capture file may carry historic timestamps, it need not be close to
        // sample.Timestamp.
        Assert.AreNotEqual(default(DateTime), sample.ReceivedAtUtc);
        Assert.IsTrue(deviceSeries.Measurements.All(m => m.ReceivedAtUtc != default(DateTime)));
    }

    [TestMethod]
    public void Run_DeviceNeverSendsConfigurationFrame_ForcesCommandThenFailsAtRecebimentoCfg()
    {
        // A TCP peer that accepts the connection and then stays silent, like a PMU/PDC that only
        // answers after it is commanded. Everything the engine writes is counted.
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        long receivedBytes = 0;

        Task peer = Task.Run(() =>
        {
            try
            {
                using System.Net.Sockets.TcpClient client = listener.AcceptTcpClient();
                byte[] buffer = new byte[1024];
                NetworkStream stream = client.GetStream();
                int read;

                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    System.Threading.Interlocked.Add(ref receivedBytes, read);
            }
            catch (Exception)
            {
                // Listener stopped or connection reset at the end of the test.
            }
        });

        try
        {
            LiveCaptureRequest request = new()
            {
                PhasorProtocol = PhasorProtocol.IEEEC37_118V2,
                TransportProtocol = TransportProtocol.Tcp,
                ConnectionString = $"server=127.0.0.1; port={port}; interface=0.0.0.0; islistener=false",
                DeviceIdCode = 1,
                FrameRate = 30,
                MinCommunicationWaitSeconds = 5,
                CaptureDurationSeconds = 3,
                CfgInitialWaitSeconds = 1,
                CfgMaxAttempts = 2,
                CfgRetryIntervalSeconds = 1
            };

            LiveSession session = new();
            LiveCaptureEngine engine = new();
            Stopwatch stopwatch = Stopwatch.StartNew();

            engine.Run(session, request);

            stopwatch.Stop();
            LiveSessionStatusDto status = session.ToStatusDto();

            Assert.AreEqual(LiveSessionStatus.Erro, status.Status);
            Assert.AreEqual(LiveSessionStep.RecebimentoCfg, status.Step);
            Assert.AreEqual(LiveSessionFailureKind.CfgNaoRecebido, status.FailureKind, status.ErrorMessage);
            StringAssert.Contains(status.ErrorMessage, "2 tentativa(s)");
            Assert.IsNull(status.ReceiveMode);

            // Initial wait (1s) + 2 attempts x 1s: the engine really waited out every attempt.
            Assert.IsTrue(stopwatch.Elapsed >= TimeSpan.FromSeconds(2.5), $"Run ended too early: {stopwatch.Elapsed}.");
            Assert.IsTrue(System.Threading.Interlocked.Read(ref receivedBytes) > 0, "The peer received no command bytes.");
        }
        finally
        {
            listener.Stop();
            peer.Wait(TimeSpan.FromSeconds(2));
        }
    }

    [DataTestMethod]
    [DataRow(1, DeviceCommand.SendConfigurationFrame1)]
    [DataRow(2, DeviceCommand.SendConfigurationFrame2)]
    [DataRow(3, DeviceCommand.SendConfigurationFrame3)]
    public void ResolveConfigurationFrameCommand_RegisteredVersion_MapsToMatchingCommand(int version, DeviceCommand expected)
    {
        DeviceCommand result = LiveCaptureEngine.ResolveConfigurationFrameCommand(version, DeviceCommand.SendLatestConfigurationFrameVersion);

        Assert.AreEqual(expected, result);
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow(0)]
    [DataRow(4)]
    [DataRow(-1)]
    public void ResolveConfigurationFrameCommand_NoOrUnknownVersion_KeepsParserDefault(int? version)
    {
        DeviceCommand result = LiveCaptureEngine.ResolveConfigurationFrameCommand(version, DeviceCommand.SendLatestConfigurationFrameVersion);

        Assert.AreEqual(DeviceCommand.SendLatestConfigurationFrameVersion, result);
    }

    [DataTestMethod]
    [DataRow(1, (ushort)DeviceCommand.SendConfigurationFrame1)]
    [DataRow(2, (ushort)DeviceCommand.SendConfigurationFrame2)]
    public void Run_RegisteredConfigurationFrameVersion_SendsThatCommandOnEveryAttempt(int version, ushort expectedCommandWord)
    {
        // A silent TCP peer records everything the engine writes, so the command frames (IEEE C37.118:
        // AA 4x, size, idcode, soc, fracsec, CMD word at offset 14) can be decoded afterwards.
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        List<byte> received = new();

        Task peer = Task.Run(() =>
        {
            try
            {
                using System.Net.Sockets.TcpClient client = listener.AcceptTcpClient();
                byte[] buffer = new byte[1024];
                NetworkStream stream = client.GetStream();
                int read;

                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    lock (received)
                        received.AddRange(buffer.Take(read));
                }
            }
            catch (Exception)
            {
                // Listener stopped or connection reset at the end of the test.
            }
        });

        try
        {
            LiveCaptureRequest request = new()
            {
                PhasorProtocol = PhasorProtocol.IEEEC37_118V2,
                TransportProtocol = TransportProtocol.Tcp,
                ConnectionString = $"server=127.0.0.1; port={port}; interface=0.0.0.0; islistener=false",
                DeviceIdCode = 1,
                FrameRate = 30,
                MinCommunicationWaitSeconds = 5,
                CaptureDurationSeconds = 3,
                CfgInitialWaitSeconds = 1,
                CfgMaxAttempts = 2,
                CfgRetryIntervalSeconds = 1,
                ConfigurationFrameVersion = version
            };

            LiveSession session = new();

            new LiveCaptureEngine().Run(session, request);

            LiveSessionStatusDto status = session.ToStatusDto();
            Assert.AreEqual(LiveSessionFailureKind.CfgNaoRecebido, status.FailureKind, status.ErrorMessage);

            byte[] bytes;

            lock (received)
                bytes = received.ToArray();

            List<ushort> commandWords = DecodeCommandWords(bytes);

            Assert.IsTrue(
                commandWords.Count(word => word == expectedCommandWord) >= 2,
                $"Expected at least 2 command frames with CMD 0x{expectedCommandWord:X4}; got [{string.Join(", ", commandWords.Select(word => "0x" + word.ToString("X4")))}].");
        }
        finally
        {
            listener.Stop();
            peer.Wait(TimeSpan.FromSeconds(2));
        }
    }

    private static List<ushort> DecodeCommandWords(byte[] bytes)
    {
        List<ushort> words = new();
        int offset = 0;

        while (offset + 18 <= bytes.Length && bytes[offset] == 0xAA)
        {
            int size = (bytes[offset + 2] << 8) | bytes[offset + 3];

            if (size < 18 || offset + size > bytes.Length)
                break;

            words.Add((ushort)((bytes[offset + 14] << 8) | bytes[offset + 15]));
            offset += size;
        }

        return words;
    }

    private static LiveCaptureRequest FileRequest(int minCommunicationWaitSeconds = 10, int captureDurationSeconds = 3) => new()
    {
        PhasorProtocol = PhasorProtocol.IEEE1344,
        TransportProtocol = TransportProtocol.File,
        ConnectionString = $"file={SampleCapturePath}",
        DeviceIdCode = 0,
        FrameRate = 30,
        AutoRepeat = true,
        MinCommunicationWaitSeconds = minCommunicationWaitSeconds,
        CaptureDurationSeconds = captureDurationSeconds
    };
}