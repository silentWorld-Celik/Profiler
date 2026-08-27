using System;
namespace RuntimeAnalyzer.Models;
public enum TraceEventType { MethodEnter, MethodExit }
public sealed class TraceEvent
{
    public TraceEventType EventType { get; set; } public string MethodId { get; set; } = ""; public string MethodName { get; set; } = ""; public string ClassName { get; set; } = "";
    public int ThreadId { get; set; } public DateTime Timestamp { get; set; } public string? FileName { get; set; } public int? LineNumber { get; set; }
    public long MemoryBefore { get; set; } public long MemoryAfter { get; set; } public long MemoryDelta { get; set; }
    public long AllocatedBytes { get; set; }
}
