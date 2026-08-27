using System.Collections.Generic;
namespace RuntimeAnalyzer.Models;
public sealed class ThreadTraceState { public Stack<MethodCallNode> CallStack { get; } = new(); }
