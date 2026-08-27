using System;
using System.Collections.ObjectModel;
using RuntimeAnalyzer.ViewModels;
namespace RuntimeAnalyzer.Models;
public sealed class MethodCallNode : ViewModelBase
{
    private string methodName = "", className = ""; private string? fileName; private int? lineNumber; private int threadId; private DateTime startTime; private DateTime? endTime; private double durationMs, selfDurationMs; private long memoryBefore, memoryAfter, memoryDelta, allocatedBytes;
    public Guid Id { get; } = Guid.NewGuid(); public string MethodName { get => methodName; set => Set(ref methodName, value); } public string ClassName { get => className; set => Set(ref className, value); }
    public string? FileName { get => fileName; set => Set(ref fileName, value); } public int? LineNumber { get => lineNumber; set => Set(ref lineNumber, value); } public int ThreadId { get => threadId; set => Set(ref threadId, value); }
    public DateTime StartTime { get => startTime; set => Set(ref startTime, value); } public DateTime? EndTime { get => endTime; set => Set(ref endTime, value); } public double DurationMs { get => durationMs; set => Set(ref durationMs, value); }
    public double SelfDurationMs { get => selfDurationMs; set => Set(ref selfDurationMs, value); } public long MemoryBefore { get => memoryBefore; set => Set(ref memoryBefore, value); } public long MemoryAfter { get => memoryAfter; set => Set(ref memoryAfter, value); } public long MemoryDelta { get => memoryDelta; set => Set(ref memoryDelta, value); } public long AllocatedBytes { get => allocatedBytes; set => Set(ref allocatedBytes, value); }
    public string SourceLocation => string.IsNullOrWhiteSpace(FileName) ? "Source location unavailable" : LineNumber is > 0 ? $"{FileName}:{LineNumber}" : FileName!;
    public bool HasSourceLocation => !string.IsNullOrWhiteSpace(FileName);
    public MethodCallNode? Parent { get; set; } public ObservableCollection<MethodCallNode> Children { get; } = new(); public string DisplayName => $"{ClassName}.{MethodName}  {DurationMs:N1} ms"; public void NotifyDisplayChanged() => Raise(nameof(DisplayName));
}
