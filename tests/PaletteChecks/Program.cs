using TermFold.Desktop;

var now = DateTimeOffset.UnixEpoch;
PaletteDestination[] sessions =
[
    new("a", "Backend", "Main", "Shell", "running", "idle", 1, now),
    new("b", "Web", "Main", "Shell", "running", "blocked", null, now),
    new("c", "Web", "Main", "Shell", "running", "blocked", 2, now.AddMinutes(1)),
    new("d", "Web", null, "Shell", "exited", "blocked", 1, now),
    new("e", "Web", null, "Shell", "running", "idle", 0, null),
    new("f", "中文", null, "编译", "running", null, 2, null)
];
void Check(string query, params string[] expected)
{
    var ids = PaletteDestination.Pending(sessions, query).Select(s => s.Id).ToArray();
    if (!ids.SequenceEqual(expected)) throw new Exception($"Unexpected matches for '{query}': {string.Join(',', ids)}");
    Console.WriteLine($"PASS {query}: {string.Join(',', ids)}");
}
Check("", "c", "b", "a", "f");
Check("sHeLL  web", "c", "b");
Check("backend main", "a");
Check("中文 编译", "f");
Check("missing");
