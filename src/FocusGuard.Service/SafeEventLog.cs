using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.EventLog;

namespace FocusGuard.Service;

/// <summary>
/// Windows' event log can refuse a write for a moment (for example while services are stopping), and the standard
/// logger then throws, which can stop FocusGuard starting. This wraps it so a failed log write is simply skipped.
/// </summary>
internal static class SafeEventLog
{
    public static void Use(ILoggingBuilder logging)
    {
        if (!OperatingSystem.IsWindows()) return;
        logging.Services.RemoveAll<EventLogLoggerProvider>();
        logging.Services.RemoveAll<ILoggerProvider>(); // only the event log provider is swapped back in below
        logging.AddConsole();
        logging.Services.AddSingleton<ILoggerProvider>(sp => new Provider(new EventLogLoggerProvider(
            sp.GetService<Microsoft.Extensions.Options.IOptions<EventLogSettings>>()?.Value ?? new EventLogSettings())));
        logging.AddFilter<Provider>(level => level >= LogLevel.Warning); // as the standard event log provider does
    }

    internal sealed class Provider(ILoggerProvider inner) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(inner.CreateLogger(categoryName));
        public void Dispose() => inner.Dispose();
    }

    private sealed class Logger(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            try { return inner.BeginScope(state); } catch { return null; }
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            try { return inner.IsEnabled(logLevel); } catch { return false; }
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            try { inner.Log(logLevel, eventId, state, exception, formatter); }
            catch { /* the event log refused the write; carry on */ }
        }
    }
}
