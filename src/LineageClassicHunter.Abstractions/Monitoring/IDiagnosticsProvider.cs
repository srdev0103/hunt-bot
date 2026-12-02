using System.Text;

namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>One line of a diagnostic report.</summary>
public sealed record DiagnosticEntry(string Key, string Value);

/// <summary>One section of a diagnostic report, e.g. "Environment".</summary>
public sealed record DiagnosticSection(string Title, IReadOnlyList<DiagnosticEntry> Entries);

/// <summary>A point-in-time diagnostic report of the application (for troubleshooting and support).</summary>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="Sections">The report's sections, in order.</param>
public sealed record DiagnosticReport(DateTimeOffset CreatedAt, IReadOnlyList<DiagnosticSection> Sections)
{
    /// <summary>Plain-text rendering: a title line, then one "key: value" line per entry, sections separated by a blank line.</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        text.Append("Lineage Classic Hunter diagnostic report, ")
            .AppendLine(CreatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture));
        foreach (var section in Sections)
        {
            text.AppendLine().Append("== ").Append(section.Title).AppendLine(" ==");
            var width = section.Entries.Count == 0 ? 0 : section.Entries.Max(e => e.Key.Length);
            foreach (var entry in section.Entries)
            {
                text.Append(entry.Key.PadRight(width)).Append(" : ").AppendLine(entry.Value);
            }
        }

        return text.ToString();
    }
}

/// <summary>
/// Module 10 (Logging &amp; Monitoring), Diagnostic Information: builds a report of the application, environment, game
/// connection, configuration summary, module health, performance, errors, statistics and recent activity.
/// </summary>
/// <remarks>The report contains no secrets; paths under the user profile are shortened to environment-variable form.</remarks>
public interface IDiagnosticsProvider
{
    DiagnosticReport Create();
}
