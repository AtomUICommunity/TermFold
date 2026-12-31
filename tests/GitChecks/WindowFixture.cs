// Link the real refresh code, substituting only view dependencies and the project selector.
namespace TermFold.Desktop
{
    // Delay delivery after real Git queries to make overlap deterministic even on a fast machine.
    internal sealed class GitService
    {
        private readonly TermFold.Data.GitService _real = new();
        public int Calls;
        public TaskCompletionSource? Hold;
        public CancellationToken LastToken;
        public async Task<TermFold.Data.GitStatusResult> GetStatusAsync(string directory, CancellationToken token = default)
        {
            Calls++;
            LastToken = token;
            var hold = Hold;
            var result = await _real.GetStatusAsync(directory, token);
            if (hold != null) await hold.Task;
            return result;
        }
    }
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
        private static Task PasteDiffIntoActivePaneAsync(string diff) => Task.CompletedTask;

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
            var before = _git.Calls;
            _git.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var burst = Enumerable.Range(0, 32).Select(_ => RefreshGitStatusAsync(true)).ToArray();
            _git.Hold.SetResult();
            _git.Hold = null;
            await Task.WhenAll(burst);
            var queries = _git.Calls - before;
            await RefreshGitStatusAsync();
            if (queries != 1 || _git.Calls != before + 1) throw new Exception($"Burst queries={queries}");
            await RefreshGitStatusAsync(true);
            if (_git.Calls != before + 2) throw new Exception("Manual refresh ignored");
            _git.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var stale = RefreshGitStatusAsync(true);
            var oldToken = _git.LastToken;
            var hold = _git.Hold;
            _git.Hold = null;
            Project = alpha;
            await RefreshGitStatusAsync().WaitAsync(TimeSpan.FromSeconds(10));
            hold.SetResult();
            await stale;
            if (!oldToken.IsCancellationRequested || _gitStatus?.Branch != alpha.Id) throw new Exception("Cancellation failed");
            Console.WriteLine($"Burst=32 queries={queries} cached=0 manual=1 cancelled=True final={_gitStatus.Branch}");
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
