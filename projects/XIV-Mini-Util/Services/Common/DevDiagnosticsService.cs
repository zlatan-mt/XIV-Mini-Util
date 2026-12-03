using System.Text;
using System.Text.RegularExpressions;

namespace XivMiniUtil.Services.Common;

public sealed partial class DevDiagnosticsService(Configuration configuration)
{
    private const int Capacity = 200;
    private const string SnapshotFileName = "dev-diagnostics-latest.txt";
    private const string Redacted = "[redacted]";
    [GeneratedRegex(
        """
        (?:https?://)?(?:[\w-]+\.)?discord(?:app)?\.com/api(?:/v\d+)?/webhooks/[^\s"'<>]+|(?<label>\b(?:bearer\s+|(?:authorization|(?:access[_-]?)?token|api[_-]?key|password)["']?\s*[:=]\s*["']?(?:(?:bearer|basic)\s+)?))[^\s"',;<>]+
        """,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secrets();

    private readonly object _gate = new();
    private readonly Queue<(DateTime UtcTime, string Category, string Message)> _events = new();

    public bool IsEnabled => configuration.DevModeEnabled;

    public int EventCount
    {
        get
        {
            lock (_gate)
            {
                return _events.Count;
            }
        }
    }

    public void Record(string category, string message)
    {
        if (!IsEnabled)
        {
            return;
        }

        lock (_gate)
        {
            if (_events.Count == Capacity)
            {
                _events.Dequeue();
            }

            _events.Enqueue((DateTime.UtcNow, Mask(category), Mask(message)));
        }
    }

    public string BuildSnapshotText(string buildInfo, IEnumerable<(string Key, string Value)>? state = null)
    {
        (DateTime UtcTime, string Category, string Message)[] events;
        lock (_gate)
        {
            events = _events.ToArray();
        }

        var text = new StringBuilder();
        text.AppendLine(Mask(buildInfo));
        text.AppendLine($"DevMode: {(IsEnabled ? "ON" : "OFF")}");
        if (state != null)
        {
            text.AppendLine("State:");
            foreach (var (key, value) in state)
            {
                text.AppendLine(Mask($"{key}: {value}"));
            }
        }

        text.AppendLine($"Events ({events.Length}):");
        foreach (var (utcTime, category, message) in events)
        {
            text.AppendLine($"{utcTime:O} [{category}] {message}");
        }

        return text.ToString();
    }

    public string SaveSnapshot(
        string configDirectory,
        string buildInfo,
        IEnumerable<(string Key, string Value)>? state,
        out string savedPath)
    {
        var text = BuildSnapshotText(buildInfo, state);
        savedPath = SaveSnapshot(configDirectory, text);
        return text;
    }

    internal string SaveSnapshot(string configDirectory, string text)
    {
        Directory.CreateDirectory(configDirectory);
        var path = Path.Combine(configDirectory, SnapshotFileName);
        var temporaryPath = Path.Combine(configDirectory, $"{SnapshotFileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryPath, text);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        return path;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _events.Clear();
        }
    }

    private static string Mask(string text) =>
        Secrets().Replace(text, match => match.Groups["label"].Value + Redacted);
}
