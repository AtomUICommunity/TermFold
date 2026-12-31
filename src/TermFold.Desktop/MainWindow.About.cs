using System.Runtime.InteropServices;
using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using T = TermFold.Desktop.Localization.Strings;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    internal const string GitHubUrl = "https://github.com/AtomUICommunity/TermFold";
    internal const string GiteeUrl = "https://gitee.com/yuexiaobai/term-fold";
    private const int AboutReleaseCount = 5;

    private async void AboutClick(object? sender, RoutedEventArgs e) => await Guard(() => ShowAboutAsync());

    private async Task ShowAboutAsync()
    {
        var d = new FormDialog(T.T("About.Title"), 600);

        var header = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(new TextBlock { Text = "TermFold", FontSize = 22, FontWeight = FontWeight.SemiBold });
        header.Children.Add(new TextBlock { Text = T.T("About.Tagline"), Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap });
        d.Add(header);

        var info = AboutInfo();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 4, ColumnSpacing = 16 };
        for (var i = 0; i < info.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = info[i].Label, Classes = { "secondary" } };
            var value = new AtomUI.Desktop.Controls.SelectableTextBlock { Text = info[i].Value, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(label, i); Grid.SetRow(value, i); Grid.SetColumn(value, 1);
            grid.Children.Add(label); grid.Children.Add(value);
        }
        d.Add(grid);

        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var checkUpdates = new Button { Content = T.T("About.CheckUpdates"), Margin = new Thickness(0, 0, 8, 0) };
        checkUpdates.Click += async (_, _) => { d.Close(false); await CheckForUpdatesAsync(false); };
        var copy = new Button { Content = T.T("About.CopyDiagnostics"), Margin = new Thickness(0, 0, 8, 0) };
        copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(d)?.Clipboard is { } cb)
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, string.Join("\n", info.Select(x => $"{x.Label}: {x.Value}")));
            copy.Content = T.T("About.Copied");
        };
        var openData = new Button { Content = T.T("About.OpenDataDirectory") };
        openData.Click += (_, _) => OpenWithShell(_store.DataDirectory);
        actions.Children.Add(checkUpdates); actions.Children.Add(copy); actions.Children.Add(openData);
        d.Add(actions);

        d.Add(new TextBlock { Text = T.T("About.ReleaseNotes"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        var notes = new StackPanel { Spacing = 4 };
        var entries = Changelog.Load(T.CurrentLanguage).Take(AboutReleaseCount).ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var body = new StackPanel { Spacing = 4 };
            foreach (var item in entry.Items)
                body.Children.Add(new TextBlock { Text = "•  " + item, TextWrapping = TextWrapping.Wrap });
            var title = entry.Version + (entry.Date is { } date ? "  ·  " + date : "")
                + (entry.Version == AppVersion.Current ? "  " + T.T("About.CurrentVersionTag") : "");
            notes.Children.Add(new AtomUI.Desktop.Controls.Expander { Header = title, Content = body, IsExpanded = i == 0, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        if (entries.Count == 0) notes.Children.Add(new TextBlock { Text = T.T("About.NoReleaseNotes"), Classes = { "secondary" } });
        d.Add(new ScrollViewer { Content = notes, MaxHeight = 320 });

        var links = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        void Link(string key, string url) => links.Children.Add(new HyperLinkButton
            { Content = T.T(key), NavigateUri = new Uri(url), Margin = new Thickness(0, 0, 14, 0) });
        Link("About.AllReleases", GitHubUrl + "/releases");
        Link("About.GitHub", GitHubUrl);
        Link("About.Gitee", GiteeUrl);
        Link("About.Issues", GitHubUrl + "/issues");
        Link("About.License", GitHubUrl + "/blob/main/LICENSE");
        Link("About.ThirdParty", GitHubUrl + "/blob/main/THIRD-PARTY-NOTICES.md");
        d.Add(links);

        await d.ShowDialog<bool>(this);
    }

    private List<(string Label, string Value)> AboutInfo() =>
    [
        (T.T("About.Version"), AppVersion.Current),
        (T.T("About.Channel"), _updates.State.Channel == "preview" ? T.T("Updates.ChannelPreview") : T.T("Updates.ChannelStable")),
        (T.T("About.System"), $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})"),
        (T.T("About.Runtime"), RuntimeInformation.FrameworkDescription),
        (T.T("About.DataDirectory"), _store.DataDirectory),
    ];

    private static void OpenWithShell(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Serilog.Log.Warning(ex, "open {Target} failed", target); }
    }

    /// <summary>
    /// The first start of a new version offers its release notes once. The version last seen lives in its own
    /// file, so settings stay untouched; a fresh install records the version without a notice.
    /// </summary>
    private void AnnounceUpdateIfNew()
    {
        var marker = Path.Combine(_store.DataDirectory, "last-version.txt");
        string? previous = null;
        try { if (File.Exists(marker)) previous = File.ReadAllText(marker).Trim(); } catch (IOException) { }
        if (previous == AppVersion.Current) return;
        try { File.WriteAllText(marker, AppVersion.Current); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (string.IsNullOrEmpty(previous)) return;
        Notice(() => T.F("About.UpdatedTo", AppVersion.Current), () => T.T("About.ShowChanges"), ShowAboutAsync);
    }
}
