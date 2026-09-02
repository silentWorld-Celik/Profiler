using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RuntimeAnalyzer.Models;

namespace RuntimeAnalyzer.Services;

public sealed class MethodVisualizationDto
{
    public Guid Id { get; set; }
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = "";
    public int ThreadId { get; set; }
    public double StartMs { get; set; }
    public double DurationMs { get; set; }
    public double SelfDurationMs { get; set; }
    public long MemoryBefore { get; set; }
    public long MemoryAfter { get; set; }
    public long MemoryDelta { get; set; }
    public long AllocatedBytes { get; set; }
    public string? FileName { get; set; }
    public int? LineNumber { get; set; }
    public int Depth { get; set; }
    public List<MethodVisualizationDto> Children { get; set; } = new();
}

public sealed class VisualizationService
{
    private readonly JsonSerializerOptions options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string CreateMessage(IEnumerable<MethodCallNode> roots)
    {
        var list = roots.ToList();
        var origin = list.Count == 0 ? DateTime.UtcNow : list.Min(n => n.StartTime);
        var payload = list.Select(node => Map(node, origin, 0)).ToList();

        return JsonSerializer.Serialize(new { type = "traceUpdate", payload }, options);
    }

    private static MethodVisualizationDto Map(MethodCallNode node, DateTime origin, int depth)
    {
        return new MethodVisualizationDto
        {
            Id = node.Id,
            ParentId = node.Parent?.Id,
            Name = $"{node.ClassName}.{node.MethodName}",
            ThreadId = node.ThreadId,
            StartMs = (node.StartTime - origin).TotalMilliseconds,
            DurationMs = node.DurationMs,
            SelfDurationMs = node.SelfDurationMs,
            MemoryBefore = node.MemoryBefore,
            MemoryAfter = node.MemoryAfter,
            MemoryDelta = node.MemoryDelta,
            AllocatedBytes = node.AllocatedBytes,
            FileName = node.FileName,
            LineNumber = node.LineNumber,
            Depth = depth,
            Children = node.Children.Select(child => Map(child, origin, depth + 1)).ToList()
        };
    }
}
