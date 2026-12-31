using Avalonia;
using Avalonia.Markup.Xaml;
using AtomUI;
using TermFold.Data;
namespace TermFold.Desktop;
public sealed partial class App : Application
{
    private readonly List<MainWindow> _windows = new();
    public IReadOnlyList<MainWindow> Windows => _windows;
    public MainWindow? PrimaryWindow => _windows.FirstOrDefault(w => w.IsPrimaryWindow);

    private readonly ApplicationShutdown _shutdown = new();

    internal async Task QuitAllAsync(Sessions.SessionClient client, Func<Task<string?>> stopHost, Action<string> failed)
    {
        await _shutdown.RunAsync(client, stopHost, () => PrimaryWindow?.Quit(), failed);
    }

    internal void RegisterWindow(MainWindow window)
    {
        if (!_windows.Contains(window)) _windows.Add(window);
    }

    internal void UnregisterWindow(MainWindow window)
    {
        if (!_windows.Remove(window)) return;
        if (!window.IsPrimaryWindow)
            PrimaryWindow?.AdoptWorkspacesFromSecondary(window);
    }

    /// <summary>
    /// Opens a secondary window sharing the primary's store and SessionClient. When
    /// <paramref name="workspaceId"/> is given that workspace is detached from the owner and transferred.
    /// </summary>
    internal MainWindow? OpenSecondaryWindow(MainWindow owner, string? projectId = null, string? workspaceId = null)
    {
        if (_shutdown.Pending)
        {
            return null;
        }
        var primary = owner.IsPrimaryWindow ? owner : (owner.PrimaryOwner ?? PrimaryWindow ?? owner);
        WorkspacePaneState? transferred = null;
        if (!string.IsNullOrWhiteSpace(workspaceId))
        {
            transferred = owner.PrepareWorkspaceForTransfer(workspaceId);
            if (transferred is null) return null;
        }
        var secondary = new MainWindow(primary, projectId ?? transferred?.ProjectId, workspaceId ?? transferred?.Id, transferred);
        RegisterWindow(secondary);
        if (transferred is not null) owner.CompleteWorkspaceTransfer(transferred, secondary);
        secondary.Show();
        return secondary;
    }

    public override void Initialize() { AvaloniaXamlLoader.Load(this); Localization.Strings.ApplyResources(this); }
    public override void RegisterServices() { base.RegisterServices(); ApplicationStartup.Attach(this); }
    public override void OnFrameworkInitializationCompleted()
    {
        // An exception escaping an async event handler used to kill the process with no trace at all -
        // the reported symptom was "clicking the workspace closes the app". Log it and keep the UI alive.
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Serilog.Log.Error(e.Exception, "Unhandled UI exception");
            e.Handled = true;
        };
        base.OnFrameworkInitializationCompleted();
    }
}
