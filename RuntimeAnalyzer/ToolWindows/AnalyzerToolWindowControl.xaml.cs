using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.VisualStudio.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RuntimeAnalyzer.Models;
using RuntimeAnalyzer.Services;
using RuntimeAnalyzer.ViewModels;

namespace RuntimeAnalyzer.ToolWindows;

public partial class AnalyzerToolWindowControl : UserControl, IDisposable
{
    private readonly VisualizationService visualization = new();
    private readonly DispatcherTimer refreshTimer;
    private bool combinedReady;
    private bool analyzerReady;
    private bool memoryReady;
    private bool dirty;

    public AnalyzerToolWindowControl()
    {
        InitializeComponent();

        var userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RuntimeAnalyzer",
            "WebView2");

        CombinedWebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = userDataFolder
        };
        AnalyzerWebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = userDataFolder
        };
        MemoryWebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = userDataFolder
        };

        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        refreshTimer.Tick += RefreshTimerOnTick;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private WindowDataViewModel? ViewModel => DataContext as WindowDataViewModel;

    [SuppressMessage("Usage", "VSTHRD100:Avoid async void methods", Justification = "WPF event handler")]
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        refreshTimer.Start();
        try
        {
            Directory.CreateDirectory(AnalyzerWebView.CreationProperties.UserDataFolder);
            var folder = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "Visualization");

            await CombinedWebView.EnsureCoreWebView2Async();
            CombinedWebView.CoreWebView2.SetVirtualHostNameToFolderMapping("runtimeanalyzer.local", folder, CoreWebView2HostResourceAccessKind.DenyCors);
            CombinedWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            CombinedWebView.Source = new Uri("https://runtimeanalyzer.local/combined.html");
            combinedReady = true;

            await AnalyzerWebView.EnsureCoreWebView2Async();
            AnalyzerWebView.CoreWebView2.SetVirtualHostNameToFolderMapping("runtimeanalyzer.local", folder, CoreWebView2HostResourceAccessKind.DenyCors);
            AnalyzerWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            AnalyzerWebView.Source = new Uri("https://runtimeanalyzer.local/index.html");
            analyzerReady = true;

            await MemoryWebView.EnsureCoreWebView2Async();
            MemoryWebView.CoreWebView2.SetVirtualHostNameToFolderMapping("runtimeanalyzer.local", folder, CoreWebView2HostResourceAccessKind.DenyCors);
            MemoryWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            MemoryWebView.Source = new Uri("https://runtimeanalyzer.local/memory.html");
            memoryReady = true;
            dirty = true;
        }
        catch (Exception ex)
        {
            if (ViewModel != null)
            {
                MessageBox.Show($"WebView2 initialization failed: {ex.Message}", "Runtime Analyzer", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is WindowDataViewModel oldVm)
        {
            oldVm.VisualizationInvalidated -= OnVisualizationInvalidated;
        }

        if (e.NewValue is WindowDataViewModel newVm)
        {
            newVm.VisualizationInvalidated += OnVisualizationInvalidated;
        }
    }

    private void OnVisualizationInvalidated(object? sender, EventArgs e) => dirty = true;

    private void RefreshTimerOnTick(object? sender, EventArgs e)
    {
        if ((!combinedReady && !analyzerReady && !memoryReady) || !dirty || ViewModel == null) return;
        dirty = false;

        var message = visualization.CreateMessage(ViewModel.RootMethods);

        if (combinedReady && CombinedWebView.CoreWebView2 != null)
        {
            CombinedWebView.CoreWebView2.PostWebMessageAsJson(message);
        }

        if (analyzerReady && AnalyzerWebView.CoreWebView2 != null)
        {
            AnalyzerWebView.CoreWebView2.PostWebMessageAsJson(message);
        }

        if (memoryReady && MemoryWebView.CoreWebView2 != null)
        {
            MemoryWebView.CoreWebView2.PostWebMessageAsJson(message);
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var root = document.RootElement;
            if (root.GetProperty("type").GetString() == "methodSelected"
                && Guid.TryParse(root.GetProperty("payload").GetProperty("methodId").GetString(), out var id)
                && ViewModel != null)
            {
                ViewModel.SelectedMethod = ViewModel.Find(id);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Runtime Analyzer message error: " + ex);
        }
    }

    private void TreeView_OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (ViewModel != null) ViewModel.SelectedMethod = e.NewValue as MethodCallNode;
    }

    private void SourceButton_OnClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var method = ViewModel?.SelectedMethod;
        if (method?.HasSourceLocation != true || !File.Exists(method.FileName)) return;

        VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, method.FileName);
        if (method.LineNumber is > 0)
        {
            var dte = ServiceProvider.GlobalProvider.GetService(typeof(EnvDTE.DTE)) as EnvDTE.DTE;
            (dte?.ActiveDocument?.Selection as EnvDTE.TextSelection)?.GotoLine(method.LineNumber.Value, true);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => refreshTimer.Stop();

    public void Dispose()
    {
        refreshTimer.Stop();
        refreshTimer.Tick -= RefreshTimerOnTick;

        if (ViewModel != null)
        {
            ViewModel.VisualizationInvalidated -= OnVisualizationInvalidated;
        }

        if (CombinedWebView.CoreWebView2 != null)
        {
            CombinedWebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
        }

        if (AnalyzerWebView.CoreWebView2 != null)
        {
            AnalyzerWebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
        }

        if (MemoryWebView.CoreWebView2 != null)
        {
            MemoryWebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
        }

        CombinedWebView.Dispose();
        AnalyzerWebView.Dispose();
        MemoryWebView.Dispose();
    }
}
