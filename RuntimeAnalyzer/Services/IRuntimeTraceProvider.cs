using System;
using System.Threading;
using System.Threading.Tasks;
using RuntimeAnalyzer.Events;
namespace RuntimeAnalyzer.Services;
public interface IRuntimeTraceProvider : IDisposable
{
    event EventHandler<MethodTraceEventArgs>? TraceReceived;
    string Description { get; }
    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync();
}
