using System;
using RuntimeAnalyzer.Models;
namespace RuntimeAnalyzer.Events;
public sealed class MethodTraceEventArgs : EventArgs { public MethodTraceEventArgs(TraceEvent traceEvent) => TraceEvent = traceEvent; public TraceEvent TraceEvent { get; } }
