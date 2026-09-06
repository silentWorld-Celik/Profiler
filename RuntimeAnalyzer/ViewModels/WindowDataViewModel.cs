using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using RuntimeAnalyzer.Events;
using RuntimeAnalyzer.Models;
using RuntimeAnalyzer.Services;

namespace RuntimeAnalyzer.ViewModels;

public sealed class WindowDataViewModel : ViewModelBase, IDisposable
{
    private const int MaximumVisibleRootSamples = 200;

    private readonly IRuntimeTraceProvider provider;
    private readonly TraceProcessor processor;
    private readonly Dictionary<string, MethodStatistics> statistics = new();

    private CancellationTokenSource? cts;
    private Task? consumerTask;
    private MethodCallNode? selectedMethod;
    private bool isMonitoring;
    private string statusText = "Ready";

    public ObservableCollection<MethodCallNode> RootMethods { get; } = new();
    public ObservableCollection<MethodStatistics> MethodStatistics { get; } = new();

    public MethodCallNode? SelectedMethod
    {
        get => selectedMethod;
        set => Set(ref selectedMethod, value);
    }

    public bool IsMonitoring
    {
        get => isMonitoring;
        private set
        {
            if (Set(ref isMonitoring, value))
            {
                RefreshCommands();
            }
        }
    }

    public string StatusText
    {
        get => statusText;
        private set => Set(ref statusText, value);
    }

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ClearCommand { get; }

    public event EventHandler? VisualizationInvalidated;

    public WindowDataViewModel(IRuntimeTraceProvider provider, TraceProcessor processor)
    {
        this.provider = provider;
        this.processor = processor;

        StartCommand = new RelayCommand(StartAsync, () => !IsMonitoring);
        StopCommand = new RelayCommand(StopAsync, () => IsMonitoring);
        ClearCommand = new RelayCommand(ClearAsync);

        provider.TraceReceived += OnTraceReceived;
        processor.NodeEntered += OnNodeEntered;
        processor.NodeCompleted += OnNodeCompleted;
    }

    private async Task StartAsync()
    {
        if (IsMonitoring) return;

        cts = new CancellationTokenSource();
        IsMonitoring = true;
        StatusText = "Attaching to the active .NET debug process...";
        consumerTask = Task.Run(() => processor.RunAsync(cts.Token));

        try
        {
            await provider.StartAsync(cts.Token);
            StatusText = provider.Description;
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            await StopAsync();
        }
    }

    private async Task StopAsync()
    {
        if (!IsMonitoring)
        {
            StatusText = "Already stopped";
            return;
        }

        try
        {
            await provider.StopAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = "Provider stop failed: " + ex.Message;
        }

        cts?.Cancel();

        if (consumerTask != null)
        {
            try
            {
                await consumerTask;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                StatusText = "Trace processing failed: " + ex.Message;
            }
        }

        cts?.Dispose();
        cts = null;
        consumerTask = null;
        IsMonitoring = false;
        StatusText = "Stopped";
    }

    private async Task ClearAsync()
    {
        if (IsMonitoring) await StopAsync();

        processor.Clear();
        RootMethods.Clear();
        MethodStatistics.Clear();
        statistics.Clear();
        SelectedMethod = null;
        StatusText = "Cleared";
        VisualizationInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private void OnTraceReceived(object? sender, MethodTraceEventArgs e)
    {
        if (!processor.TryWrite(e.TraceEvent))
        {
            SetStatusOnUi("Trace buffer queue full");
        }
    }

    private void OnNodeEntered(object? sender, MethodCallNode node) => Dispatch(() =>
    {
        if (node.Parent == null)
        {
            RootMethods.Add(node);
            while (RootMethods.Count > MaximumVisibleRootSamples)
            {
                RootMethods.RemoveAt(0);
            }
        }
        else
        {
            node.Parent.Children.Add(node);
        }

        VisualizationInvalidated?.Invoke(this, EventArgs.Empty);
    });

    private void OnNodeCompleted(object? sender, MethodCallNode node) => Dispatch(() =>
    {
        node.NotifyDisplayChanged();
        var key = $"{node.ClassName}.{node.MethodName}";

        if (!statistics.TryGetValue(key, out var stat))
        {
            stat = new MethodStatistics { Method = key };
            statistics[key] = stat;
            MethodStatistics.Add(stat);
        }

        stat.CallCount++;
        stat.TotalDurationMs += node.DurationMs;
        stat.SelfDurationMs += node.SelfDurationMs;
        stat.AllocatedBytes += node.AllocatedBytes;

        VisualizationInvalidated?.Invoke(this, EventArgs.Empty);
    });

    private void SetStatusOnUi(string value) => Dispatch(() => StatusText = value);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD001:Avoid legacy thread switching APIs", Justification = "WPF UI dispatcher dispatching")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD110:Observe awaitable result", Justification = "Fire-and-forget UI update")]
    private static void Dispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    public MethodCallNode? Find(Guid id) => Flatten(RootMethods).FirstOrDefault(n => n.Id == id);

    private static IEnumerable<MethodCallNode> Flatten(IEnumerable<MethodCallNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var child in Flatten(n.Children))
            {
                yield return child;
            }
        }
    }

    private void RefreshCommands()
    {
        (StartCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (StopCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        provider.TraceReceived -= OnTraceReceived;
        processor.NodeEntered -= OnNodeEntered;
        processor.NodeCompleted -= OnNodeCompleted;

        cts?.Cancel();
        provider.Dispose();
        cts?.Dispose();
    }
}
