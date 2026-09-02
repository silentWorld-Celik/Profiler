using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing.EventPipe;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Symbols;
using RuntimeAnalyzer.Events;
using RuntimeAnalyzer.Models;

namespace RuntimeAnalyzer.Services;

/// <summary>
/// Captures real CLR stack samples in short EventPipe segments. Each segment is converted to
/// TraceLog after CLR rundown so sampled instruction addresses resolve to managed methods.
/// </summary>
public sealed class EventPipeRuntimeTraceProvider : IRuntimeTraceProvider
{
    private readonly VisualStudioDebugProcessService processService;
    private readonly ConcurrentDictionary<int, long> pendingAllocatedBytes = new();
    private CancellationTokenSource? linkedCts;
    private Task? processingTask;
    private EventPipeSession? activeSession;
    private int sessionStopInProgress;
    private int targetProcessId;
    private DateTime segmentOriginUtc;
    private string symbolPath = "";
    private readonly Dictionary<int, double> lastPublishedSampleMs = new();
    private int publishedSamplesInSegment;
    private const double InitialSampleDurationMs = 1;
    private const double MaximumSampleDurationMs = 250;
    private const double MinimumSampleSpacingMs = 50;
    private const int MaximumSamplesPerSegment = 60;
    private const int MaximumStackDepth = 10;

    public EventPipeRuntimeTraceProvider(VisualStudioDebugProcessService processService)
    {
        this.processService = processService;
    }

    public event EventHandler<MethodTraceEventArgs>? TraceReceived;
    public string Description => targetProcessId == 0 ? "CLR EventPipe sampling" : $"CLR EventPipe sampling PID {targetProcessId}";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (processingTask is { IsCompleted: false }) return;
        pendingAllocatedBytes.Clear();
        targetProcessId = await processService.GetDebuggedProcessIdAsync(cancellationToken);
        try
        {
            using (var process = System.Diagnostics.Process.GetProcessById(targetProcessId))
                symbolPath = Path.GetDirectoryName(process.MainModule?.FileName) ?? "";
        }
        catch (Exception) { symbolPath = ""; }
        linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!DiagnosticsClient.GetPublishedProcesses().Contains(targetProcessId))
            throw CreateAttachException(new ServerNotAvailableException("The target has no published diagnostics channel."));
        processingTask = Task.Run(() => CaptureLoopAsync(linkedCts.Token), linkedCts.Token);
    }

    private async Task CaptureLoopAsync(CancellationToken token)
    {
        var providers = new List<EventPipeProvider>
        {
            // GCAllocationTick is a Verbose CLR event. Informational silently produced no
            // allocation data, leaving all memory fields at zero.
            new("Microsoft-Windows-DotNETRuntime", EventLevel.Verbose,
                (long)(ClrTraceEventParser.Keywords.Default | ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.GCHeapAndTypeNames)),
            new("Microsoft-DotNETCore-SampleProfiler", EventLevel.Informational, 0)
        };
        while (!token.IsCancellationRequested)
        {
            var tracePath = Path.Combine(Path.GetTempPath(), $"RuntimeAnalyzer-{Guid.NewGuid():N}.nettrace");
            string? etlxPath = null;
            try
            {
                activeSession = await new DiagnosticsClient(targetProcessId).StartEventPipeSessionAsync(providers, true, 256, token);
                segmentOriginUtc = DateTime.UtcNow;
                var memorySnapshots = new List<MemorySnapshot>();
                using (var output = new FileStream(
                    tracePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.Read))
                {
                    var copyTask = activeSession.EventStream.CopyToAsync(output, 81920, token);
                    var captureTimer = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        using (var process = System.Diagnostics.Process.GetProcessById(targetProcessId))
                        {
                            while (captureTimer.Elapsed < TimeSpan.FromSeconds(1.5) && !token.IsCancellationRequested)
                            {
                                process.Refresh();
                                memorySnapshots.Add(new MemorySnapshot(captureTimer.Elapsed.TotalMilliseconds, process.PrivateMemorySize64));
                                await Task.Delay(50, token);
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (InvalidOperationException) { }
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
                    ProcessTraceLog(etlxPath, memorySnapshots);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (ServerNotAvailableException ex) { throw CreateAttachException(ex); }
            finally
            {
                activeSession?.Dispose();
                activeSession = null;
                TryDelete(tracePath);

                if (etlxPath != null) TryDelete(etlxPath);
            }
        }
    }

    private void ProcessTraceLog(string etlxPath, IReadOnlyList<MemorySnapshot> memorySnapshots)
    {
        lastPublishedSampleMs.Clear();
        publishedSamplesInSegment = 0;
        using (var log = new TraceLog(etlxPath))
        using (var eventSource = log.Events.GetSource())
        using (var symbolReader = new SymbolReader(TextWriter.Null, symbolPath, null))
        {
            eventSource.Clr.GCAllocationTick += data =>
            {
                pendingAllocatedBytes.AddOrUpdate(data.ThreadID, data.AllocationAmount64, (_, current) => current + data.AllocationAmount64);
            };
            var parser = new SampleProfilerTraceEventParser(eventSource);
            parser.ThreadSample += sample => OnThreadSample(sample, symbolReader, memorySnapshots);
            eventSource.Process();
        }
    }

    private void OnThreadSample(ClrThreadSampleTraceData sample, SymbolReader symbolReader, IReadOnlyList<MemorySnapshot> memorySnapshots)
    {
        if (publishedSamplesInSegment >= MaximumSamplesPerSegment) return;
        var hasPreviousSample = lastPublishedSampleMs.TryGetValue(sample.ThreadID, out var previous);
        if (hasPreviousSample && sample.TimeStampRelativeMSec - previous < MinimumSampleSpacingMs) return;

        var frames = new List<FrameInfo>();
        for (var stack = sample.CallStack(); stack != null; stack = stack.Caller)
        {
            var address = stack.CodeAddress;
            var name = address?.FullMethodName;
            if (address == null || name == null || !IsApplicationFrame(name)) continue;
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
            catch (Exception) { /* Missing or unsupported PDB: keep the sampled frame. */ }
            frames.Add(new FrameInfo(name, fileName, lineNumber));
        }
        if (frames.Count == 0) return;
        // Prefer the leaf side of very deep framework stacks; it is usually where user work lives.
        if (frames.Count > MaximumStackDepth) frames.RemoveRange(MaximumStackDepth, frames.Count - MaximumStackDepth);
        frames.Reverse();
        var elapsedMs = hasPreviousSample
            ? Math.Min(MaximumSampleDurationMs, Math.Max(InitialSampleDurationMs, sample.TimeStampRelativeMSec - previous))
            : InitialSampleDurationMs;
        lastPublishedSampleMs[sample.ThreadID] = sample.TimeStampRelativeMSec;
        publishedSamplesInSegment++;
        // A sampled stack describes the execution interval that led up to the sample. Using the
        // observed interval avoids inventing an identical 10 ms duration for every row.
        var end = segmentOriginUtc.AddMilliseconds(sample.TimeStampRelativeMSec);
        var timestamp = end.AddMilliseconds(-elapsedMs);
        pendingAllocatedBytes.TryRemove(sample.ThreadID, out var allocatedBytes);
        var memoryBefore = FindMemory(memorySnapshots, Math.Max(0, sample.TimeStampRelativeMSec - elapsedMs));
        var memoryAfter = FindMemory(memorySnapshots, sample.TimeStampRelativeMSec);
        foreach (var frame in frames)
        {
            Publish(
                TraceEventType.MethodEnter,
                frame,
                sample.ThreadID,
                timestamp,
                memoryBefore,
                memoryBefore,
                0,
                0);
        }

        for (var i = frames.Count - 1; i >= 0; i--)
        {
            Publish(
                TraceEventType.MethodExit,
                frames[i],
                sample.ThreadID,
                end,
                memoryBefore,
                memoryAfter,
                memoryAfter - memoryBefore,
                allocatedBytes);
        }
    }

    private static bool IsApplicationFrame(string method)
    {
        if (string.IsNullOrWhiteSpace(method) || method.StartsWith("[", StringComparison.Ordinal)) return false;
        var value = method.TrimStart();
        return !value.StartsWith("System.", StringComparison.Ordinal)
            && !value.StartsWith("Microsoft.", StringComparison.Ordinal)
            && !value.StartsWith("Interop", StringComparison.Ordinal)
            && !value.StartsWith("NativeMethods", StringComparison.Ordinal)
            && !value.StartsWith("SafeNativeMethods", StringComparison.Ordinal)
            && !value.StartsWith("PInvoke", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("mscorlib!", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("System.Private.CoreLib!", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("coreclr!", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("clr!", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("ntdll!", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("kernel32!", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("KernelBase!", StringComparison.OrdinalIgnoreCase)
            && value.IndexOf("GetQueuedCompletionStatus", StringComparison.OrdinalIgnoreCase) < 0
            && value.IndexOf("IL_STUB_", StringComparison.OrdinalIgnoreCase) < 0
            && value.IndexOf("P/Invoke", StringComparison.OrdinalIgnoreCase) < 0
            && value.IndexOf("EventPipe", StringComparison.OrdinalIgnoreCase) < 0
            && value.IndexOf("SampleProfiler", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static long FindMemory(IReadOnlyList<MemorySnapshot> snapshots, double timeMs)
    {
        if (snapshots.Count == 0) return 0;
        var closest = snapshots[0];
        for (var i = 1; i < snapshots.Count && snapshots[i].TimeMs <= timeMs; i++)
        {
            closest = snapshots[i];
        }

        return closest.PrivateBytes;
    }

    private void Publish(
        TraceEventType type,
        FrameInfo frame,
        int threadId,
        DateTime timestamp,
        long memoryBefore,
        long memoryAfter,
        long memoryDelta,
        long allocatedBytes)
    {
        var fullName = frame.FullName;
        var split = fullName.LastIndexOf('.');
        var traceEvent = new RuntimeAnalyzer.Models.TraceEvent
        {
            EventType = type,
            MethodId = fullName,
            ClassName = split > 0 ? fullName.Substring(0, split) : "Managed",
            MethodName = split > 0 ? fullName.Substring(split + 1) : fullName,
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

    public async Task StopAsync()
    {
        linkedCts?.Cancel();
        // EventPipe Stop may wait for CLR rundown. Never execute it on Visual Studio's UI thread.
        await Task.Run(StopActiveSession);
        try
        {
            if (processingTask != null) await processingTask;
        }
        catch (OperationCanceledException) { }
        finally
        {
            processingTask = null;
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
        catch (ServerNotAvailableException) { }
        catch (EndOfStreamException) { }
        finally
        {
            Interlocked.Exchange(ref sessionStopInProgress, 0);
        }
    }

    private InvalidOperationException CreateAttachException(Exception inner) => new(
        $"Could not collect CLR data from PID {targetProcessId}. The target must be .NET Core 3.0 or newer and diagnostics must be enabled.",
        inner);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        linkedCts?.Cancel();
        StopActiveSession();
        activeSession?.Dispose();
        linkedCts?.Dispose();
    }
}
