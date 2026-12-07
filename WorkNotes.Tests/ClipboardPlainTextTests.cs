using System.Windows;
using WorkNotes.Services;

namespace WorkNotes.Tests;

public class ClipboardPlainTextTests
{
    [Fact]
    public void ExcelMultiCellClipboard_PrefersUnicodeTsvOverRichFormats() => Sta.Run(() =>
    {
        var payload = new DataObject();
        payload.SetData(DataFormats.Rtf, @"{\rtf1\\ansi meaningless rich content}");
        payload.SetData(DataFormats.Html, "<table><tr><td>hidden?</td></tr></table>");
        payload.SetData(DataFormats.CommaSeparatedValue, "Name,Value\r\nA,1");
        var expected = "Name\tValue\r\nA\t1\r\n";
        payload.SetData(DataFormats.UnicodeText, expected);

        Assert.True(ClipboardPlainText.TryRead(payload, out var actual));
        Assert.Equal(expected, actual);
    });

    [Fact]
    public void CsvOnlyClipboard_FallsBackToCsv() => Sta.Run(() =>
    {
        var payload = new DataObject();
        payload.SetData(DataFormats.CommaSeparatedValue, "one,two\r\n3,4");

        Assert.True(ClipboardPlainText.TryRead(payload, out var actual));
        Assert.Equal("one,two\r\n3,4", actual);
    });

    [Fact]
    public void LegacyTextClipboard_IsAccepted() => Sta.Run(() =>
    {
        var payload = new DataObject();
        payload.SetData(DataFormats.Text, "a\tb");

        Assert.True(ClipboardPlainText.TryRead(payload, out var actual));
        Assert.Equal("a\tb", actual);
    });

    [Fact]
    public void HtmlWithoutText_DoesNotInventEmptyPaste() => Sta.Run(() =>
    {
        var payload = new DataObject();
        payload.SetData(DataFormats.Html, "<table><tr><td>hello</td></tr></table>");
        Assert.False(ClipboardPlainText.TryRead(payload, out _));
    });
}
