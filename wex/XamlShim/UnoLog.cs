// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Uno's own logs, for a lab run only: XAMLSHIM_UNOLOG names Uno's categories (type names, comma separated) whose
// messages go to the shim's log at every level; XAMLSHIM_UNOLOG_STACK=1 adds the managed stack to each (or unolog.txt
// beside the shim, see Hook). Nothing is set up without either. It has to run before the first use of a logging type: several read their level once.

using Microsoft.Extensions.Logging;
using XamlShim.Abi;

namespace XamlShim;

static class UnoLog
{
    static bool done;

    public static void Hook()
    {
        if (done) return;
        done = true;
        var categories = Environment.GetEnvironmentVariable("XAMLSHIM_UNOLOG");
        var stack = Environment.GetEnvironmentVariable("XAMLSHIM_UNOLOG_STACK") == "1";
        /* a packaged application started by activation does not see the variables of the script that set up the run:
         * unolog.txt beside the shim says the same (the categories on its first line, "stack" on the second) */
        var file = Path.Combine(AppContext.BaseDirectory, "unolog.txt");
        if (string.IsNullOrWhiteSpace(categories) && File.Exists(file))
        {
            var lines = File.ReadAllLines(file);
            categories = lines.Length > 0 ? lines[0].Trim() : null;
            stack |= lines.Length > 1 && lines[1].Trim() == "stack";
        }
        if (string.IsNullOrWhiteSpace(categories)) return;
        try
        {
            var factory = LoggerFactory.Create(builder =>
            {
                builder.SetMinimumLevel(LogLevel.None);
                foreach (var category in categories.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    builder.AddFilter(category, LogLevel.Trace);
                builder.AddProvider(new Provider(stack));
            });
            global::Uno.Extensions.LogExtensionPoint.AmbientLoggerFactory = factory;
            global::Uno.UI.Adapter.Microsoft.Extensions.Logging.LoggingAdapter.Initialize();
            Ccw.Log($"uno log: {categories}{(stack ? ", with stacks" : "")}");
        }
        catch (Exception e)
        {
            Ccw.Log($"uno log: not set up: {e.GetType().Name} {e.Message}");
        }
    }

    sealed class Provider(bool stack) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Writer(categoryName, stack);
        public void Dispose() { }
    }

    sealed class Writer(string category, bool stack) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = $"uno {category} {logLevel}: {formatter(state, exception)}";
            if (exception != null) line += $" ({exception.GetType().Name}: {exception.Message})";
            if (stack) line += "\n" + Environment.StackTrace;
            Ccw.Log(line);
        }
    }
}
