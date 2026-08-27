# Runtime Analyzer

A single-project classic VSSDK extension for Visual Studio 2022. It demonstrates an event publisher, `Channel<TraceEvent>` producer/consumer pipeline, per-thread call-stack reconstruction, WPF MVVM UI, statistics, and a batched WebView2/D3 flame chart.

## Run

1. Open `RuntimeAnalyzer.sln` in Visual Studio with the **Visual Studio extension development** workload installed.
2. Build the solution.
3. Press F5 to launch the Experimental Instance.
4. Choose **Tools > Runtime Analyzer**, then press **Start** or **Demo**.

The bundled provider uses EventPipe stack sampling. Statistics count samples, not exact method invocations, and durations are observed sampling intervals rather than instrumented wall-clock timings. Memory before/after/delta values are target-process private bytes sampled alongside the trace. Allocated bytes come from CLR allocation ticks and may be reported in batches.
