using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Symbols;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.EventPipe;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers;
using RuntimeAnalyzer.Events;
using RuntimeAnalyzer.Models;
using EventLevel = System.Diagnostics.Tracing.EventLevel;
using ModelTraceEvent = RuntimeAnalyzer.Models.TraceEvent;
using ModelTraceEventType = RuntimeAnalyzer.Models.TraceEventType;

namespace RuntimeAnalyzer.Services;

/// <summary>
/// Captures CLR stack samples using EventPipe segments (.nettrace converted to .etlx).
/// Extracts managed method stacks, source locations, GC allocations, and memory deltas.
/// </summary>
public sealed class EventPipeRuntimeTraceProvider : IRuntimeTraceProvider
{
    private const double DefaultSampleDurationMs = 1.0;
    private const double MaxSampleDurationMs = 250.0;
    private const double MinSampleIntervalMs = 50.0;
    private const int MaxSamplesPerSegment = 60;
    private const int MaxStackDepth = 10;
    private const int SegmentDurationMs = 1500;

    private readonly VisualStudioDebugProcessService processService;
    private readonly ConcurrentDictionary<int, long> pendingAllocatedBytes = new();
    private readonly Dictionary<int, double> lastSampleTimePerThread = new();

    private CancellationTokenSource? linkedCts;
    private Task? captureTask;
    private EventPipeSession? activeSession;
    private int sessionStopInProgress;
    private int targetProcessId;
    private string symbolPath = string.Empty;
    private DateTime segmentOriginUtc;
    private int publishedInSegment;

    public EventPipeRuntimeTraceProvider(VisualStudioDebugProcessService processService)
    {
        this.processService = processService;
    }

    public event EventHandler<MethodTraceEventArgs>? TraceReceived;

    public string Description => targetProcessId == 0
        ? "CLR EventPipe sampling"
        : $"CLR EventPipe sampling (PID {targetProcessId})";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (captureTask is { IsCompleted: false }) return;

        pendingAllocatedBytes.Clear();
        targetProcessId = await processService.GetDebuggedProcessIdAsync(cancellationToken);

        try
        {
            using var process = Process.GetProcessById(targetProcessId);
            symbolPath = Path.GetDirectoryName(process.MainModule?.FileName) ?? string.Empty;
        }
        catch
        {
            symbolPath = string.Empty;
        }

        if (!DiagnosticsClient.GetPublishedProcesses().Contains(targetProcessId))
        {
            throw new InvalidOperationException(
                $"Target process {targetProcessId} has no published .NET diagnostics channel. Ensure the application is .NET Core 3.0+.");
        }

        linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        captureTask = Task.Run(() => CaptureLoopAsync(linkedCts.Token), linkedCts.Token);
    }

    private async Task CaptureLoopAsync(CancellationToken token)
    {
        var providers = new List<EventPipeProvider>
        {
            new("Microsoft-Windows-DotNETRuntime", EventLevel.Verbose,
                (long)(ClrTraceEventParser.Keywords.Default | ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.GCHeapAndTypeNames)),
            new("Microsoft-DotNETCore-SampleProfiler", EventLevel.Informational, 0)
        };

        var client = new DiagnosticsClient(targetProcessId);

        while (!token.IsCancellationRequested)
        {
            var tracePath = Path.Combine(Path.GetTempPath(), $"RuntimeAnalyzer-{Guid.NewGuid():N}.nettrace");
            string? etlxPath = null;

            try
            {
                activeSession = await client.StartEventPipeSessionAsync(providers, true, 256, token);
                segmentOriginUtc = DateTime.UtcNow;

                var memorySnapshots = new List<MemorySnapshot>();
                using (var outputStream = new FileStream(tracePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    var copyTask = activeSession.EventStream.CopyToAsync(outputStream, 81920, token);
                    var stopwatch = Stopwatch.StartNew();

                    try
                    {
                        using var process = Process.GetProcessById(targetProcessId);
                        while (stopwatch.ElapsedMilliseconds < SegmentDurationMs && !token.IsCancellationRequested)
                        {
                            process.Refresh();
                            memorySnapshots.Add(new MemorySnapshot(stopwatch.Elapsed.TotalMilliseconds, process.PrivateMemorySize64));
                            await Task.Delay(50, token);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception) { }

                    StopActiveSession();

                    try
                    {
                        await copyTask;
                    }
                    catch (OperationCanceledException) { }
                }

                activeSession.Dispose();
                activeSession = null;

                if (new FileInfo(tracePath).Length > 0)
                {
                    etlxPath = TraceLog.CreateFromEventPipeDataFile(tracePath);
                    ProcessSegmentTraceLog(etlxPath, memorySnapshots);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (ServerNotAvailableException ex)
            {
                throw new InvalidOperationException($"Lost diagnostics connection to process {targetProcessId}.", ex);
            }
            finally
            {
                activeSession?.Dispose();
                activeSession = null;
                CleanupFiles(tracePath, etlxPath);
            }
        }
    }

    private void ProcessSegmentTraceLog(string etlxPath, IReadOnlyList<MemorySnapshot> memorySnapshots)
    {
        lastSampleTimePerThread.Clear();
        publishedInSegment = 0;

        using var log = new TraceLog(etlxPath);
        using var eventSource = log.Events.GetSource();
        using var symbolReader = new SymbolReader(TextWriter.Null, symbolPath, null);

        eventSource.Clr.GCAllocationTick += data =>
        {
            pendingAllocatedBytes.AddOrUpdate(data.ThreadID, data.AllocationAmount64, (_, current) => current + data.AllocationAmount64);
        };

        var profilerParser = new SampleProfilerTraceEventParser(eventSource);
        profilerParser.ThreadSample += sample => OnThreadSample(sample, symbolReader, memorySnapshots);

        eventSource.Process();
    }

    private void OnThreadSample(Microsoft.Diagnostics.Tracing.TraceEvent sample, SymbolReader symbolReader, IReadOnlyList<MemorySnapshot> memorySnapshots)
    {
        if (publishedInSegment >= MaxSamplesPerSegment) return;

        var hasPrevious = lastSampleTimePerThread.TryGetValue(sample.ThreadID, out var previousMs);
        if (hasPrevious && (sample.TimeStampRelativeMSec - previousMs) < MinSampleIntervalMs) return;

        var frames = new List<FrameInfo>();
        for (var stack = sample.CallStack(); stack != null; stack = stack.Caller)
        {
            var address = stack.CodeAddress;
            var name = address?.FullMethodName;
            if (address == null || string.IsNullOrEmpty(name) || !IsApplicationMethod(name!)) continue;

            string? fileName = null;
            int? lineNumber = null;
            try
            {
                var source = address.GetSourceLine(symbolReader);
                if (source != null)
                {
                    fileName = source.SourceFile?.BuildTimeFilePath;
                    if (source.LineNumber > 0) lineNumber = source.LineNumber;
                }
            }
            catch { /* PDB unavailable or symbol format unsupported */ }

            frames.Add(new FrameInfo(name!, fileName, lineNumber));
        }

        if (frames.Count == 0) return;

        if (frames.Count > MaxStackDepth)
        {
            frames.RemoveRange(MaxStackDepth, frames.Count - MaxStackDepth);
        }

        frames.Reverse();

        var elapsedMs = hasPrevious
            ? Math.Min(MaxSampleDurationMs, Math.Max(DefaultSampleDurationMs, sample.TimeStampRelativeMSec - previousMs))
            : DefaultSampleDurationMs;

        lastSampleTimePerThread[sample.ThreadID] = sample.TimeStampRelativeMSec;
        publishedInSegment++;

        var end = segmentOriginUtc.AddMilliseconds(sample.TimeStampRelativeMSec);
        var timestamp = end.AddMilliseconds(-elapsedMs);

        pendingAllocatedBytes.TryRemove(sample.ThreadID, out var allocatedBytes);
        var memoryBefore = LookupMemory(memorySnapshots, Math.Max(0, sample.TimeStampRelativeMSec - elapsedMs));
        var memoryAfter = LookupMemory(memorySnapshots, sample.TimeStampRelativeMSec);

        foreach (var frame in frames)
        {
            PublishEvent(ModelTraceEventType.MethodEnter, frame, sample.ThreadID, timestamp, memoryBefore, memoryBefore, 0, 0);
        }

        for (var i = frames.Count - 1; i >= 0; i--)
        {
            PublishEvent(ModelTraceEventType.MethodExit, frames[i], sample.ThreadID, end, memoryBefore, memoryAfter, memoryAfter - memoryBefore, allocatedBytes);
        }
    }

    private static bool IsApplicationMethod(string method)
    {
        if (string.IsNullOrWhiteSpace(method) || method.StartsWith("[", StringComparison.Ordinal)) return false;

        var clean = method.TrimStart();
        return !clean.StartsWith("System.", StringComparison.Ordinal)
            && !clean.StartsWith("Microsoft.", StringComparison.Ordinal)
            && !clean.StartsWith("Interop", StringComparison.Ordinal)
            && !clean.StartsWith("NativeMethods", StringComparison.Ordinal)
            && !clean.StartsWith("SafeNativeMethods", StringComparison.Ordinal)
            && !clean.StartsWith("PInvoke", StringComparison.OrdinalIgnoreCase)
            && !clean.StartsWith("mscorlib!", StringComparison.OrdinalIgnoreCase)
            && !clean.StartsWith("System.Private.CoreLib!", StringComparison.OrdinalIgnoreCase)
            && !clean.StartsWith("coreclr!", StringComparison.OrdinalIgnoreCase)
            && !clean.StartsWith("clr!", StringComparison.OrdinalIgnoreCase)
            && !clean.StartsWith("ntdll!", StringComparison.OrdinalIgnoreCase)
            && !clean.StartsWith("kernel32!", StringComparison.OrdinalIgnoreCase)
            && !clean.StartsWith("KernelBase!", StringComparison.OrdinalIgnoreCase)
            && clean.IndexOf("GetQueuedCompletionStatus", StringComparison.OrdinalIgnoreCase) < 0
            && clean.IndexOf("IL_STUB_", StringComparison.OrdinalIgnoreCase) < 0
            && clean.IndexOf("EventPipe", StringComparison.OrdinalIgnoreCase) < 0
            && clean.IndexOf("SampleProfiler", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static long LookupMemory(IReadOnlyList<MemorySnapshot> snapshots, double timeMs)
    {
        if (snapshots.Count == 0) return 0;
        var result = snapshots[0];
        for (var i = 1; i < snapshots.Count && snapshots[i].TimeMs <= timeMs; i++)
        {
            result = snapshots[i];
        }
        return result.PrivateBytes;
    }

    private void PublishEvent(
        ModelTraceEventType type,
        FrameInfo frame,
        int threadId,
        DateTime timestamp,
        long memoryBefore,
        long memoryAfter,
        long memoryDelta,
        long allocatedBytes)
    {
        var fullName = frame.FullName;
        var splitIndex = fullName.LastIndexOf('.');

        var traceEvent = new ModelTraceEvent
        {
            EventType = type,
            MethodId = fullName,
            ClassName = splitIndex > 0 ? fullName.Substring(0, splitIndex) : "Managed",
            MethodName = splitIndex > 0 ? fullName.Substring(splitIndex + 1) : fullName,
            ThreadId = threadId,
            Timestamp = timestamp,
            FileName = frame.FileName,
            LineNumber = frame.LineNumber,
            MemoryBefore = memoryBefore,
            MemoryAfter = memoryAfter,
            MemoryDelta = memoryDelta,
            AllocatedBytes = allocatedBytes
        };

        TraceReceived?.Invoke(this, new MethodTraceEventArgs(traceEvent));
    }

    public async Task StopAsync()
    {
        linkedCts?.Cancel();
        await Task.Run(StopActiveSession);

        try
        {
            if (captureTask != null) await captureTask;
        }
        catch (OperationCanceledException) { }
        finally
        {
            captureTask = null;
            linkedCts?.Dispose();
            linkedCts = null;
            targetProcessId = 0;
        }
    }

    private void StopActiveSession()
    {
        if (Interlocked.CompareExchange(ref sessionStopInProgress, 1, 0) != 0) return;
        try
        {
            activeSession?.Stop();
        }
        catch { /* Ignore disconnects or already stopped sessions */ }
        finally
        {
            Interlocked.Exchange(ref sessionStopInProgress, 0);
        }
    }

    private static void CleanupFiles(string tracePath, string? etlxPath)
    {
        SafeDelete(tracePath);
        if (string.IsNullOrEmpty(etlxPath)) return;

        SafeDelete(etlxPath);
        SafeDelete(etlxPath + ".symbols");
        SafeDelete(etlxPath + ".containers");
    }

    private static void SafeDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    public void Dispose()
    {
        linkedCts?.Cancel();
        StopActiveSession();
        activeSession?.Dispose();
        linkedCts?.Dispose();
    }

    private sealed class FrameInfo
    {
        public FrameInfo(string fullName, string? fileName, int? lineNumber)
        {
            FullName = fullName;
            FileName = fileName;
            LineNumber = lineNumber;
        }
        public string FullName { get; }
        public string? FileName { get; }
        public int? LineNumber { get; }
    }

    private sealed class MemorySnapshot
    {
        public MemorySnapshot(double timeMs, long privateBytes)
        {
            TimeMs = timeMs;
            PrivateBytes = privateBytes;
        }
        public double TimeMs { get; }
        public long PrivateBytes { get; }
    }
}
