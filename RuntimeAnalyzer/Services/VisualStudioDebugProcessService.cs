using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace RuntimeAnalyzer.Services;

/// <summary>Finds the first process owned by Visual Studio's active debugging session.</summary>
public sealed class VisualStudioDebugProcessService
{
    public async Task<int> GetDebuggedProcessIdAsync(CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var dte = ServiceProvider.GlobalProvider.GetService(typeof(SDTE)) as DTE;
        var process = dte?.Debugger?.DebuggedProcesses?.Cast<EnvDTE.Process>().FirstOrDefault();
        if (process == null || process.ProcessID <= 0)
            throw new InvalidOperationException("No active debugged process was found. Start debugging a .NET application first.");
        return process.ProcessID;
    }
}
