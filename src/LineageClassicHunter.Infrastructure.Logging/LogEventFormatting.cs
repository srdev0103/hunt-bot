using System.Globalization;
using LineageClassicHunter.Abstractions.Monitoring;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace LineageClassicHunter.Infrastructure.Logging;

/// <summary>How log events are presented in the in-memory sinks (activity feed, error log).</summary>
internal static class LogEventFormatting
{
    public const string DefaultSource = "Application";

    private static readonly MessageTemplateTextFormatter MessageFormatter = new("{Message:lj}", CultureInfo.InvariantCulture);

    public static ActivityLevel MapLevel(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => ActivityLevel.Verbose,
        LogEventLevel.Debug => ActivityLevel.Debug,
        LogEventLevel.Information => ActivityLevel.Information,
        LogEventLevel.Warning => ActivityLevel.Warning,
        LogEventLevel.Error => ActivityLevel.Error,
        LogEventLevel.Fatal => ActivityLevel.Fatal,
        _ => ActivityLevel.Information,
    };

    /// <summary>The last segment of the source context (the class name), or <see cref="DefaultSource"/>.</summary>
    public static string Source(LogEvent logEvent)
    {
        if (logEvent.Properties.TryGetValue(Constants.SourceContextPropertyName, out var value)
            && value is ScalarValue { Value: string context }
            && !string.IsNullOrWhiteSpace(context))
        {
            var lastDot = context.LastIndexOf('.');
            return lastDot >= 0 && lastDot < context.Length - 1 ? context[(lastDot + 1)..] : context;
        }

        return DefaultSource;
    }

    /// <summary>The rendered message, without the exception.</summary>
    public static string Message(LogEvent logEvent)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        MessageFormatter.Format(logEvent, writer);
        return writer.ToString();
    }
}
