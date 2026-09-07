using System;
using System.ComponentModel.Design;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using RuntimeAnalyzer.ToolWindows;

namespace RuntimeAnalyzer.Commands;

internal sealed class OpenAnalyzerCommand
{
    private static readonly Guid CommandSet = new("60229867-8DD6-4862-B0B8-7C664B60D18A");
    private const int CommandId = 0x0100;
    private readonly AsyncPackage package;
    private OpenAnalyzerCommand(AsyncPackage package, OleMenuCommandService commands)
    {
        this.package = package;
        var menuCommandId = new CommandID(CommandSet, CommandId);
        var menuItem = new OleMenuCommand((_, _) => _ = package.JoinableTaskFactory.RunAsync(ShowAsync), menuCommandId);
        commands.AddCommand(menuItem);
    }
    public static async Task InitializeAsync(AsyncPackage package)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
        if (await package.GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands) _ = new OpenAnalyzerCommand(package, commands);
    }
    private async Task ShowAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
        var window = await package.ShowToolWindowAsync(typeof(AnalyzerToolWindow), 0, true, package.DisposalToken);
        if (window?.Frame == null) throw new InvalidOperationException("The Runtime Analyzer tool window could not be created.");
    }
}
