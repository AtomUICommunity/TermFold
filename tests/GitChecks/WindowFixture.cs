// Link the real refresh code, substituting only view dependencies and the project selector.
namespace TermFold.Desktop
{
    public sealed partial class MainWindow
    {
        private bool _quitting => false;
        private record Folder(string Id, string Directory);
        private Folder? Project { get; set; }
        private record Pane(string Id, string ProjectId, string WorkingDirectory);
        private Pane? Session => null;
        private static readonly object[] Empty = [];
        private static class _layout { public static object[] Panes => Empty; }
        private static class PaneLayout { public static string[] SessionIds(object[] panes) => []; }
        private T? FindControl<T>(string name) where T : class => null;
        private T C<T>(string name) => throw new NotSupportedException();

        public async Task<bool> CheckSwitches(string a, string b)
        {
            var alpha = new Folder("alpha", a);
            var beta = new Folder("beta", b);
            Project = alpha;
            await RefreshGitStatusAsync();
            if (_gitStatus?.Branch != alpha.Id) throw new Exception("Warmup failed");
            Project = beta;
            var pending = RefreshGitStatusAsync();
            Project = alpha;
            await pending;
            Project = beta;
            await RefreshGitStatusAsync();
            bool recovered = _gitStatus?.Branch == beta.Id;
            for (int i = 0; i < 100; i++)
            {
                Project = i % 2 == 0 ? alpha : beta;
                await RefreshGitStatusAsync();
                if (_gitStatus?.Branch != Project.Id) throw new Exception($"Wrong branch after switch {i}");
            }
            Console.WriteLine($"T09 stale query recovery={recovered} switches=100 final={_gitStatus?.Branch}");
            return recovered;
        }
    }
}
namespace Avalonia.Controls
{
    class Button { }
    class TextBlock { public string? Text { get; set; } }
    class Border { public bool IsVisible { get; set; } }
    static class ToolTip { public static void SetTip(Button button, string tip) { } }
}
namespace Avalonia.Interactivity { class RoutedEventArgs : EventArgs { } }
namespace TermFold.Desktop.Localization
{
    static class Strings
    {
        public static string T(string key) => key;
        public static string F(string key, params object?[] values) => key;
    }
}
