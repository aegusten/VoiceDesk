using System.Diagnostics;

namespace VoiceDesk.Core.Win;

/// <summary>
/// Opens an installed program by its name, without the brain and without the mouse. Only a name that
/// is exactly one program counts. The desktop itself starts the program, so it does not inherit the
/// administrator rights of VoiceDesk.
/// </summary>
public sealed class StartApps
{
    /// <summary>Names people say in one language while the Start menu may have the other.</summary>
    private static readonly string[][] Same =
    {
        new[] { "notepad", "блокнот" }, new[] { "calculator", "калькулятор" }, new[] { "settings", "параметры", "настройки" },
        new[] { "file explorer", "explorer", "проводник" }, new[] { "chrome", "google chrome", "хром" },
        new[] { "edge", "microsoft edge" }, new[] { "word", "microsoft word" }, new[] { "excel", "microsoft excel" },
        new[] { "paint", "пэйнт" }, new[] { "teams", "microsoft teams" }, new[] { "vs code", "visual studio code" },
    };

    private static readonly string[] Verbs = { "open ", "launch ", "start ", "открой ", "запусти " };

    private readonly Action<string> _start;
    private volatile IReadOnlyDictionary<string, (string Name, string Id)> _apps = new Dictionary<string, (string, string)>();

    public StartApps() : this(id => Process.Start(new ProcessStartInfo("explorer.exe", "\"shell:AppsFolder\\" + id + "\"") { UseShellExecute = false })?.Dispose()) { }

    internal StartApps(Action<string> start) => _start = start;

    /// <summary>Reads the programs of the Start menu, on a thread of its own as the shell wants it. Never throws.</summary>
    public void Load()
    {
        var reading = new Thread(() =>
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                var found = new List<(string, string)>();
                foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items()) found.Add(((string)item.Name, (string)item.Path));
                Take(found);
            }
            catch (Exception)
            {
                // Then the brain opens programs, as before.
            }
        }) { IsBackground = true, Name = "VoiceDesk programs" };
        reading.SetApartmentState(ApartmentState.STA);
        reading.Start();
    }

    internal void Take(IEnumerable<(string Name, string Id)> found)
    {
        var apps = new Dictionary<string, (string, string)>();
        var twice = new HashSet<string>();
        foreach (var (name, id) in found)
        {
            // An id goes on a command line. Real ones never hold a quote.
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id) || id.Contains('"')) continue;
            if (!apps.TryAdd(Plain(name), (name, id))) twice.Add(Plain(name));
        }
        foreach (string name in twice) apps.Remove(name);
        _apps = apps;
    }

    /// <summary>Opens the program when the words are nothing but "open" and its name. Gives its name, or null.</summary>
    public string? Open(string words)
    {
        string plain = Plain(words);
        if (plain.StartsWith("please ")) plain = plain[7..];
        if (plain.EndsWith(" please")) plain = plain[..^7];
        string? verb = Verbs.FirstOrDefault(v => plain.StartsWith(v, StringComparison.Ordinal));
        if (verb == null) return null;
        string name = plain[verb.Length..];
        if (name.StartsWith("the ")) name = name[4..];

        IEnumerable<string> names = Same.FirstOrDefault(row => row.Contains(name))?.Prepend(name) ?? new[] { name };
        foreach (string one in names)
        {
            if (!_apps.TryGetValue(one, out var app)) continue;
            _start(app.Id);
            return app.Name;
        }
        return null;
    }

    private static string Plain(string text) =>
        string.Join(' ', text.Trim().TrimEnd('.', '!').Replace(",", "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
