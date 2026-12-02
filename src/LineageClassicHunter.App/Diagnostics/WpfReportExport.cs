using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace LineageClassicHunter.App.Diagnostics;

/// <summary>Default <see cref="IReportExport"/>: the WPF clipboard and the standard Save As dialog.</summary>
public sealed class WpfReportExport : IReportExport
{
    public bool CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (COMException)
        {
            return false; // The clipboard is held by another application.
        }
    }

    public string? SaveAs(string suggestedFileName, string text)
    {
        var dialog = new SaveFileDialog
        {
            FileName = suggestedFileName,
            DefaultExt = ".txt",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(Application.Current?.MainWindow) != true)
        {
            return null;
        }

        File.WriteAllText(dialog.FileName, text);
        return dialog.FileName;
    }
}
