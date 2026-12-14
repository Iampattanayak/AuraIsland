using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.Command;

public enum CommandResultKind
{
    Calculator = 0,
    Conversion = 1,
    Timer = 2,
    SystemAction = 3,
    AskAi = 4,
    LaunchApp = 5
}

public sealed record CommandMatch(
    string Id,
    CommandResultKind Kind,
    string Title,
    string Subtitle,
    string Payload);

/// <summary>
/// Spotlight Command Bar engine supporting installed app launch, inline math,
/// unit/currency conversion, natural-language Pomodoro timers, system actions, and ? AI queries.
/// </summary>
public sealed partial class CommandBarService : IDisposable
{
    private static readonly Dictionary<string, (string Category, double ToBase)> UnitTable = new(StringComparer.OrdinalIgnoreCase)
    {
        ["m"] = ("len", 1.0), ["meter"] = ("len", 1.0), ["meters"] = ("len", 1.0),
        ["km"] = ("len", 1000.0), ["cm"] = ("len", 0.01), ["mm"] = ("len", 0.001),
        ["mi"] = ("len", 1609.344), ["mile"] = ("len", 1609.344), ["miles"] = ("len", 1609.344),
        ["ft"] = ("len", 0.3048), ["in"] = ("len", 0.0254),

        ["kg"] = ("mass", 1.0), ["g"] = ("mass", 0.001),
        ["lb"] = ("mass", 0.45359237), ["lbs"] = ("mass", 0.45359237), ["oz"] = ("mass", 0.0283495231),

        ["b"] = ("data", 1.0), ["kb"] = ("data", 1024.0), ["mb"] = ("data", 1024.0 * 1024),
        ["gb"] = ("data", 1024.0 * 1024 * 1024), ["tb"] = ("data", 1024.0 * 1024 * 1024 * 1024),

        ["usd"] = ("fx", 1.0), ["eur"] = ("fx", 1.08), ["gbp"] = ("fx", 1.27),
        ["inr"] = ("fx", 0.0118), ["jpy"] = ("fx", 0.0065), ["cad"] = ("fx", 0.72), ["aud"] = ("fx", 0.65)
    };

    private readonly IEventBus _eventBus;
    private readonly List<(string Name, string LaunchTarget)> _installedApps = [];
    private Timer? _timerCheck;
    private ActiveTimerState? _activeTimer;

    public CommandBarService(IEventBus eventBus)
    {
        _eventBus = eventBus;
        IndexInstalledApps();
    }

    public ActiveTimerState? ActiveTimer => _activeTimer;

    public void StartTimer(TimeSpan duration, string label)
    {
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        _activeTimer = new ActiveTimerState(label, duration, DateTimeOffset.UtcNow + duration);
        _timerCheck?.Dispose();
        _timerCheck = new Timer(OnTimerTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        _eventBus.Publish(new ActiveTimerUpdatedEvent(_activeTimer, DateTimeOffset.UtcNow));
    }

    public void CancelTimer()
    {
        _timerCheck?.Dispose();
        _timerCheck = null;
        _activeTimer = null;
        _eventBus.Publish(new ActiveTimerUpdatedEvent(null, DateTimeOffset.UtcNow));
    }

    private void OnTimerTick(object? state)
    {
        if (_activeTimer is null)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (_activeTimer.Remaining(now) <= TimeSpan.Zero)
        {
            string finishedLabel = _activeTimer.Label;
            CancelTimer();
            _eventBus.Publish(new OsdTriggeredEvent(
                OsdKind.Toast,
                1f,
                false,
                $"Timer Complete: {finishedLabel}",
                "Time is up!",
                now));
        }
        else
        {
            _eventBus.Publish(new ActiveTimerUpdatedEvent(_activeTimer, now));
        }
    }

    public IReadOnlyList<CommandMatch> EvaluateQuery(string query)
    {
        string trimmed = query?.Trim() ?? string.Empty;
        var results = new List<CommandMatch>();

        if (string.IsNullOrEmpty(trimmed))
        {
            results.Add(new CommandMatch("pomo", CommandResultKind.Timer, "Start Pomodoro (25m)", "Focus session timer", "pomodoro"));
            results.Add(new CommandMatch("mute", CommandResultKind.SystemAction, "Toggle Master Mute", "System audio control", "mute"));
            results.Add(new CommandMatch("dark", CommandResultKind.SystemAction, "Toggle Dark / Light Theme", "Switch Aura Island appearance", "dark mode"));
            return results;
        }

        // 1. Direct AI query (? prompt)
        if (trimmed.StartsWith('?'))
        {
            string aiPrompt = trimmed[1..].Trim();
            results.Add(new CommandMatch(
                "ask-ai",
                CommandResultKind.AskAi,
                string.IsNullOrEmpty(aiPrompt) ? "Ask AI Assistant..." : $"Ask AI: {aiPrompt}",
                "Send query to configured AI provider",
                aiPrompt));
            return results;
        }

        // 2. Natural language timer / Pomodoro
        if (TryParseTimer(trimmed, out TimeSpan timerDur, out string timerLabel))
        {
            results.Add(new CommandMatch(
                "timer",
                CommandResultKind.Timer,
                $"Start Timer: {timerLabel} ({FormatDuration(timerDur)})",
                "Countdown inside Aura Island",
                $"{(int)timerDur.TotalSeconds}|{timerLabel}"));
        }

        // 3. Unit / currency conversion
        if (TryConvertUnits(trimmed, out string conversionText))
        {
            results.Add(new CommandMatch(
                "convert",
                CommandResultKind.Conversion,
                conversionText,
                "Press Enter to copy result",
                conversionText));
        }

        // 4. Inline calculator
        if (TryEvaluateMath(trimmed, out double mathResult))
        {
            string formatted = mathResult.ToString("G12", CultureInfo.InvariantCulture);
            results.Add(new CommandMatch(
                "calc",
                CommandResultKind.Calculator,
                $"= {formatted}",
                "Press Enter to copy result",
                formatted));
        }

        // 5. Built-in system commands
        string lower = trimmed.ToLowerInvariant();
        if ("mute".Contains(lower) || "unmute".Contains(lower))
            results.Add(new CommandMatch("sys-mute", CommandResultKind.SystemAction, "Toggle Master Mute", "System Audio", "mute"));
        if ("mic mute".Contains(lower))
            results.Add(new CommandMatch("sys-mic", CommandResultKind.SystemAction, "Toggle Microphone Mute", "Capture Device", "mic mute"));
        if ("dark mode".Contains(lower) || "light mode".Contains(lower) || "theme".Contains(lower))
            results.Add(new CommandMatch("sys-theme", CommandResultKind.SystemAction, "Toggle Dark / Light Mode", "Switch Aura Theme", "dark mode"));
        if ("lock".Contains(lower))
            results.Add(new CommandMatch("sys-lock", CommandResultKind.SystemAction, "Lock Workstation", "Win32 LockWorkStation", "lock"));
        if ("sleep".Contains(lower))
            results.Add(new CommandMatch("sys-sleep", CommandResultKind.SystemAction, "Sleep PC", "Suspend system", "sleep"));

        // 6. Installed apps search
        foreach (var app in _installedApps
                     .Where(a => a.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                     .Take(5))
        {
            results.Add(new CommandMatch(
                $"app:{app.Name}",
                CommandResultKind.LaunchApp,
                app.Name,
                "Launch Application",
                app.LaunchTarget));
        }

        return results;
    }

    public static bool TryParseTimer(string query, out TimeSpan duration, out string label)
    {
        duration = TimeSpan.Zero;
        label = "Focus";
        string trimmed = query.Trim();

        if (string.Equals(trimmed, "pomodoro", StringComparison.OrdinalIgnoreCase))
        {
            duration = TimeSpan.FromMinutes(25);
            label = "Pomodoro Focus";
            return true;
        }

        if (!trimmed.StartsWith("timer", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string rest = trimmed[5..].Trim();
        MatchCollection matches = DurationTokenRegex().Matches(rest);
        if (matches.Count == 0)
        {
            return false;
        }

        double totalSeconds = 0;
        int lastIndex = 0;
        foreach (Match m in matches)
        {
            if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                continue;
            }
            string unit = m.Groups[2].Value.ToLowerInvariant();
            totalSeconds += unit switch
            {
                "h" or "hr" or "hrs" or "hour" or "hours" => val * 3600,
                "m" or "min" or "mins" or "minute" or "minutes" => val * 60,
                _ => val
            };
            lastIndex = Math.Max(lastIndex, m.Index + m.Length);
        }

        if (totalSeconds <= 0)
        {
            return false;
        }

        duration = TimeSpan.FromSeconds(totalSeconds);
        string trailing = rest[lastIndex..].Trim();
        if (!string.IsNullOrWhiteSpace(trailing))
        {
            label = trailing;
        }
        return true;
    }

    public static bool TryConvertUnits(string query, out string result)
    {
        result = string.Empty;
        Match m = ConversionRegex().Match(query.Trim());
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            return false;
        }

        string from = m.Groups[2].Value.ToLowerInvariant();
        string to = m.Groups[3].Value.ToLowerInvariant();

        // Temperature special-case
        if (from is "c" or "f" or "k" && to is "c" or "f" or "k")
        {
            double celsius = from switch
            {
                "f" => (value - 32.0) * 5.0 / 9.0,
                "k" => value - 273.15,
                _ => value
            };
            double converted = to switch
            {
                "f" => (celsius * 9.0 / 5.0) + 32.0,
                "k" => celsius + 273.15,
                _ => celsius
            };
            result = $"{value.ToString("G6", CultureInfo.InvariantCulture)}°{from.ToUpperInvariant()} = {converted.ToString("G6", CultureInfo.InvariantCulture)}°{to.ToUpperInvariant()}";
            return true;
        }

        if (UnitTable.TryGetValue(from, out var src) && UnitTable.TryGetValue(to, out var dst) && src.Category == dst.Category)
        {
            double converted = (value * src.ToBase) / dst.ToBase;
            result = $"{value.ToString("G8", CultureInfo.InvariantCulture)} {from.ToUpperInvariant()} = {converted.ToString("G6", CultureInfo.InvariantCulture)} {to.ToUpperInvariant()}";
            return true;
        }

        return false;
    }

    public static bool TryEvaluateMath(string expression, out double result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(expression) || !expression.Any(char.IsDigit))
        {
            return false;
        }

        // Only allow calculator characters/identifiers
        if (!MathAllowedRegex().IsMatch(expression))
        {
            return false;
        }

        try
        {
            var parser = new MathParser(expression);
            double val = parser.ParseExpression();
            if (!parser.IsAtEnd || double.IsNaN(val) || double.IsInfinity(val))
            {
                return false;
            }
            result = val;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void IndexInstalledApps()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] roots =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "Start Menu", "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Start Menu", "Programs")
        ];

        foreach (string root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (string lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(lnk);
                    if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                    {
                        _installedApps.Add((name, lnk));
                    }
                }
            }
            catch
            {
            }
        }

        string[] builtins = ["notepad", "calc", "mspaint", "cmd", "powershell", "explorer", "wt"];
        foreach (string b in builtins)
        {
            if (seen.Add(b))
            {
                _installedApps.Add((char.ToUpperInvariant(b[0]) + b[1..], b));
            }
        }
    }

    public static void LaunchTarget(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private static string FormatDuration(TimeSpan ts) =>
        ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}h {ts.Minutes}m"
            : ts.TotalMinutes >= 1 ? $"{(int)ts.TotalMinutes}m {ts.Seconds}s" : $"{(int)ts.TotalSeconds}s";

    public void Dispose()
    {
        _timerCheck?.Dispose();
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*(hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DurationTokenRegex();

    [GeneratedRegex(@"^(-?\d+(?:\.\d+)?)\s*([a-zA-Z]+)\s+(?:to|in)\s+([a-zA-Z]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ConversionRegex();

    [GeneratedRegex(@"^[0-9\.\+\-\*\/\%\^\(\)\s,a-zA-Z]+$")]
    private static partial Regex MathAllowedRegex();

    private sealed class MathParser(string input)
    {
        private int _pos;

        public bool IsAtEnd
        {
            get
            {
                SkipWhitespace();
                return _pos >= input.Length;
            }
        }

        public double ParseExpression()
        {
            double left = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (Match('+')) left += ParseTerm();
                else if (Match('-')) left -= ParseTerm();
                else break;
            }
            return left;
        }

        private double ParseTerm()
        {
            double left = ParsePower();
            while (true)
            {
                SkipWhitespace();
                if (Match('*')) left *= ParsePower();
                else if (Match('/')) left /= ParsePower();
                else if (Match('%')) left %= ParsePower();
                else break;
            }
            return left;
        }

        private double ParsePower()
        {
            double left = ParseUnary();
            SkipWhitespace();
            if (Match('^'))
            {
                return Math.Pow(left, ParsePower());
            }
            return left;
        }

        private double ParseUnary()
        {
            SkipWhitespace();
            if (Match('-')) return -ParseUnary();
            if (Match('+')) return ParseUnary();
            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            SkipWhitespace();
            if (Match('('))
            {
                double val = ParseExpression();
                if (!Match(')')) throw new FormatException("Missing ')'");
                return val;
            }

            if (_pos < input.Length && char.IsLetter(input[_pos]))
            {
                int start = _pos;
                while (_pos < input.Length && char.IsLetter(input[_pos])) _pos++;
                string ident = input[start.._pos].ToLowerInvariant();
                if (ident == "pi") return Math.PI;
                if (ident == "e") return Math.E;

                SkipWhitespace();
                if (!Match('(')) throw new FormatException($"Unknown identifier {ident}");
                double arg = ParseExpression();
                if (!Match(')')) throw new FormatException("Missing ')'");

                return ident switch
                {
                    "sqrt" => Math.Sqrt(arg),
                    "sin" => Math.Sin(arg),
                    "cos" => Math.Cos(arg),
                    "tan" => Math.Tan(arg),
                    "abs" => Math.Abs(arg),
                    _ => throw new FormatException($"Unknown function {ident}")
                };
            }

            int numStart = _pos;
            while (_pos < input.Length && (char.IsDigit(input[_pos]) || input[_pos] == '.')) _pos++;
            if (numStart == _pos) throw new FormatException("Expected number");
            return double.Parse(input[numStart.._pos], CultureInfo.InvariantCulture);
        }

        private void SkipWhitespace()
        {
            while (_pos < input.Length && char.IsWhiteSpace(input[_pos])) _pos++;
        }

        private bool Match(char c)
        {
            if (_pos < input.Length && input[_pos] == c)
            {
                _pos++;
                return true;
            }
            return false;
        }
    }
}
