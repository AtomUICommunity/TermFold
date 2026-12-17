using Avalonia;
using Avalonia.Markup.Xaml;
using AtomUI;
namespace TermFold.Desktop;
public sealed partial class App : Application
{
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
        TextFieldFocus.Attach();
        base.OnFrameworkInitializationCompleted();
    }
}
