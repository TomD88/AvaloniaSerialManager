using System.Diagnostics;
using System.IO.Ports;
using AvaloniaSerialManager.Models;

namespace AvaloniaSerialManager.Services;

/// <summary>
/// Passively captures data from a serial port and produces a report describing
/// activity, framing and (heuristically) the most likely baud rate.
/// </summary>
public sealed class PortActivityScanner
{
    public async Task<ScanReport> ScanActivityAsync(
        SerialPortSettings settings,
        TimeSpan duration,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        settings.Validate();

        progress?.Report(new ScanProgress(0, $"Apertura di {settings.PortName}…"));
        var capture = await CaptureAsync(settings, duration, cancellationToken).ConfigureAwait(false);
        var profile = SerialDataAnalyzer.Analyze(capture.Data);

        progress?.Report(new ScanProgress(100, "Analisi completata."));

        return new ScanReport
        {
            PortName = settings.PortName,
            StartedAt = DateTimeOffset.Now,
            Duration = capture.Elapsed,
            TotalBytes = capture.Data.Length,
            BytesPerSecond = capture.Elapsed.TotalSeconds > 0 ? capture.Data.Length / capture.Elapsed.TotalSeconds : 0,
            ChunkCount = capture.ChunkCount,
            Profile = profile,
            Timeline = capture.Timeline
        };
    }

    public async Task<ScanReport> AutoDetectBaudAsync(
        SerialPortSettings baseSettings,
        IReadOnlyList<int> candidateBaudRates,
        TimeSpan durationPerCandidate,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidateBaudRates);

        var candidates = candidateBaudRates
            .Where(rate => rate is >= 50 and <= 4_000_000)
            .Append(baseSettings.BaudRate)
            .Distinct()
            .OrderBy(rate => rate)
            .ToList();

        var results = new List<(int BaudRate, DataProfile Profile, int Bytes, IReadOnlyList<ThroughputSample> Timeline)>();

        for (var i = 0; i < candidates.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var baud = candidates[i];
            var percent = candidates.Count == 0 ? 0 : (double)i / candidates.Count * 100;

            progress?.Report(new ScanProgress(
                percent,
                $"Campionamento a {baud} baud ({i + 1}/{candidates.Count})…"));

            var probe = baseSettings.Clone();
            probe.BaudRate = baud;

            var capture = await CaptureAsync(probe, durationPerCandidate, cancellationToken).ConfigureAwait(false);
            var profile = SerialDataAnalyzer.Analyze(capture.Data);

            results.Add((baud, profile, capture.Data.Length, capture.Timeline));
        }

        var ranked = results
            .Select(r => SerialDataAnalyzer.ToCandidate(r.BaudRate, r.Profile))
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.TotalBytes)
            .ToList();

        var best = ranked.FirstOrDefault();
        var second = ranked.Skip(1).FirstOrDefault();
        var bestProfile = best is null
            ? new DataProfile()
            : results.First(r => r.BaudRate == best.BaudRate).Profile;
        IReadOnlyList<ThroughputSample> bestTimeline = best is null
            ? []
            : results.First(r => r.BaudRate == best.BaudRate).Timeline;

        var confidence = 0.0;
        int? suggested = null;

        if (best is not null && best.TotalBytes > 0 && best.Score > 0.15)
        {
            suggested = best.BaudRate;
            var gap = second is null || best.Score <= 0
                ? 1
                : Math.Clamp((best.Score - second.Score) / best.Score, 0, 1);
            confidence = Math.Clamp(best.Score * 0.55 + gap * 0.45, 0, 1);
        }

        progress?.Report(new ScanProgress(100,
            suggested is null ? "Nessun baud rate riconoscibile rilevato." : $"Baud rate suggerito: {suggested}."));

        return new ScanReport
        {
            PortName = baseSettings.PortName,
            StartedAt = DateTimeOffset.Now,
            Duration = TimeSpan.FromTicks(durationPerCandidate.Ticks * candidates.Count),
            TotalBytes = best?.TotalBytes ?? 0,
            BytesPerSecond = durationPerCandidate.TotalSeconds > 0
                ? (best?.TotalBytes ?? 0) / durationPerCandidate.TotalSeconds
                : 0,
            ChunkCount = 0,
            Profile = bestProfile,
            SuggestedBaudRate = suggested,
            Confidence = confidence,
            Candidates = ranked,
            Timeline = bestTimeline
        };
    }

    private static async Task<CaptureResult> CaptureAsync(
        SerialPortSettings settings,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            using var port = new SerialPort(
                settings.PortName,
                settings.BaudRate,
                settings.Parity,
                settings.DataBits,
                settings.StopBits)
            {
                Handshake = settings.Handshake,
                ReadTimeout = Math.Clamp(settings.ReadTimeoutMs, 50, 500),
                WriteTimeout = settings.WriteTimeoutMs
            };

            try
            {
                port.DtrEnable = settings.DtrEnable;
                port.RtsEnable = settings.RtsEnable;
            }
            catch (PlatformNotSupportedException)
            {
                // Ignore platforms without modem control lines.
            }

            try
            {
                port.Open();
            }
            catch (Exception ex)
            {
                throw new SerialPortOpenException(
                    $"Impossibile aprire {settings.PortName} per l'analisi: {ex.Message}", ex);
            }

            using var buffer = new MemoryStream();
            var readBuffer = new byte[4096];
            var chunkCount = 0;
            var totalRead = 0L;
            var timeline = new ActivityTimeline(capacity: 600, minimumInterval: TimeSpan.FromMilliseconds(250));
            var stopwatch = Stopwatch.StartNew();

            timeline.Reset();

            while (stopwatch.Elapsed < duration && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var read = port.BaseStream.Read(readBuffer, 0, readBuffer.Length);
                    if (read > 0)
                    {
                        buffer.Write(readBuffer, 0, read);
                        totalRead += read;
                        chunkCount++;
                    }

                    timeline.Add(stopwatch.Elapsed, totalRead, 0);
                }
                catch (TimeoutException)
                {
                    // No bytes arrived in the read window; record the idle gap.
                    timeline.Add(stopwatch.Elapsed, totalRead, 0);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            timeline.Add(stopwatch.Elapsed, totalRead, 0, force: true);

            return new CaptureResult(buffer.ToArray(), chunkCount, stopwatch.Elapsed, timeline.Samples.ToArray());
        }, cancellationToken).ConfigureAwait(false);
    }

    private sealed record CaptureResult(
        byte[] Data,
        int ChunkCount,
        TimeSpan Elapsed,
        IReadOnlyList<ThroughputSample> Timeline);
}
