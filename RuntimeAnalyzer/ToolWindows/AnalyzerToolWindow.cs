using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using RuntimeAnalyzer.Services;
using RuntimeAnalyzer.ViewModels;
namespace RuntimeAnalyzer.ToolWindows;
[Guid("D82517EF-A4E3-48F3-A9EE-EAF347D1D44B")]
public sealed class AnalyzerToolWindow : ToolWindowPane
{
    private readonly WindowDataViewModel viewModel;
    public AnalyzerToolWindow() : base(null)
    {
        Caption = "Runtime Analyzer";
        viewModel = new WindowDataViewModel(
            new EventPipeRuntimeTraceProvider(new VisualStudioDebugProcessService()),
            new TraceProcessor());
        Content = new AnalyzerToolWindowControl { DataContext = viewModel };
    }
    protected override void Dispose(bool disposing) { if (disposing) { (Content as AnalyzerToolWindowControl)?.Dispose(); viewModel.Dispose(); } base.Dispose(disposing); }
}
