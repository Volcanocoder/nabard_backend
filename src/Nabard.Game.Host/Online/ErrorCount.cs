namespace Nabard.Game.Host.Online;

/// <summary>Remembers numbers for a while, minute by minute.</summary>
public sealed class Recent(int minutes)
{
    private readonly int[] _values = new int[minutes];
    private readonly long[] _at = new long[minutes];
    private readonly Lock _gate = new();

    public void Put(int value, bool add)
    {
        var now = Environment.TickCount64 / 60_000;
        lock (_gate)
        {
            var i = (int)(now % minutes);
            if (_at[i] != now) (_at[i], _values[i]) = (now, 0);
            _values[i] = add ? _values[i] + value : Math.Max(_values[i], value);
        }
    }
    private IEnumerable<int> Kept() { var now = Environment.TickCount64 / 60_000; for (var i = 0; i < minutes; i++) if (now - _at[i] < minutes) yield return _values[i]; }
    public int Sum { get { lock (_gate) return Kept().Sum(); } }
    public int Max { get { lock (_gate) return Kept().DefaultIfEmpty().Max(); } }
}

/// <summary>Counts what is logged as an error, so the panel and the alerts can tell a bad hour from a good one.</summary>
public sealed class ErrorCount : ILoggerProvider, ILogger
{
    public static readonly Recent LastHour = new(60);

    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => level >= LogLevel.Error;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> format) { if (level >= LogLevel.Error) LastHour.Put(1, add: true); }
    public void Dispose() { }
}
