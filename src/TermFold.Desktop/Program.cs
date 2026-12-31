using AtomUI;
using AtomUI.Desktop.Controls;
using AtomUI.DesignLanguages.AntDesign;
using AtomUI.Desktop.Controls.Themes.AntDesign;
using Avalonia;
using Serilog;
using TermFold.Data;
using TermFold.Protocol;
using TermFold.Sessions;

namespace TermFold.Desktop;

internal static class Program
{
    public static readonly string DataDirectory = HostProfile.ResolveDataDirectory();
    /// <summary>Process-lifetime stopwatch used by the boot phase log lines.</summary>
    internal static readonly System.Diagnostics.Stopwatch BootWatch = System.Diagnostics.Stopwatch.StartNew();

    internal static bool VerifyReattach { get; private set; }
    public static bool VerifyMode { get; private set; }
    /// <summary>Set when this process runs as the updater (started from a copy in the update directory).</summary>
    internal static UpdateInstallPlan? UpdatePlan { get; private set; }
    /// <summary>Optional directory path passed on the command line (e.g. from Explorer context menu).</summary>
    internal static string? InitialDirectory { get; private set; }
    /// <summary>Set when --toggle is passed so an already-running instance toggles visibility instead of just showing.</summary>
    internal static bool ToggleRequested { get; private set; }
    /// <summary>Set when --new-window is passed so an already-running instance opens a secondary window.</summary>
    internal static bool NewWindowRequested { get; private set; }
    [STAThread]
    public static void Main(string[] args)
    {
#if TERMFOLD_VERIFY
        VerifyMode = args.Contains("--verify-ui");
        VerifyReattach = VerifyMode && args.Contains("--verify-reattach") &&
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TERMFOLD_DATA"));
#endif
        UpdateRunner.CaptureReadyToken();
        var planIndex = Array.IndexOf(args, "--apply-update");
        if (planIndex >= 0)
        {
            // Updater mode: this process only replaces files and relaunches.
            if (planIndex + 1 >= args.Length) { Console.Error.WriteLine("Missing update plan."); Environment.ExitCode = 1; return; }
            try
            {
                UpdatePlan = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(args[planIndex + 1]),
                    DesktopJsonContext.Instance.UpdateInstallPlan) ?? throw new InvalidDataException("Empty update plan.");
                UpdatePlan.Validate();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                Environment.ExitCode = 1;
                return;
            }
        }
        if (args.Contains("--shutdown-host"))
        {
            try { using var client = new SessionClient(CreateSessionClientOptions()); client.ShutdownAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
            return;
        }
        if (UpdatePlan is null)
        {
            ToggleRequested = args.Contains("--toggle");
            NewWindowRequested = args.Contains("--new-window");
            var folderArg = args.FirstOrDefault(a => !a.StartsWith('-') && Directory.Exists(a));
            if (folderArg is not null) InitialDirectory = Path.GetFullPath(folderArg);
        }
        Directory.CreateDirectory(DataDirectory);
        var logPath = UpdatePlan is { LogPath.Length: > 0 } updatePlan ? updatePlan.LogPath : Path.Combine(DataDirectory, "logs", "desktop-.log");
        Log.Logger = new LoggerConfiguration().WriteTo.File(new RedactingFormatter(), logPath,
            rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7).CreateLogger();
        // Nothing may leave the process without a trace: these land in the same desktop log.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error(e.Exception, "Unobserved task exception"); e.SetObserved(); };

        // Updater mode (--apply-update) is a short-lived helper that runs while the parent exits
        // and while the newly installed desktop starts its 8s health check; it must not claim the
        // desktop SingleInstance mutex or the new build will signal the updater and exit immediately.
        if (UpdatePlan is null && !SingleInstance.TryAcquire())
        {
            // The owning instance was asked to surface itself; this process has nothing left to do.
            Log.Information("Another TermFold instance owns this data directory; asked it to show.");
            Log.CloseAndFlush();
            return;
        }

        try { BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        catch (Exception ex) { Log.Fatal(ex, "Desktop crashed"); throw; }
        finally { if (UpdatePlan is null) SingleInstance.Release(); Log.CloseAndFlush(); }
    }

    public static SessionClientOptions CreateSessionClientOptions()
    {
        var profile = HostProfile.Resolve(DataDirectory, VerifyMode, VerifyReattach);
        return new SessionClientOptions
        {
            PipeName = profile.PipeName, StatePath = profile.StatePath, LogPath = profile.LogPath,
            ReplayEnabled = profile.ReplayEnabled, LogEnabled = profile.LogEnabled, PersistScrollback = profile.PersistScrollback
        };
    }

    private static AppSettings LoadStartupSettings()
    {
        try
        {
            return new TermFoldStore(DataDirectory).LoadSettings();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Settings unavailable while choosing the initial theme and backdrop");
            return new AppSettings();
        }
    }

    // WSLg exposes Wayland but may lack the xdg-shell version Avalonia 12 requires.
    // Use its X11 bridge by default; respect an explicit backend chosen by the user.
    private static AtomUIWindowingPlatform WindowingPlatform =>
        OperatingSystem.IsLinux()
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WSL_DISTRO_NAME"))
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))
        && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ATOMUI_WINDOWING_PLATFORM"))
            ? AtomUIWindowingPlatform.X11 : AtomUIWindowingPlatform.Auto;

    /// <summary>The backdrop material the window was created with; the initial transparency hint is built from it.</summary>
    internal static string StartupBackdropMaterial { get; private set; } = "acrylic";

    /// <summary>
    /// The window draws without the GPU (AppSettings.LowMemoryRendering, read at start-up only). Without
    /// ANGLE there is no WinUI compositor either, so window materials cannot show in this process.
    /// </summary>
    internal static bool SoftwareRendering { get; private set; }

    public static AppBuilder BuildAvaloniaApp()
    {
        var settings = LoadStartupSettings();
        Localization.Strings.SetLanguage(settings.Language);
        StartupBackdropMaterial = settings.BackdropMaterial;
        var builder = AppBuilder.Configure<App>()
            .UseAtomUIPlatformDetect(WindowingPlatform).WithAtomUIDefaultOptions()
            .UseAtomUI(builder =>
            {
                builder.WithApplicationId("TermFold");
                builder.UseDesktopControls();
                builder.UseAntDesign(ant => ant.AddDesktopControls());
                // The colour presets in Themes/*.theme.xml are compiled into this package at build time.
                AtomUI.Generated.TermFold.ThemePackageRegistration.Register(builder.Theme);
                // The first frame already uses the saved preset, appearance and density: switching after start-up
                // would paint the default theme first and rebuild every control a moment later.
                builder.WithInitialTheme(ColorThemes.Selection(settings.ColorTheme, settings.Theme != "light"));
                builder.UseMainWindow(_ => Task.FromResult<Avalonia.Controls.Window>(
                    UpdatePlan is { } plan ? new UpdateInstallWindow(plan) : new MainWindow()));
            }).LogToTrace();

        if (!OperatingSystem.IsWindows())
        {
            if (OperatingSystem.IsLinux())
                return builder.With(new X11PlatformOptions { WmClass = "termfold" });
            return builder;
        }

        // AtomUI puts RedirectionSurface first for jitter-free live resize, but under it Avalonia
        // cannot provide AcrylicBlur/Mica and "Transparent" degrades to DwmEnableBlurBehindWindow,
        // so the translucent terminal never showed the desktop. The composition mode is fixed for
        // the process lifetime, so to let translucency be switched live without a restart we always
        // start with WinUIComposition and accept its live-resize edge lag (as Windows Terminal does).
        // This later With() replaces AtomUI's options; its render pacing then stays out of the way.
        // Software rendering saves the ANGLE/D3D11 device, its swap chain and Skia's GPU caches:
        // about 60-75 MB of private memory measured with four terminals, paid for in CPU per frame.
        Win32RenderingMode[] renderingModes = settings.LowMemoryRendering
            ? [Win32RenderingMode.Software]
            : [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software];
#if TERMFOLD_VERIFY
        // measure-memory.ps1 compares renderers and GPU cache sizes; the shipped build never reads these.
        if (Environment.GetEnvironmentVariable("TERMFOLD_MEASURE_RENDER") == "software") renderingModes = [Win32RenderingMode.Software];
        if (long.TryParse(Environment.GetEnvironmentVariable("TERMFOLD_MEASURE_GPU_CACHE"), out var gpuCache))
            builder = builder.With(new SkiaOptions { MaxGpuResourceSizeBytes = gpuCache });
#endif
        SoftwareRendering = renderingModes is [Win32RenderingMode.Software];
        return builder.With(new Win32PlatformOptions
        {
            RenderingMode = renderingModes,
            CompositionMode =
            [
                Win32CompositionMode.WinUIComposition,
                Win32CompositionMode.DirectComposition,
                Win32CompositionMode.RedirectionSurface
            ]
        });
    }
}
