using System;
using System.Collections.Generic;
using RuntimeAnalyzer.Models;

namespace RuntimeAnalyzer.Services;

public sealed class CallTreeBuilder
{
    private readonly Dictionary<int, ThreadTraceState> threads = new();
    private readonly Dictionary<Guid, double> completedChildDuration = new();

    public MethodCallNode? Process(TraceEvent evt)
    {
        if (!threads.TryGetValue(evt.ThreadId, out var state))
        {
            state = new ThreadTraceState();
            threads[evt.ThreadId] = state;
        }

        if (evt.EventType == TraceEventType.MethodEnter)
        {
            var node = new MethodCallNode
            {
                MethodName = evt.MethodName,
                ClassName = evt.ClassName,
                ThreadId = evt.ThreadId,
                StartTime = evt.Timestamp,
                FileName = evt.FileName,
                LineNumber = evt.LineNumber,
                MemoryBefore = evt.MemoryBefore,
                Parent = state.CallStack.Count == 0 ? null : state.CallStack.Peek()
            };

            state.CallStack.Push(node);
            return node;
        }

        if (state.CallStack.Count == 0) return null;

        // Stack<T> enumerates from the current top, so recursion matches the innermost call.
        MethodCallNode? match = null;
        foreach (var candidate in state.CallStack)
        {
            if (string.Equals($"{candidate.ClassName}.{candidate.MethodName}", evt.MethodId, StringComparison.Ordinal))
            {
                match = candidate;
                break;
            }
        }

        if (match == null) return null;

        while (state.CallStack.Count > 0)
        {
            var node = state.CallStack.Pop();
            Complete(node, evt, node == match);

            if (node == match) return node;
        }

        return null;
    }

    private void Complete(MethodCallNode node, TraceEvent evt, bool matched)
    {
        node.EndTime = evt.Timestamp;
        node.DurationMs = Math.Max(0, (evt.Timestamp - node.StartTime).TotalMilliseconds);
        completedChildDuration.TryGetValue(node.Id, out var childDuration);
        completedChildDuration.Remove(node.Id);
        node.SelfDurationMs = Math.Max(0, node.DurationMs - childDuration);

        if (matched)
        {
            node.MemoryBefore = evt.MemoryBefore;
            node.MemoryAfter = evt.MemoryAfter;
            node.MemoryDelta = evt.MemoryDelta;
            node.AllocatedBytes += evt.AllocatedBytes;
        }

        if (node.Parent != null)
        {
            completedChildDuration.TryGetValue(node.Parent.Id, out var parentChildren);
            completedChildDuration[node.Parent.Id] = parentChildren + node.DurationMs;
        }
    }

    public void Clear()
    {
        threads.Clear();
        completedChildDuration.Clear();
    }
}
