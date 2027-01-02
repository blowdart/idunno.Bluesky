using Microsoft.Extensions.Logging;

namespace SidecarProto;

/// <summary>
/// Owns a logger factory which writes the SDK's information and higher log messages through <see cref="Log"/>.
/// </summary>
internal sealed class ScenarioLogging : IDisposable
{
    /// <summary>Gets the logger factory.</summary>
    public ILoggerFactory Factory { get; } = LoggerFactory.Create(builder => builder
        .SetMinimumLevel(LogLevel.Information)
        .AddProvider(new ScenarioLoggerProvider()));

    /// <inheritdoc/>
    public void Dispose() => Factory.Dispose();

    private sealed class ScenarioLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ScenarioLogger(categoryName[(categoryName.LastIndexOf('.') + 1)..]);

        public void Dispose()
        {
        }
    }

    private sealed class ScenarioLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            string message = formatter(state, exception);
            SidecarProto.Log.Write(category, exception is null ? message : $"{message}: {exception.Message}");
        }
    }
}
