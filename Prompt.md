# Task: Build a Minimal Visual Studio Profiler VSIX

Create a **minimal Visual Studio extension (VSIX)** using the **Microsoft Legacy VSIX Project** architecture.

The extension is a lightweight profiler that detects the currently active/debugged Visual Studio process and profiles method execution. The architecture must stay simple and avoid unnecessary abstractions, frameworks, or dependencies.

## Core Architecture

Use these main components:

```text
Visual Studio
    │
    ├── VSIX Extension
    │     ├── Commands / Debug integration
    │     ├── Process detection
    │     ├── Source navigation
    │     └── WPF UserControl
    │
    ├── Native sampler.cpp
    │     └── Process/runtime profiling
    │
    └── WebView2
          └── D3.js flame chart
```

Do NOT turn this into a large multi-project enterprise architecture.

Prefer a small number of files/classes with clear responsibilities.

---

# 1. Visual Studio Extension

Use the **Microsoft Legacy VSIX Project**.

The extension should contain a WPF `UserControl` that acts as the main profiler window.

The user should be able to:

1. Start profiling.
2. Stop profiling.
3. See the captured method calls.
4. See a flame chart.
5. Double-click a flame-chart method.
6. Visual Studio navigates directly to the source file and line where that method call occurred.

Use Visual Studio's existing APIs wherever possible instead of implementing custom editor functionality.

---

# 2. Process Detection

The profiler must automatically detect the relevant currently running/debugged process.

Do not hardcode a PID.

The extension should:

* Detect the active Visual Studio debug session.
* Determine the process/processes associated with the current debugging session.
* Select the appropriate target process.
* Pass the PID to `sampler.cpp`.
* Support both **x86 and x64 automatically**.

Architecture/bitness must be detected at runtime.

Do not require the user to manually select x86/x64.

If the target process architecture requires a different native sampler binary, automatically select the correct one.

Expected structure can be approximately:

```text
Sampler/
    x86/
        sampler.dll / sampler.exe
    x64/
        sampler.dll / sampler.exe
```

But choose the simplest technically correct implementation.

---

# 3. Native sampler.cpp

`sampler.cpp` is the native profiling component.

It should be responsible for collecting runtime information from the target process.

The sampler should capture method-level information including:

```text
Process ID
Thread ID
Method name
File name
Line number
Start time
End time
Duration
Memory usage
Call depth
Parent method / call relationship
```

The resulting data should allow construction of a hierarchical call tree.

Example:

```text
Main()
 ├── LoadData()
 │    ├── QueryDatabase()
 │    └── Deserialize()
 └── Render()
      └── DrawObjects()
```

Each node should contain enough information to reconstruct the flame chart.

---

# 4. Runtime Profiling

Determine the simplest reliable mechanism for obtaining method execution information.

The implementation must clearly distinguish between:

* sampling
* instrumentation
* runtime tracing

Do not pretend that native OS sampling automatically provides exact method start/end timestamps.

If exact:

```text
start
end
duration
method
file
line
```

information requires instrumentation, CLR/runtime APIs, ETW/EventPipe, debugger APIs, or another mechanism, use the most appropriate minimal solution.

The implementation should prioritize **correctness over pretending to provide unsupported data**.

If the target is a .NET application, use the appropriate .NET runtime profiling/tracing mechanism.

If native C++ processes are also intended to be supported, clearly separate that implementation from the .NET implementation rather than mixing incompatible approaches.

---

# 5. Memory Measurement

For each method call/node, collect memory information where technically possible.

At minimum support:

```text
Memory before
Memory after
Memory difference
```

Expose it as:

```text
memoryBefore
memoryAfter
memoryDelta
```

Be explicit about what "memory" represents.

For example, distinguish between:

* process working set
* private bytes
* managed heap allocation
* allocated bytes

Do not label one measurement as another.

If per-method memory cannot be measured accurately using the chosen profiling mechanism, document the limitation and use the closest technically correct metric.

---

# 6. Data Model

Keep the data model extremely simple.

A method call should conceptually contain:

```csharp
class MethodCall
{
    public string MethodName { get; set; }
    public string FileName { get; set; }
    public int LineNumber { get; set; }

    public long StartTime { get; set; }
    public long EndTime { get; set; }
    public long Duration { get; set; }

    public long MemoryBefore { get; set; }
    public long MemoryAfter { get; set; }
    public long MemoryDelta { get; set; }

    public int ThreadId { get; set; }
    public int Depth { get; set; }

    public List<MethodCall> Children { get; set; }
}
```

Modify this model if the actual profiling mechanism requires a different representation.

Do not introduce unnecessary DTO/entity/repository/service layers.

---

# 7. Communication Between VSIX and sampler.cpp

Choose the simplest reliable IPC mechanism.

Possible options:

* named pipes
* shared memory
* stdin/stdout
* local socket

Prefer **named pipes** if the sampler is a separate native process.

The communication protocol should be simple.

JSON is acceptable for control/data transfer unless performance makes it inappropriate.

Example:

```json
{
    "processId": 12345,
    "architecture": "x64",
    "calls": [
        {
            "methodName": "LoadData",
            "fileName": "GameService.cs",
            "lineNumber": 42,
            "startTime": 1000,
            "endTime": 1200,
            "duration": 200,
            "memoryBefore": 100000,
            "memoryAfter": 120000,
            "memoryDelta": 20000,
            "threadId": 4,
            "depth": 1
        }
    ]
}
```

Optimize the protocol later only if necessary.

---

# 8. WebView2 + D3.js

The WPF `UserControl` should host **WebView2**.

Use WebView2 only for visualization.

Use **D3.js** to create a flame chart.

The flame chart should visually represent:

```text
time → 
────────────────────────────────────

Main
████████████████████████████████████

    LoadData
    ███████████████

        QueryDatabase
        ███████

        Deserialize
        █████

    Render
    ███████████
```

Each rectangle represents a method call.

The rectangle should contain:

```text
MethodName
Duration
```

On hover, display useful metadata:

```text
Method
File
Line
Duration
Memory Delta
Thread
```

---

# 9. Double Click → Visual Studio Source

This is an important feature.

When the user double-clicks a flame-chart rectangle:

```text
D3.js
   ↓
WebView2
   ↓
WPF UserControl
   ↓
VSIX
   ↓
Visual Studio editor
```

The extension should open:

```text
FileName
```

and navigate to:

```text
LineNumber
```

Use Visual Studio's existing document/editor APIs.

Do not open an external editor.

The final behavior should feel like:

```text
double-click method
        ↓
Visual Studio source file opens
        ↓
cursor goes to exact line
```

---

# 10. UI

Keep the UI minimalist.

Something approximately like:

```text
┌─────────────────────────────────────────────┐
│ Profiler     [Start] [Stop] [Clear]         │
├─────────────────────────────────────────────┤
│                                             │
│                                             │
│              FLAME CHART                    │
│                                             │
│                                             │
├─────────────────────────────────────────────┤
│ Selected Method                             │
│                                             │
│ Method: QueryDatabase                       │
│ File: DatabaseService.cs                    │
│ Line: 142                                   │
│ Duration: 32ms                              │
│ Memory: +12 KB                              │
└─────────────────────────────────────────────┘
```

Do not build a complicated dashboard.

---

# 11. Important Constraints

Follow these rules:

* Keep the implementation minimal.
* Do not introduce unnecessary design patterns.
* Do not create unnecessary projects.
* Do not create unnecessary interfaces.
* Do not use dependency injection unless actually needed.
* Do not use a database.
* Do not add a web server.
* Do not add ASP.NET.
* Do not add Electron.
* Do not replace WebView2.
* Do not replace D3.js.
* Do not create a custom JavaScript framework.
* Do not implement a custom Visual Studio editor.
* Reuse Visual Studio APIs.
* Reuse Windows/.NET profiling APIs where possible.
* Automatically detect x86/x64.
* Avoid hardcoded PIDs.
* Avoid hardcoded paths.
* Handle process exit gracefully.
* Handle debugging session ending gracefully.
* Stop profiling cleanly.
* Do not freeze the Visual Studio UI thread.

---

# 12. Threading

The Visual Studio UI must remain responsive.

Never perform profiling, IPC, process enumeration, or large result processing synchronously on the UI thread.

Use background tasks/threads where necessary.

Only UI operations should return to the UI thread.

---

# 13. Error Handling

Handle at least:

```text
No debugging session
No target process
Target process exits
Unsupported architecture
Sampler fails to start
Sampler crashes
IPC connection lost
Invalid source file
Invalid source line
WebView2 initialization failure
Malformed profiler data
```

Errors should be shown simply to the user.

Do not build an elaborate logging framework.

A basic log file/debug output is sufficient.

---

# 14. Project Structure

Prefer something close to:

```text
ProfilerExtension/
│
├── ProfilerExtension.vsixmanifest
├── Package.cs
├── Commands/
│   └── StartProfilerCommand.cs
│
├── UI/
│   ├── ProfilerWindow.xaml
│   └── ProfilerWindow.xaml.cs
│
├── Profiler/
│   ├── ProfilerManager.cs
│   ├── ProcessDetector.cs
│   └── MethodCall.cs
│
├── Native/
│   ├── x86/
│   │   └── sampler.exe
│   └── x64/
│       └── sampler.exe
│
└── Web/
    ├── index.html
    ├── profiler.js
    └── d3.js
```

Modify this if Visual Studio's VSIX architecture requires something different.

The goal is conceptual simplicity, not blindly following this exact structure.

---

# 15. Build Requirements

The solution must build as a Visual Studio extension.

The native sampler must build for:

```text
x86
x64
```

The extension must automatically determine which sampler to launch.

The VSIX package must contain the required native binaries and WebView2/D3 resources.

Avoid requiring the user to manually copy DLLs or executables.

---

# 16. Development Order

Implement in this order:

### Phase 1

Create the minimal VSIX and WPF UserControl.

### Phase 2

Implement process detection.

### Phase 3

Implement `sampler.cpp`.

First prove that the sampler can:

```text
find process
attach/connect
collect data
return data
```

### Phase 4

Implement communication between C# and native sampler.

### Phase 5

Create the method-call data model.

### Phase 6

Integrate WebView2.

### Phase 7

Create the D3.js flame chart.

### Phase 8

Implement flame-chart double-click → Visual Studio source navigation.

### Phase 9

Add x86/x64 automatic selection.

### Phase 10

Handle errors and cleanup.

Do not implement all features simultaneously.

At every phase, keep the project buildable.

---

# 17. Critical Technical Requirement

Before writing the implementation, analyze whether the requested information is actually obtainable with the proposed profiling technique.

In particular, verify:

```text
exact method start time
exact method end time
method name
source file
source line
per-method memory
call hierarchy
```

Do not make unsupported assumptions.

If a requested metric requires a different API/mechanism, explain that briefly and choose the simplest technically correct alternative.

---

# 18. Questions Before Implementation

Before generating code, ask ONLY questions that materially affect the architecture.

Do not ask questions whose answers can reasonably be inferred.

The most important question is:

**What target applications should be profiled?**

Choose one:

1. .NET managed applications only
2. Native C++ applications only
3. Both .NET and native C++

If both are required, explain that they may require different profiling mechanisms and propose the smallest architecture that supports both.

Also ask which Visual Studio version(s) must be supported if this affects the Legacy VSIX API/runtime.

After the necessary questions are answered, implement the project incrementally rather than generating thousands of lines of code at once.
