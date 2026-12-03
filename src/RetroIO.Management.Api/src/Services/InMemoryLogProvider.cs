//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

// The buffer holds the contract type directly. It used to hold an identical
// private copy, so every entry was translated on the way out for no reason.
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Api.Services;

/// <summary>
/// In-memory log provider that captures log entries for API access
/// </summary>
public class InMemoryLogProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntryDto> _logEntries = new();
    // How many entries are kept, and the lowest level that is kept. Both can be changed while the
    // server runs, through server-settings.json and the management API (api/v1/settings/server).
    private volatile int _maxEntries;
    private volatile int _minimumLevel = (int)LogLevel.Trace;

    // Guards the pair "queue contents" and "how many entries were ever added", so a reader
    // always sees the two agree.
    private readonly object _sync = new();
    private long _totalAdded;

    /// <summary>
    /// Creates a provider that keeps a limited number of log entries.
    /// </summary>
    /// <param name="maxEntries">
    /// The number of entries to keep. When it is exceeded, the oldest entries are dropped.
    /// </param>
    public InMemoryLogProvider(int maxEntries = 1000)
    {
        _maxEntries = maxEntries;
    }

    /// <summary>
    /// Gets or sets how many entries the buffer keeps. Lowering it drops the oldest entries at once.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is less than 1.
    /// </exception>
    public int MaxEntries
    {
        get
        {
            return _maxEntries;
        }

        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The log buffer must keep at least one entry.");
            }

            lock (_sync)
            {
                _maxEntries = value;
                while (_logEntries.Count > _maxEntries)
                {
                    _logEntries.TryDequeue(out _);
                }
            }
        }
    }

    /// <summary>
    /// Gets or sets the lowest level the buffer keeps. Entries below it are not stored. The default is
    /// <see cref="LogLevel.Trace"/>, which keeps everything.
    /// </summary>
    /// <remarks>
    /// This is the buffer the management API's Logs page reads. It does not change what the host's
    /// other log outputs (the console, for example) write; those follow the host's own logging settings.
    /// </remarks>
    public LogLevel MinimumLevel
    {
        get
        {
            return (LogLevel)_minimumLevel;
        }

        set
        {
            _minimumLevel = (int)value;
        }
    }

    /// <summary>
    /// Creates a logger for a category that writes into this provider.
    /// </summary>
    /// <param name="categoryName">
    /// The category name stored with each entry.
    /// </param>
    /// <returns>
    /// A new logger.
    /// </returns>
    public ILogger CreateLogger(string categoryName)
    {
        return new InMemoryLogger(categoryName, this);
    }

    /// <summary>
    /// Does nothing. The provider holds no resources.
    /// </summary>
    public void Dispose()
    {
        // No resources to dispose
    }

    internal void AddLogEntry(LogEntryDto entry)
    {
        lock (_sync)
        {
            _logEntries.Enqueue(entry);
            _totalAdded++;

            // Trim old entries if needed
            while (_logEntries.Count > _maxEntries)
            {
                _logEntries.TryDequeue(out _);
            }
        }
    }

    /// <summary>
    /// Gets the entries added since a reader last looked, as far as the buffer still holds them.
    /// </summary>
    /// <remarks>
    /// A reader cannot track its place as a position in <see cref="GetLogEntries"/>: once the buffer is
    /// full it holds the same number of entries after every addition, so the position stops moving.
    /// The count of entries ever added keeps growing, so the difference is always the number of new ones.
    /// If more entries were added than the buffer holds, the oldest of them are gone and only the ones
    /// still in the buffer are returned.
    /// </remarks>
    /// <param name="alreadySeen">
    /// The value of <paramref name="totalAdded"/> returned by the previous call, or 0 on the first call.
    /// </param>
    /// <param name="totalAdded">
    /// Receives the number of entries ever added. Pass it back as <paramref name="alreadySeen"/> next time.
    /// </param>
    /// <returns>
    /// The new entries, oldest first. Empty when there are none.
    /// </returns>
    public IReadOnlyList<LogEntryDto> GetLogEntriesSince(long alreadySeen, out long totalAdded)
    {
        lock (_sync)
        {
            totalAdded = _totalAdded;
            long fresh = _totalAdded - alreadySeen;
            if (fresh <= 0)
            {
                return Array.Empty<LogEntryDto>();
            }

            LogEntryDto[] all = _logEntries.ToArray();
            if (fresh >= all.Length)
            {
                return all;
            }

            LogEntryDto[] tail = new LogEntryDto[fresh];
            Array.Copy(all, all.Length - (int)fresh, tail, 0, (int)fresh);
            return tail;
        }
    }

    /// <summary>
    /// Returns a copy of the stored entries.
    /// </summary>
    /// <returns>
    /// The entries, oldest first.
    /// </returns>
    public IReadOnlyList<LogEntryDto> GetLogEntries()
    {
        return _logEntries.ToArray();
    }

    /// <summary>
    /// Removes all stored entries.
    /// </summary>
    public void Clear()
    {
        _logEntries.Clear();
    }
}

/// <summary>
/// A logger that adds every entry to an InMemoryLogProvider.
/// </summary>
public class InMemoryLogger : ILogger
{
    private readonly string _categoryName;
    private readonly InMemoryLogProvider _provider;

    /// <summary>
    /// Creates a logger.
    /// </summary>
    /// <param name="categoryName">
    /// The category name stored with each entry.
    /// </param>
    /// <param name="provider">
    /// The provider that receives the entries.
    /// </param>
    public InMemoryLogger(string categoryName, InMemoryLogProvider provider)
    {
        _categoryName = categoryName;
        _provider = provider;
    }

    /// <summary>
    /// Does not start a scope.
    /// </summary>
    /// <typeparam name="TState">
    /// The type of the scope state.
    /// </typeparam>
    /// <param name="state">
    /// The scope state, which is ignored.
    /// </param>
    /// <returns>
    /// Always null.
    /// </returns>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        return null;
    }

    /// <summary>
    /// Returns whether entries of a level are stored: the level is at or above the provider's
    /// <see cref="InMemoryLogProvider.MinimumLevel"/>, and is not <see cref="LogLevel.None"/>.
    /// </summary>
    /// <param name="logLevel">
    /// The log level.
    /// </param>
    /// <returns>
    /// True when entries of this level are stored.
    /// </returns>
    public bool IsEnabled(LogLevel logLevel)
    {
        return logLevel != LogLevel.None && logLevel >= _provider.MinimumLevel;
    }

    /// <summary>
    /// Formats the message and adds an entry with the current UTC time, level name, category, message and exception text to the provider.
    /// </summary>
    /// <typeparam name="TState">
    /// The type of the state.
    /// </typeparam>
    /// <param name="logLevel">
    /// The level of the entry.
    /// </param>
    /// <param name="eventId">
    /// The event id, which is not stored.
    /// </param>
    /// <param name="state">
    /// The state passed to the formatter.
    /// </param>
    /// <param name="exception">
    /// The exception to log, or null.
    /// </param>
    /// <param name="formatter">
    /// The function that builds the message text.
    /// </param>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var entry = new LogEntryDto
        {
            Timestamp = DateTime.UtcNow,
            Level = logLevel.ToString(),
            Category = _categoryName,
            Message = formatter(state, exception),
            Exception = exception?.ToString()
        };

        _provider.AddLogEntry(entry);
    }
}
