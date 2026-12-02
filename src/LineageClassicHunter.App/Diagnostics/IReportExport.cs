namespace LineageClassicHunter.App.Diagnostics;

/// <summary>Hands a diagnostic report to the user (abstracted so the view model is testable without WPF).</summary>
public interface IReportExport
{
    /// <summary>Copies <paramref name="text"/> to the clipboard; returns false when the clipboard is unavailable.</summary>
    bool CopyToClipboard(string text);

    /// <summary>Asks for a file and saves <paramref name="text"/> to it; returns the path, or null when cancelled.</summary>
    /// <exception cref="System.IO.IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be written.</exception>
    string? SaveAs(string suggestedFileName, string text);
}
