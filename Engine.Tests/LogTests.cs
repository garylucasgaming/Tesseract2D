using System.Collections.Generic;
using System.IO;
using Engine.Core.Utilities;
using Xunit;

namespace Engine.Tests;

public class LogTests
{
    [Fact]
    public void OnLogMessageStillFiresOncePerCallWithLegacyFormattedMessage()
    {
        var messages = new List<string>();
        Log.OnLogMessage += Capture;
        try
        {
            Log.Info("hello engine");
        }
        finally
        {
            Log.OnLogMessage -= Capture;
        }

        Assert.Single(messages);
        Assert.Matches(@"^\[\d{2}:\d{2}:\d{2}\] \[INFO\] hello engine$", messages[0]);

        void Capture(LogSeverity severity, string message) => messages.Add(message);
    }

    [Fact]
    public void OnLogEntryFiresOncePerCallAndPreservesStructuredFields()
    {
        var entries = new List<LogEntry>();
        Log.OnLogEntry += Capture;
        try
        {
            var data = new Dictionary<string, object?> { ["key"] = "value" };
            Log.Info("hello engine", source: "tests.source", category: "tests.category", data: data);
        }
        finally
        {
            Log.OnLogEntry -= Capture;
        }

        Assert.Single(entries);
        var entry = entries[0];
        Assert.Equal(LogSeverity.Info, entry.Severity);
        Assert.Equal("tests.source", entry.Source);
        Assert.Equal("tests.category", entry.Category);
        Assert.Equal("hello engine", entry.Message);
        Assert.NotEqual(default, entry.Timestamp);
        Assert.NotNull(entry.Data);
        var entryData = entry.Data!;
        Assert.Equal("value", entryData["key"]);

        void Capture(LogEntry logEntry) => entries.Add(logEntry);
    }

    [Fact]
    public void PrintSeverityIsPreservedInLegacyEventAndLogEntry()
    {
        var legacy = new List<(LogSeverity Severity, string Message)>();
        var entries = new List<LogEntry>();
        Log.OnLogMessage += CaptureLegacy;
        Log.OnLogEntry += CaptureEntry;
        try
        {
            Log.Print("plain message");
        }
        finally
        {
            Log.OnLogMessage -= CaptureLegacy;
            Log.OnLogEntry -= CaptureEntry;
        }

        Assert.Single(legacy);
        var legacyEntry = legacy[0];
        Assert.Equal(LogSeverity.Print, legacyEntry.Severity);
        Assert.Matches(@"^\[\d{2}:\d{2}:\d{2}\] plain message$", legacyEntry.Message);

        var entry = entries[0];
        Assert.Equal(LogSeverity.Print, entry.Severity);
        Assert.Equal("plain message", entry.Message);

        void CaptureLegacy(LogSeverity severity, string message) => legacy.Add((severity, message));
        void CaptureEntry(LogEntry logEntry) => entries.Add(logEntry);
    }

    [Fact]
    public void ThrowingLogEntrySubscriberDoesNotSuppressLegacyLogOrThrow()
    {
        var messages = new List<string>();
        Log.OnLogMessage += Capture;
        Log.OnLogEntry += ThrowingCapture;
        try
        {
            Log.Info("hello engine");
        }
        finally
        {
            Log.OnLogMessage -= Capture;
            Log.OnLogEntry -= ThrowingCapture;
        }

        Assert.Single(messages);
        Assert.Matches(@"^\[\d{2}:\d{2}:\d{2}\] \[INFO\] hello engine$", messages[0]);

        void Capture(LogSeverity severity, string message) => messages.Add(message);
        void ThrowingCapture(LogEntry entry) => throw new InvalidOperationException("structured listener failed");
    }

    [Fact]
    public void LogDoesNotCaptureOrRedirectConsoleOutput()
    {
        var outWriter = new StringWriter();
        var errorWriter = new StringWriter();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        try
        {
            Console.SetOut(outWriter);
            Console.SetError(errorWriter);
            Log.Info("console info");
            Log.Warning("console warning");
            Log.Error("console error");
            Log.Print("console print");
            Assert.Empty(outWriter.ToString());
            Assert.Empty(errorWriter.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }
}
