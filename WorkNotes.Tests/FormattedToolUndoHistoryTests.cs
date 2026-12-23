using ICSharpCode.AvalonEdit.Document;
using WorkNotes.Services;

namespace WorkNotes.Tests;

public class FormattedToolUndoHistoryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SanitizeAndUnsanitize_UndoRedo_KeepMarkdownAndTabs(bool sanitize)
    {
        const string live = "# Note\r\nhttps://evil.example.com/path\t**retain**\r\n";
        const string defanged = "# Note\r\nhXXps://evil[.]example[.]com/path\t**retain**\r\n";
        var before = sanitize ? live : defanged;
        var after = sanitize ? defanged : live;

        var doc = new TextDocument(before);
        var history = new FormattedToolUndoHistory(doc);
        SourceUndoReplacement.Replace(doc, before, after);
        history.Record(before, after);
        Assert.Equal(after, doc.Text);
        Assert.True(history.TryUndo());
        Assert.Equal(before, doc.Text);
        Assert.True(history.TryRedo());
        Assert.Equal(after, doc.Text);
    }

    [Fact]
    public void TwoCommandsUndoAndRedoSeparatelyWithoutSourceSwitch()
    {
        const string before = "https://one.example and https://two.example";
        const string first = "hXXps://one[.]example and https://two.example";
        const string second = "hXXps://one[.]example and hXXps://two[.]example";
        var doc = new TextDocument(before);
        var history = new FormattedToolUndoHistory(doc);
        SourceUndoReplacement.Replace(doc, before, first);
        history.Record(before, first);
        SourceUndoReplacement.Replace(doc, first, second);
        history.Record(first, second);
        Assert.True(history.TryUndo());
        Assert.Equal(first, doc.Text);
        Assert.True(history.TryUndo());
        Assert.Equal(before, doc.Text);
        Assert.True(history.TryRedo());
        Assert.Equal(first, doc.Text);
        Assert.True(history.TryRedo());
        Assert.Equal(second, doc.Text);
    }

    [Fact]
    public void LaterEditsInvalidateToolHistoryRatherThanUndoWrongAction()
    {
        var doc = new TextDocument("https://example.com");
        var history = new FormattedToolUndoHistory(doc);
        SourceUndoReplacement.Replace(doc, doc.Text, "hXXps://example[.]com");
        history.Record("https://example.com", "hXXps://example[.]com");
        doc.Insert(doc.TextLength, " new typing");
        history.Clear();
        Assert.False(history.TryUndo());
        Assert.Equal("hXXps://example[.]com new typing", doc.Text);
        Assert.True(doc.UndoStack.CanUndo);
    }

    [Fact]
    public void GuardRejectsUnexpectedNativeUndoStackTop()
    {
        const string before = "https://example.com";
        const string after = "hXXps://example[.]com";
        var doc = new TextDocument(before);
        var history = new FormattedToolUndoHistory(doc);
        SourceUndoReplacement.Replace(doc, before, after);
        history.Record(before, after);
        // An intervening native transaction is not allowed to be mistaken for
        // the URL tool operation, even if the same visible text remains.
        doc.Insert(doc.TextLength, "!");
        doc.Remove(doc.TextLength - 1, 1);
        Assert.False(history.TryUndo());
        Assert.Equal(after, doc.Text);
    }
}
