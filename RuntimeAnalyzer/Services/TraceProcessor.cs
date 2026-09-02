using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using RuntimeAnalyzer.Models;

namespace RuntimeAnalyzer.Services;

public sealed class TraceProcessor
{
    private readonly Channel<TraceEvent> channel = Channel.CreateUnbounded<TraceEvent>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly CallTreeBuilder builder = new();

    public event EventHandler<MethodCallNode>? NodeEntered;
    public event EventHandler<MethodCallNode>? NodeCompleted;

    public bool TryWrite(TraceEvent traceEvent) => channel.Writer.TryWrite(traceEvent);

    // The provider callback only enqueues. This consumer reconstructs stacks away from the VS UI thread.
    public async Task RunAsync(CancellationToken token)
    {
        while (await channel.Reader.WaitToReadAsync(token))
        {
            while (channel.Reader.TryRead(out var evt))
            {
                var node = builder.Process(evt);
                if (node == null) continue;

                if (evt.EventType == TraceEventType.MethodEnter)
                    NodeEntered?.Invoke(this, node);
                else
                    NodeCompleted?.Invoke(this, node);
            }
        }
    }

    public void Clear()
    {
        while (channel.Reader.TryRead(out _))
        {
        }

        builder.Clear();
    }
}
