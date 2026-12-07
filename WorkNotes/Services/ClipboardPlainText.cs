using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace WorkNotes.Services
{
    /// <summary>
    /// Reads a text representation from a WPF clipboard data object without
    /// consulting or mutating the system Clipboard. Excel's primary text format
    /// is usually UnicodeText (TSV); CSV is an alternate format and fallback.
    /// Whitespace, tabs and line endings are preserved verbatim.
    /// </summary>
    internal static class ClipboardPlainText
    {
        internal static bool TryRead(IDataObject source, out string text)
        {
            text = string.Empty;
            foreach (var format in new[] {
                DataFormats.UnicodeText, DataFormats.Text,
                DataFormats.CommaSeparatedValue })
            {
                try
                {
                    if (source.GetDataPresent(format, autoConvert: true) &&
                        source.GetData(format, autoConvert: true) is string candidate &&
                        candidate.Length > 0)
                    {
                        text = candidate;
                        return true;
                    }
                }
                catch (COMException)
                {
                    // A clipboard owner may be busy; try the next text format.
                }
                catch (ExternalException)
                {
                    // A failing source format must not prevent text fallback.
                }
            }
            return false;
        }
    }
}
