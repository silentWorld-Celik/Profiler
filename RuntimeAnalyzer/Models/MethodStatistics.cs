using RuntimeAnalyzer.ViewModels;
namespace RuntimeAnalyzer.Models;
public sealed class MethodStatistics : ViewModelBase
{
    private int callCount; private double totalDurationMs, selfDurationMs; private long allocatedBytes;
    public string Method { get; set; } = ""; public int CallCount { get => callCount; set { if (Set(ref callCount, value)) Raise(nameof(AverageDurationMs)); } } public double TotalDurationMs { get => totalDurationMs; set { if (Set(ref totalDurationMs, value)) Raise(nameof(AverageDurationMs)); } }
    public double AverageDurationMs => CallCount == 0 ? 0 : TotalDurationMs / CallCount; public double SelfDurationMs { get => selfDurationMs; set => Set(ref selfDurationMs, value); } public long AllocatedBytes { get => allocatedBytes; set => Set(ref allocatedBytes, value); }
}
