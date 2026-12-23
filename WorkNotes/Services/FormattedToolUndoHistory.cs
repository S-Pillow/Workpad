using System;
using System.Collections.Generic;
using ICSharpCode.AvalonEdit.Document;

namespace WorkNotes.Services
{
    /// <summary>
    /// Small bridge for URL tool Undo/Redo while Formatted view stays active.
    /// WPF FlowDocument rebuilds destroy RichTextBox undo history; the canonical
    /// AvalonEdit document contains the actual tool transactions. Each entry
    /// keeps only the changed span, not a second copy of a large Markdown file.
    /// </summary>
    internal sealed class FormattedToolUndoHistory
    {
        private const int MaxHistory = 32;
        private readonly TextDocument _document;
        private readonly List<Edit> _edits = new();
        private int _position;

        private sealed record Edit(int Start, string Before, string After,
            int BeforeLength, int AfterLength);

        internal FormattedToolUndoHistory(TextDocument document) => _document = document;

        internal void Clear()
        {
            _edits.Clear();
            _position = 0;
        }

        internal void Record(string before, string after)
        {
            if (!string.Equals(_document.Text, after, StringComparison.Ordinal))
                throw new InvalidOperationException("Source changed during URL tool transaction.");
            if (string.Equals(before, after, StringComparison.Ordinal))
                return;

            int prefix = 0, limit = Math.Min(before.Length, after.Length);
            while (prefix < limit && before[prefix] == after[prefix])
                prefix++;
            int oldEnd = before.Length, newEnd = after.Length;
            while (oldEnd > prefix && newEnd > prefix &&
                   before[oldEnd - 1] == after[newEnd - 1])
            {
                oldEnd--;
                newEnd--;
            }

            if (_position < _edits.Count)
                _edits.RemoveRange(_position, _edits.Count - _position);
            _edits.Add(new Edit(prefix,
                before.Substring(prefix, oldEnd - prefix),
                after.Substring(prefix, newEnd - prefix),
                before.Length, after.Length));
            if (_edits.Count > MaxHistory)
                _edits.RemoveAt(0);
            _position = _edits.Count;
        }

        internal bool TryUndo()
        {
            if (_position == 0 || !_document.UndoStack.CanUndo)
                return false;
            var edit = _edits[_position - 1];
            if (!Matches(edit, applied: true))
            {
                Clear();
                return false;
            }
            _document.UndoStack.Undo();
            if (!Matches(edit, applied: false))
            {
                // The top native transaction wasn't this tool edit. Restore
                // the caller's content instead of incorrectly claiming Undo.
                if (_document.UndoStack.CanRedo)
                    _document.UndoStack.Redo();
                Clear();
                return false;
            }
            _position--;
            return true;
        }

        internal bool TryRedo()
        {
            if (_position >= _edits.Count || !_document.UndoStack.CanRedo)
                return false;
            var edit = _edits[_position];
            if (!Matches(edit, applied: false))
            {
                Clear();
                return false;
            }
            _document.UndoStack.Redo();
            if (!Matches(edit, applied: true))
            {
                if (_document.UndoStack.CanUndo)
                    _document.UndoStack.Undo();
                Clear();
                return false;
            }
            _position++;
            return true;
        }

        private bool Matches(Edit edit, bool applied)
        {
            var text = applied ? edit.After : edit.Before;
            var length = applied ? edit.AfterLength : edit.BeforeLength;
            return _document.TextLength == length &&
                   edit.Start <= length - text.Length &&
                   string.Equals(_document.GetText(edit.Start, text.Length), text,
                       StringComparison.Ordinal);
        }
    }
}
