using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using WorkNotes.Controls;
using WorkNotes.Models;
using WorkNotes.Services;

namespace WorkNotes.Tests;

public class FormattedSanitizeUndoTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FormattedSelection_SanitizeOrUnsanitize_OneSourceUndoAndRedo(bool sanitize) => Sta.Run(() =>
    {
        const string live = "Visit https://evil.example.com/path now";
        const string defanged = "Visit hXXps://evil[.]example[.]com/path now";
        var original = sanitize ? live : defanged;

        var editor = new EditorControl { Document = new Document { Content = original } };
        editor.ViewMode = EditorViewMode.Formatted;
        var window = new Window
        {
            Content = editor, Width = 520, Height = 240, Left = -20000,
            Top = -20000, ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            var rich = editor.GetFormattedEditorControl();
            Assert.NotNull(rich);
            var paragraph = rich.Document.Blocks.OfType<Paragraph>().Single();
            rich.Selection.Select(paragraph.ContentStart, paragraph.ContentEnd);
            Assert.True(editor.TryGetFormattedSelection(out var selected));
            var outcome = TextTransformService.Apply(selected, 0, selected.Length,
                sanitize ? UrlToolsService.Sanitize : UrlToolsService.Unsanitize);
            Assert.True(outcome.Success);
            Assert.False(outcome.NoChange);
            Assert.False(editor.FormattedSelectionCrossesStructure());

            var before = editor.GetText();
            Assert.Equal(original, before);
            editor.ReplaceFormattedSelection(outcome.Replacement);
            editor.CommitFormattedSelectionToSourceUndo(before);
            editor.ViewMode = EditorViewMode.Source;

            var after = editor.GetText();
            Assert.NotEqual(before, after);
            Assert.Contains(sanitize ? "hXXps://" : "https://", after);
            Assert.True(editor.Editor.CanUndo);

            editor.Editor.Undo();
            Assert.Equal(before, editor.GetText());
            Assert.True(editor.Editor.CanRedo);

            editor.Editor.Redo();
            Assert.Equal(after, editor.GetText());
        }
        finally
        {
            window.Close();
        }
    });
}
