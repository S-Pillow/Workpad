using System;
using ICSharpCode.AvalonEdit.Document;

namespace WorkNotes.Services
{
    /// <summary>
    /// Replaces only the changed source span using a single native AvalonEdit
    /// Undo/Redo transaction. Unchanged Markdown around the transformed text
    /// is not regenerated. The caller is responsible for editor-mode changes.
    /// </summary>
    internal static class SourceUndoReplacement
    {
        internal static int Replace(TextDocument document, string before, string after)
        {
            if (!string.Equals(document.Text, before, StringComparison.Ordinal))
                throw new InvalidOperationException("Source changed before the undoable edit.");
            var start = 0;
            var limit = Math.Min(before.Length, after.Length);
            while (start < limit && before[start] == after[start])
                start++;

            var oldEnd = before.Length;
            var newEnd = after.Length;
            while (oldEnd > start && newEnd > start &&
                   before[oldEnd - 1] == after[newEnd - 1])
            {
                oldEnd--;
                newEnd--;
            }

            if (start != oldEnd || start != newEnd)
                document.Replace(start, oldEnd - start, after.Substring(start, newEnd - start));
            return newEnd;
        }
    }
}
