using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using WorkNotes.Models;
using WorkNotes.Services;

namespace WorkNotes.Controls
{
    /// <summary>
    /// Dual-representation editor: Source (Markdown) and Formatted (Rich Text) views.
    /// Call <see cref="Cleanup"/> when the hosting tab is closed to stop timers
    /// and unsubscribe events, preventing CPU and memory leaks.
    /// </summary>
    public partial class EditorControl : UserControl
    {
        private Document? _document;
        private bool _isReadOnly;
        private bool _isLoading;
        private bool _isSyncing;

        /// <summary>True while the editor applies its own internal updates
        /// (document load, parse, debounced sync, view rebuild). Change
        /// notifications fired under this flag are programmatic, not typing.</summary>
        public bool IsProgrammaticUpdate => _isLoading || _isSyncing;
        private EditorViewMode _viewMode = EditorViewMode.Formatted;
        private MarkdownParser? _markdownParser;
        private MarkdownSerializer? _markdownSerializer;
        private LinkDetector? _linkDetector;
        private LinkNavigationService? _linkNavigationService;
        private SpellCheckService? _spellCheckService;
        private SpellCheckMarkerService? _spellCheckMarkerService;
        private SpellCheckBackgroundRenderer? _spellCheckRenderer;
        private BionicReadingTransformer? _bionicTransformer;
        private string? _lastFormattedMarkdown; // Track original markdown before bionic is applied
        private System.Windows.Threading.DispatcherTimer? _linkDetectionTimer;
        private System.Windows.Threading.DispatcherTimer? _formattedLinkDetectionTimer;
        private System.Windows.Threading.DispatcherTimer? _spellCheckTimer;
        private System.Windows.Threading.DispatcherTimer? _bionicRefreshTimer;
        private System.Windows.Threading.DispatcherTimer? _formattedSyncTimer;
        private bool _formattedSyncPending;
        private FormattedToolUndoHistory? _formattedToolUndoHistory;
        private bool _performingTechnicalToolEdit;

        public EditorControl()
        {
            InitializeComponent();

            // Initialize link navigation service
            _linkNavigationService = new LinkNavigationService(
                () => App.Settings.ConfirmBeforeOpeningLinks,
                (value) =>
                {
                    App.Settings.ConfirmBeforeOpeningLinks = value;
                    App.Settings.Save();
                });

            // Initialize spell check service
            try
            {
                System.Diagnostics.Debug.WriteLine("Initializing SpellCheckService...");
                _spellCheckService = App.SpellCheckService ?? throw new Exception("SpellCheckService not initialized");
                _spellCheckMarkerService = new SpellCheckMarkerService(SourceEditor.Document);
                _spellCheckRenderer = new SpellCheckBackgroundRenderer(_spellCheckMarkerService);
                SourceEditor.TextArea.TextView.BackgroundRenderers.Add(_spellCheckRenderer);
                System.Diagnostics.Debug.WriteLine("SpellCheckService initialized successfully");
            }
            catch (Exception ex)
            {
                // Spell check failed to initialize - non-critical, continue without it
                System.Diagnostics.Debug.WriteLine($"Spell check initialization failed: {ex}");
                MessageBox.Show($"Spell check failed to initialize: {ex.Message}\n\nThe app will continue without spell checking.", 
                    "Spell Check Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            // Initialize services
            var linkBrush = TryFindResource("App.Accent") as SolidColorBrush ?? Brushes.Blue;
            _markdownParser = new MarkdownParser(
                linkBrush, 
                HandleLinkClick,
                () => App.Settings.EnableAutoLinkDetection,
                () => App.Settings.EnableBionicReading,
                () => App.Settings.BionicStrength,
                getBaseFontSize: () => App.Settings.FontSize);
            _markdownSerializer = new MarkdownSerializer();
            _linkDetector = new LinkDetector(linkBrush);

            // Initialize Bionic Reading transformer
            _bionicTransformer = new BionicReadingTransformer(
                () => App.Settings.EnableBionicReading,
                () => App.Settings.BionicStrength);
            SourceEditor.TextArea.TextView.LineTransformers.Add(_bionicTransformer);

            // Hook up source editor events
            SourceEditor.TextChanged += SourceEditor_TextChanged;
            SourceEditor.Options.EnableRectangularSelection = true;
            SourceEditor.Options.EnableTextDragDrop = true;
            SourceEditor.Options.ShowTabs = true;
            SourceEditor.Options.ShowSpaces = false;

            // Link detection timer for source view (throttled)
            _linkDetectionTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(300)
            };
            _linkDetectionTimer.Tick += (s, e) =>
            {
                _linkDetectionTimer.Stop();
                ApplyLinkDetection();
            };

            // Link detection timer for formatted view (throttled)
            _formattedLinkDetectionTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _formattedLinkDetectionTimer.Tick += (s, e) =>
            {
                _formattedLinkDetectionTimer.Stop();
                DetectAndLinkifyBareUrls();
            };

            // Bionic re-application timer. Typing in Formatted view while Bionic Reading is on
            // leaves newly typed words unstyled until the user pauses; re-styling on every
            // keystroke would rebuild the FlowDocument mid-word and fight the caret.
            _bionicRefreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(650)
            };
            _bionicRefreshTimer.Tick += (s, e) =>
            {
                _bionicRefreshTimer.Stop();
                ReapplyBionicPreservingCaret();
            };

            // Spell check timer (throttled)
            _spellCheckTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1000)
            };
            _spellCheckTimer.Tick += (s, e) =>
            {
                _spellCheckTimer.Stop();
                RunSpellCheck();
            };

            // Formatted -> source sync timer. Serializing the whole FlowDocument
            // on every keystroke is the WP-01 hot path; instead edits mark a
            // pending flag and flush after a short idle pause, or immediately
            // through FlushFormattedSync from the authoritative boundary.
            _formattedSyncTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(400)
            };
            _formattedSyncTimer.Tick += (s, e) =>
            {
                _formattedSyncTimer.Stop();
                FlushFormattedSync();
            };

            // Mouse events for Ctrl+Click
            SourceEditor.PreviewMouseLeftButtonDown += SourceEditor_PreviewMouseLeftButtonDown;
            SourceEditor.PreviewMouseRightButtonDown += SourceEditor_PreviewMouseRightButtonDown;
            FormattedEditor.PreviewMouseRightButtonDown += FormattedEditor_PreviewMouseRightButtonDown;
            
            // Context menu
            SourceEditor.ContextMenuOpening += SourceEditor_ContextMenuOpening;
            FormattedEditor.ContextMenuOpening += FormattedEditor_ContextMenuOpening;

            // Hook up formatted editor events
            FormattedEditor.TextChanged += FormattedEditor_TextChanged;
            FormattedEditor.Document.PagePadding = new Thickness(0);
            
            // Set spell check based on settings
            UpdateSpellCheckSettings();

            // Apply font settings
            ApplyFontSettings();

            // Update formatted editor read-only state based on bionic
            UpdateFormattedEditorState();

            // The writing surface never shows a tooltip. Cancelling ToolTipOpening here stops
            // any tooltip declared further up the tree (e.g. on the hosting tab) from surfacing
            // as a stray bubble over the text while the user moves the mouse through the page.
            SourceEditor.AddHandler(ToolTipService.ToolTipOpeningEvent,
                new ToolTipEventHandler(SuppressToolTip), true);
            FormattedEditor.AddHandler(ToolTipService.ToolTipOpeningEvent,
                new ToolTipEventHandler(SuppressToolTip), true);

            // Custom copy handling
            SourceEditor.PreviewKeyDown += Editor_PreviewKeyDown;
            FormattedEditor.PreviewKeyDown += Editor_PreviewKeyDown;

            // WP-17: pasting into a code block or table cell must not split it.
            DataObject.AddPastingHandler(FormattedEditor, FormattedEditor_Pasting);

            // Apply theme colors on load
            ApplySelectionColors();
            this.Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ApplySelectionColors();
        }

        private void ApplySelectionColors()
        {
            if (TryFindResource("App.EditorSelection") is SolidColorBrush selectionBrush)
            {
                SourceEditor.TextArea.SelectionBrush = selectionBrush;
            }

            if (TryFindResource("App.EditorSelectionBorder") is SolidColorBrush selectionBorderBrush)
            {
                SourceEditor.TextArea.SelectionBorder = new Pen(selectionBorderBrush, 1);
            }
        }

        /// <summary>
        /// Gets the underlying source editor (for compatibility).
        /// </summary>
        public TextEditor Editor => SourceEditor;

        /// <summary>
        /// The canonical source document. Always kept current — formatted edits
        /// sync into it on every keystroke — so its version and immutable
        /// snapshots reflect the full buffer in both view modes.
        /// </summary>
        public TextDocument? SourceTextDocument => SourceEditor?.Document;

        /// <summary>
        /// Immutable, thread-safe snapshot of the canonical buffer — the
        /// documented exception to TextDocument's thread affinity, so the
        /// caller may hand it to a background writer while editing continues.
        /// </summary>
        public ITextSource? CreateSourceSnapshot() => SourceEditor?.Document?.CreateSnapshot();

        /// <summary>
        /// Gets or sets the current document.
        /// </summary>
        public Document? Document
        {
            get => _document;
            set
            {
                if (_document != value)
                {
                    _document = value;
                    LoadDocumentIntoEditor();
                }
            }
        }

        /// <summary>
        /// Gets or sets the current view mode.
        /// </summary>
        public EditorViewMode ViewMode
        {
            get => _viewMode;
            set
            {
                if (_viewMode != value)
                {
                    _formattedToolUndoHistory?.Clear();
                    _viewMode = value;
                    SwitchViewMode();
                }
            }
        }

        /// <summary>
        /// Refreshes the formatted view (used when settings change).
        /// </summary>
        public void RefreshFormattedView()
        {
            FlushFormattedSync();
            if (_viewMode == EditorViewMode.Formatted && _markdownParser != null)
            {
                // CRITICAL: Always use SourceEditor.Text as canonical source, not FormattedEditor.Document
                // FormattedEditor.Document may contain bionic-modified content with bolded prefixes
                var markdownText = SourceEditor.Text;
                _lastFormattedMarkdown = markdownText; // Store original before bionic
                var flowDoc = _markdownParser.ParseToFlowDocument(markdownText);
                
                // Apply bionic reading if enabled
                if (App.Settings.EnableBionicReading)
                {
                    BionicReadingProcessor.ApplyBionicReading(flowDoc, App.Settings.BionicStrength);
                }
                
                _isSyncing = true;
                FormattedEditor.Document = flowDoc;
                _isSyncing = false;
            }
        }

        private void LoadDocumentIntoEditor()
        {
            if (_document == null)
            {
                _isLoading = true;
                SourceEditor.Document = new TextDocument();
                FormattedEditor.Document.Blocks.Clear();
                _isLoading = false;
                return;
            }

            var wasDirty = _document.IsDirty;
            _isLoading = true;

            // Load into source editor
            SourceEditor.Document = new TextDocument(_document.Content);
            _formattedToolUndoHistory = new FormattedToolUndoHistory(SourceEditor.Document);

            // Rebuild SpellCheckMarkerService for the new document.
            // The old service holds a reference to the previous TextDocument,
            // so GetWordAtOffset / AddMarker would read stale data.
            RebuildSpellCheckMarkerService();

            // Load into formatted editor once; SwitchViewMode must not
            // immediately build a second identical FlowDocument.
            var formattedLoaded = false;
            if (_markdownParser != null)
            {
                _lastFormattedMarkdown = _document.Content; // Store original before bionic
                var flowDoc = _markdownParser.ParseToFlowDocument(_document.Content);
                
                // Apply bionic reading if enabled
                if (App.Settings.EnableBionicReading)
                {
                    BionicReadingProcessor.ApplyBionicReading(flowDoc, App.Settings.BionicStrength);
                }
                
                FormattedEditor.Document = flowDoc;
                formattedLoaded = true;
            }

            _isLoading = false;
            _document.IsDirty = wasDirty;

            // Show correct editor, reusing the already-rendered formatted
            // document rather than reparsing every heading, list and table.
            SwitchViewMode(formattedAlreadyLoaded: formattedLoaded);

            // Update empty state placeholder
            UpdateEmptyStatePlaceholder();

            // Run spell check on newly loaded content so suggestions are
            // available immediately (not only after the user types).
            if (App.Settings.EnableSpellCheck)
            {
                _spellCheckTimer?.Stop();
                _spellCheckTimer?.Start();
            }
        }

        /// <summary>
        /// Rebuilds the SpellCheckMarkerService and renderer after the SourceEditor.Document
        /// has been replaced (e.g. on file open). This ensures the marker service tracks
        /// offsets against the current document, not a stale one.
        /// </summary>
        private void RebuildSpellCheckMarkerService()
        {
            if (_spellCheckService == null)
                return;

            try
            {
                // Remove old renderer if present
                if (_spellCheckRenderer != null)
                {
                    SourceEditor.TextArea.TextView.BackgroundRenderers.Remove(_spellCheckRenderer);
                }

                // Create new service and renderer pointing at the current document
                _spellCheckMarkerService = new SpellCheckMarkerService(SourceEditor.Document);
                _spellCheckRenderer = new SpellCheckBackgroundRenderer(_spellCheckMarkerService);
                SourceEditor.TextArea.TextView.BackgroundRenderers.Add(_spellCheckRenderer);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"RebuildSpellCheckMarkerService error: {ex.Message}");
            }
        }

        private void SwitchViewMode(bool formattedAlreadyLoaded = false)
        {
            if (_isSyncing) return;

            // Serialized edits may still sit in the debounce window — flush
            // before anything below reads SourceEditor.Text as canonical.
            FlushFormattedSync();
            _isSyncing = true;

            if (_viewMode == EditorViewMode.Formatted)
            {
                // Parse on an actual Source->Formatted switch; a document
                // load has already rendered this exact source once.
                if (_markdownParser != null && !_isLoading && !formattedAlreadyLoaded)
                {
                    var markdownText = SourceEditor.Text;
                    _lastFormattedMarkdown = markdownText; // Store original before bionic
                    var flowDoc = _markdownParser.ParseToFlowDocument(markdownText);
                    
                    // Apply bionic reading if enabled
                    if (App.Settings.EnableBionicReading)
                    {
                        BionicReadingProcessor.ApplyBionicReading(flowDoc, App.Settings.BionicStrength);
                    }
                    
                    FormattedEditor.Document = flowDoc;
                }

                // Remove link detector from source
                var existing = SourceEditor.TextArea.TextView.LineTransformers.OfType<LinkDetector>().FirstOrDefault();
                if (existing != null)
                {
                    SourceEditor.TextArea.TextView.LineTransformers.Remove(existing);
                }

                // Update read-only state
                UpdateFormattedEditorState();

                SourceEditor.Visibility = Visibility.Collapsed;
                FormattedEditor.Visibility = Visibility.Visible;
                FormattedEditor.Focus();
                UpdateEmptyStatePlaceholder();
            }
            else
            {
                // Preserve the pane's read-only state across representation changes.
                SourceEditor.IsReadOnly = _isReadOnly;
                
                // Flush the debounced formatted->source sync so the source view
                // shows the complete latest edit, not pre-idle-timer content.
                FlushFormattedSync();

                // Apply link detection to source
                ApplyLinkDetection();

                FormattedEditor.Visibility = Visibility.Collapsed;
                SourceEditor.Visibility = Visibility.Visible;
                SourceEditor.Focus();
                UpdateEmptyStatePlaceholder();
            }

            _isSyncing = false;
        }

        /// <summary>
        /// Synchronizes the editor content to the in-memory document without writing to disk.
        /// </summary>
        /// <summary>
        /// The single authoritative formatted->source flush. Every consumer of
        /// canonical content — save, view switch, recovery capture, transforms,
        /// compare, split lifecycle — reaches SourceEditor text through this
        /// boundary (via <see cref="SyncToDocument"/> or <see cref="GetText"/>).
        /// Runs the pending debounced sync immediately; a no-op when nothing
        /// changed or the editor is in Source view.
        /// </summary>
        public void FlushFormattedSync()
        {
            // No view-mode check: the pending flag means the hidden-but-intact
            // FlowDocument still holds edits the source text doesn't. Checking
            // _viewMode here dropped edits on a quick Formatted->Source switch
            // (the property is assigned before SwitchViewMode runs the flush).
            if (!_formattedSyncPending || _markdownSerializer == null || _document == null)
                return;

            _formattedSyncPending = false;
            _formattedSyncTimer?.Stop();

            // Bionic-tagged runs serialize to the author's markup (see BionicRunMarker),
            // so the formatted view is a safe source even while Bionic Reading is on.
            var markdownText = _markdownSerializer.SerializeToMarkdown(FormattedEditor.Document);
            // Unedited blocks serialize verbatim, so an edit that was undone
            // yields the identical text — don't reset Source undo for nothing.
            if (string.Equals(markdownText, SourceEditor.Text, StringComparison.Ordinal))
                return;
            _isSyncing = true;
            SourceEditor.Text = markdownText;
            _isSyncing = false;
        }

        public void SyncToDocument()
        {
            if (_document != null)
            {
                FlushFormattedSync();

                // SourceEditor is the canonical representation in both modes.
                _document.Content = SourceEditor.Text;
            }
        }

        /// <summary>
        /// Synchronizes the editor and explicitly persists the document to disk.
        /// </summary>
        public void SaveToDocument()
        {
            if (_document == null)
                return;

            SyncToDocument();
            _document.Save(_document.Content);
        }

        /// <summary>Re-loads the editor surface from the bound Document.</summary>
        public void ReloadDocument() => LoadDocumentIntoEditor();

        /// <summary>
        /// Gets the current editor content as markdown.
        /// </summary>
        public string GetText()
        {
            // Always return from SourceEditor (canonical source of truth) —
            // flush any pending formatted edits first so callers never read
            // pre-debounce content.
            FlushFormattedSync();
            return SourceEditor.Text;
        }

        /// <summary>
        /// Gets the number of navigable lines in the active representation.
        /// </summary>
        public int GetLineCount()
        {
            if (_viewMode == EditorViewMode.Source)
                return Math.Max(1, SourceEditor.Document?.LineCount ?? 1);

            return Math.Max(1, FlowBlocks.Paragraphs(FormattedEditor.Document).Count());
        }

        /// <summary>
        /// Moves the caret to a one-based line number and brings it into view.
        /// </summary>
        public void GoToLine(int lineNumber)
        {
            lineNumber = Math.Clamp(lineNumber, 1, GetLineCount());

            if (_viewMode == EditorViewMode.Source)
            {
                var line = SourceEditor.Document.GetLineByNumber(lineNumber);
                SourceEditor.CaretOffset = line.Offset;
                SourceEditor.ScrollToLine(lineNumber);
                SourceEditor.Focus();
                return;
            }

            var paragraph = FlowBlocks.Paragraphs(FormattedEditor.Document)
                .Skip(lineNumber - 1)
                .FirstOrDefault();
            if (paragraph != null)
            {
                FormattedEditor.CaretPosition = paragraph.ContentStart;
                FormattedEditor.Focus();
                paragraph.BringIntoView();
            }
        }

        /// <summary>
        /// Raised when a technical-tools context-menu action is chosen.
        /// The string is the action id (sanitize/unsanitize/domains/validatexml/...).
        /// </summary>
        public event Action<string>? TechnicalCommandRequested;

        /// <summary>
        /// Selection range over the canonical source text. In formatted mode
        /// there is no source selection, so callers fall back to the document.
        /// </summary>
        public (int Start, int Length) GetSelectionRange()
        {
            if (_viewMode == EditorViewMode.Source)
                return (SourceEditor.SelectionStart, SourceEditor.SelectionLength);
            return (0, 0);
        }

        /// <summary>
        /// Gets the Formatted view's selection as plain text. Source offsets can't
        /// represent a FlowDocument selection, so Formatted transforms take this
        /// path and replace the selection in place.
        /// </summary>
        public bool TryGetFormattedSelection(out string selectedText)
        {
            selectedText = string.Empty;
            if (_viewMode != EditorViewMode.Formatted || FormattedEditor.Selection.IsEmpty)
                return false;
            selectedText = FormattedEditor.Selection.Text;
            return !string.IsNullOrEmpty(selectedText);
        }

        /// <summary>
        /// Commits a finished Formatted selection transformation into the
        /// canonical AvalonEdit source as ONE native undo step. A URL transform
        /// can trigger Formatted linkification, which replaces the WPF document
        /// and loses its RichTextBox undo history. Do not use WPF undo for tools.
        /// The caller must immediately switch the pane to Source view.
        /// </summary>
        public void CommitFormattedSelectionToSourceUndo(string sourceBefore)
        {
            if (_viewMode != EditorViewMode.Formatted || _markdownSerializer == null)
                throw new InvalidOperationException("Expected an active Formatted editor.");
            if (!string.Equals(SourceEditor.Text, sourceBefore, StringComparison.Ordinal))
                throw new InvalidOperationException("Canonical source changed during the transformation.");

            var sourceAfter = _markdownSerializer.SerializeToMarkdown(FormattedEditor.Document);

            // Cancel deferred serialization/rebuild of this same edit BEFORE
            // writing to canonical source; otherwise a timer can overwrite an
            // undo or redo with stale Formatted content.
            _formattedSyncPending = false;
            _formattedSyncTimer?.Stop();
            _formattedLinkDetectionTimer?.Stop();
            _bionicRefreshTimer?.Stop();
            _lastFormattedMarkdown = sourceAfter;

            // One narrow diff: preserve the rest of the Markdown byte-for-byte
            // and retain the native AvalonEdit undo stack.
            var caretAfter = SourceUndoReplacement.Replace(SourceEditor.Document, sourceBefore, sourceAfter);
            SourceEditor.CaretOffset = Math.Min(caretAfter, SourceEditor.Document.TextLength);
            if (_document != null)
                _document.IsDirty = true;
        }

        /// <summary>
        /// Run a whole-document URL transformation and preserve Formatted view.
        /// Native source Undo remains authoritative, while Formatted content is
        /// immediately refreshed to represent changed links correctly.
        /// </summary>
        public void ApplyFormattedUrlDocumentTransform(int offset, int length, string replacement)
        {
            if (_viewMode != EditorViewMode.Formatted)
                throw new InvalidOperationException("Expected Formatted view.");
            var before = GetText();
            _performingTechnicalToolEdit = true;
            try
            {
                ReplaceTextRange(offset, length, replacement);
                _formattedToolUndoHistory?.Record(before, SourceEditor.Text);
                FormattedEditor.Focus();
            }
            finally { _performingTechnicalToolEdit = false; }
        }

        /// <summary>Commit a selected URL transform without changing editor view.</summary>
        public void ApplyFormattedUrlSelectionTransform(string replacement)
        {
            if (_viewMode != EditorViewMode.Formatted)
                throw new InvalidOperationException("Expected Formatted view.");
            var before = GetText();
            _performingTechnicalToolEdit = true;
            try
            {
                ReplaceFormattedSelection(replacement);
                CommitFormattedSelectionToSourceUndo(before);
                RefreshFormattedView();
                _formattedToolUndoHistory?.Record(before, SourceEditor.Text);
                FormattedEditor.Focus();
            }
            finally { _performingTechnicalToolEdit = false; }
        }

        /// <summary>Use canonical source Undo while keeping RichTextBox visible.</summary>
        public bool TryUndoFormattedTool()
        {
            if (_viewMode != EditorViewMode.Formatted ||
                _formattedToolUndoHistory == null || _formattedSyncPending)
                return false;
            _performingTechnicalToolEdit = true;
            try
            {
                if (!_formattedToolUndoHistory.TryUndo())
                    return false;
                RefreshFormattedView();
                FormattedEditor.Focus();
                return true;
            }
            finally { _performingTechnicalToolEdit = false; }
        }

        public bool TryRedoFormattedTool()
        {
            if (_viewMode != EditorViewMode.Formatted ||
                _formattedToolUndoHistory == null || _formattedSyncPending)
                return false;
            _performingTechnicalToolEdit = true;
            try
            {
                if (!_formattedToolUndoHistory.TryRedo())
                    return false;
                RefreshFormattedView();
                FormattedEditor.Focus();
                return true;
            }
            finally { _performingTechnicalToolEdit = false; }
        }

        /// <summary>Replaces the Formatted view's current selection with plain text.</summary>
        public void ReplaceFormattedSelection(string replacement)
        {
            if (_viewMode != EditorViewMode.Formatted)
                return;
            var selection = FormattedEditor.Selection;
            if (selection.IsEmpty)
                return;
            var paragraph = selection.Start.Paragraph;
            if (FlowBlocks.IsCodeParagraph(paragraph) || FlowBlocks.EnclosingCell(paragraph) != null)
            {
                // Newlines in the replacement must not split a code block or a
                // table cell — insert them as line breaks / spaces instead.
                FormattedEditor.BeginChange();
                try
                {
                    selection.Text = string.Empty;
                    FormattedEditor.CaretPosition = FlowBlocks.InsertPlainText(selection.Start, replacement);
                }
                finally
                {
                    FormattedEditor.EndChange();
                }
            }
            else
            {
                selection.Text = replacement;
            }
            if (_document != null)
                _document.IsDirty = true;
        }

        /// <summary>
        /// WP-17: true when the Formatted selection spans more than one
        /// structured block (table, list, quote, code) or more than one table
        /// cell. Replacing such a selection as plain text would flatten
        /// structure, so callers refuse and point to Source view.
        /// </summary>
        public bool FormattedSelectionCrossesStructure()
        {
            if (_viewMode != EditorViewMode.Formatted || FormattedEditor.Selection.IsEmpty)
                return false;
            var start = FormattedEditor.Selection.Start;
            var end = FormattedEditor.Selection.End.GetInsertionPosition(LogicalDirection.Backward) ?? FormattedEditor.Selection.End;
            var startStructure = FlowBlocks.StructureOf(start);
            var endStructure = FlowBlocks.StructureOf(end);
            if (!ReferenceEquals(startStructure, endStructure))
                return true;
            if (startStructure is Table)
                return !ReferenceEquals(FlowBlocks.EnclosingCell(start.Paragraph), FlowBlocks.EnclosingCell(end.Paragraph));
            return false;
        }

        /// <summary>
        /// Replaces a range in the canonical source document — one call is one
        /// undo step in AvalonEdit.
        /// </summary>
        public void ReplaceTextRange(int offset, int length, string replacement)
        {
            SourceEditor.Document.Replace(offset, length, replacement);
            if (_document != null)
                _document.IsDirty = true;
            // The FlowDocument is authoritative on save in Formatted mode —
            // rebuild it from the transformed source or the change is lost.
            if (_viewMode == EditorViewMode.Formatted)
                RefreshFormattedView();
        }

        /// <summary>
        /// Gets the currently selected text.
        /// </summary>
        public string GetSelectedText()
        {
            if (_viewMode == EditorViewMode.Formatted)
            {
                return FormattedEditor.Selection.Text;
            }
            return SourceEditor.SelectedText;
        }

        private void SourceEditor_TextChanged(object? sender, EventArgs e)
        {
            if (_isLoading || _isSyncing || _document == null)
                return;

            if (!_performingTechnicalToolEdit)
                _formattedToolUndoHistory?.Clear();

            if (!_document.IsDirty)
            {
                _document.IsDirty = true;
            }

            // Update empty state placeholder visibility
            UpdateEmptyStatePlaceholder();

            // Throttle link detection
            if (_viewMode == EditorViewMode.Source)
            {
                _linkDetectionTimer?.Stop();
                _linkDetectionTimer?.Start();

                // Throttle spell check
                if (App.Settings.EnableSpellCheck)
                {
                    _spellCheckTimer?.Stop();
                    _spellCheckTimer?.Start();
                }
            }
        }

        /// <summary>
        /// Shows or hides the empty state placeholder based on editor content.
        /// </summary>
        private void UpdateEmptyStatePlaceholder()
        {
            // Allocation-free emptiness: early-exits on the first non-whitespace
            // character instead of materializing a whole-document string per
            // keystroke.
            bool isEmpty;
            if (_viewMode == EditorViewMode.Source)
            {
                var doc = SourceEditor.Document;
                isEmpty = doc == null || AllWhitespace(doc);
            }
            else
            {
                isEmpty = AllWhitespace(FormattedEditor.Document);
            }
            
            EmptyStatePlaceholder.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        }

        private static bool AllWhitespace(ICSharpCode.AvalonEdit.Document.TextDocument doc)
        {
            for (int i = 0; i < doc.TextLength; i++)
            {
                if (!char.IsWhiteSpace(doc.GetCharAt(i)))
                    return false;
            }
            return true;
        }

        private static bool AllWhitespace(FlowDocument doc)
        {
            var pos = doc.ContentStart;
            while (pos != null && pos.CompareTo(doc.ContentEnd) < 0)
            {
                var ctx = pos.GetPointerContext(LogicalDirection.Forward);
                if (ctx == TextPointerContext.Text)
                {
                    var run = pos.GetTextInRun(LogicalDirection.Forward);
                    if (run.Any(c => !char.IsWhiteSpace(c)))
                        return false;
                }
                else if (ctx == TextPointerContext.EmbeddedElement ||
                         ctx == TextPointerContext.ElementStart)
                {
                    // Inline elements like Hyperlink or InlineUIContainer carry
                    // content — not empty. (ElementStart of a Run reaches the
                    // Text case via its inner pointer; treat other elements
                    // conservatively as content.)
                    if (ctx == TextPointerContext.EmbeddedElement)
                        return false;
                    if (pos.GetAdjacentElement(LogicalDirection.Forward) is Inline il
                        && il is not Run)
                        return false;
                }
                pos = pos.GetNextContextPosition(LogicalDirection.Forward);
            }
            return true;
        }

        private void ApplyLinkDetection()
        {
            if (_linkDetector == null)
                return;

            _linkDetector.ClearLinks();

            // Remove existing detectors before deciding whether to add the active one.
            foreach (var existing in SourceEditor.TextArea.TextView.LineTransformers.OfType<LinkDetector>().ToList())
            {
                SourceEditor.TextArea.TextView.LineTransformers.Remove(existing);
            }

            if (_viewMode != EditorViewMode.Source || !App.Settings.EnableAutoLinkDetection)
            {
                SourceEditor.TextArea.TextView.Redraw();
                return;
            }

            // Add detector
            SourceEditor.TextArea.TextView.LineTransformers.Add(_linkDetector);
            SourceEditor.TextArea.TextView.Redraw();
        }

        /// <summary>
        /// Applies the auto-link preference immediately in the active view.
        /// </summary>
        public void RefreshAutoLinkDetection()
        {
            if (_viewMode == EditorViewMode.Source)
            {
                ApplyLinkDetection();
            }
            else if (App.Settings.EnableBionicReading)
            {
                RefreshBionicReading();
            }
            else
            {
                DetectAndLinkifyBareUrls();
            }
        }

        private void RunSpellCheck()
        {
            if (_spellCheckService == null)
                return;

            if (!App.Settings.EnableSpellCheck)
            {
                // Clear spell check marks in both views
                if (_spellCheckMarkerService != null)
                {
                    _spellCheckMarkerService.Clear();
                }
                ClearFormattedSpellCheck();
                
                if (_viewMode == EditorViewMode.Source)
                {
                    SourceEditor.TextArea.TextView.Redraw();
                }
                return;
            }

            if (_viewMode == EditorViewMode.Source)
            {
                RunSourceSpellCheck();
            }
            else if (_viewMode == EditorViewMode.Formatted)
            {
                RunFormattedSpellCheck();
            }
        }

        private void RunSourceSpellCheck()
        {
            if (_spellCheckMarkerService == null)
                return;

            try
            {
                _spellCheckMarkerService.Clear();

                var text = SourceEditor.Text;
                var tokens = _spellCheckService!.TokenizeText(text);

                foreach (var token in tokens)
                {
                    if (!token.IsCorrect)
                    {
                        _spellCheckMarkerService.AddMarker(token.StartOffset, token.EndOffset - token.StartOffset);
                    }
                }

                SourceEditor.TextArea.TextView.Redraw();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Source spell check error: {ex.Message}");
            }
        }

        private void RunFormattedSpellCheck()
        {
            // Formatted view now uses WPF's built-in spell checker (enabled via XAML)
            // No custom implementation needed - WPF handles it automatically
            // Just make sure it's enabled/disabled based on settings
            FormattedEditor.SpellCheck.IsEnabled = App.Settings.EnableSpellCheck;
        }

        private void ApplySpellCheckToFlowDocument(FlowDocument document, HashSet<string> misspelledWords)
        {
            foreach (var paragraph in FlowBlocks.Paragraphs(document).ToList())
            {
                if (!FlowBlocks.IsCodeParagraph(paragraph))
                    ApplySpellCheckToParagraph(paragraph, misspelledWords);
            }
        }

        private void ApplySpellCheckToParagraph(Paragraph paragraph, HashSet<string> misspelledWords)
        {
            var inlinesToProcess = paragraph.Inlines.ToList();
            var newInlines = new List<Inline>();

            foreach (var inline in inlinesToProcess)
            {
                if (inline is Run run)
                {
                    // Skip runs inside hyperlinks
                    if (run.Parent is Hyperlink)
                    {
                        newInlines.Add(run);
                        continue;
                    }

                    // Split this Run into word-level Runs for spell checking
                    var text = run.Text;
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        newInlines.Add(run);
                        continue;
                    }

                    // Find all tokens (words, spaces, punctuation)
                    var tokenMatches = System.Text.RegularExpressions.Regex.Matches(text, @"(\b[\w']+\b|\s+|[^\w\s']+)");
                    
                    if (tokenMatches.Count <= 1)
                    {
                        // Single token, check if it's a misspelled word
                        var trimmed = text.Trim('\'', ' ', '\t', '\r', '\n');
                        if (!string.IsNullOrWhiteSpace(trimmed) && 
                            System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^[\w']+$") &&
                            misspelledWords.Contains(trimmed))
                        {
                            // Apply red wavy underline
                            var decoration = new TextDecoration
                            {
                                Location = TextDecorationLocation.Underline,
                                Pen = new Pen(Brushes.Red, 1)
                                {
                                    DashStyle = new DashStyle(new double[] { 2, 2 }, 0)
                                }
                            };
                            
                            if (run.TextDecorations == null)
                            {
                                run.TextDecorations = new TextDecorationCollection();
                            }
                            
                            // Only add if not already present
                            if (!run.TextDecorations.Any(td => td.Location == TextDecorationLocation.Underline && 
                                                               td.Pen?.Brush == Brushes.Red))
                            {
                                run.TextDecorations.Add(decoration);
                            }
                        }
                        newInlines.Add(run);
                        continue;
                    }

                    // Multiple tokens - split into separate runs
                    foreach (System.Text.RegularExpressions.Match match in tokenMatches)
                    {
                        var token = match.Value;
                        var trimmedToken = token.Trim('\'');
                        
                        var newRun = new Run(token)
                        {
                            FontWeight = run.FontWeight,
                            FontStyle = run.FontStyle,
                            FontSize = run.FontSize,
                            FontFamily = run.FontFamily,
                            Foreground = run.Foreground,
                            Background = run.Background
                        };

                        // Check if this token is a misspelled word
                        if (!string.IsNullOrWhiteSpace(trimmedToken) && 
                            System.Text.RegularExpressions.Regex.IsMatch(token, @"\b[\w']+\b") &&
                            misspelledWords.Contains(trimmedToken))
                        {
                            // Apply red wavy underline to this word only
                            var decoration = new TextDecoration
                            {
                                Location = TextDecorationLocation.Underline,
                                Pen = new Pen(Brushes.Red, 1)
                                {
                                    DashStyle = new DashStyle(new double[] { 2, 2 }, 0)
                                }
                            };
                            newRun.TextDecorations = new TextDecorationCollection { decoration };
                        }

                        newInlines.Add(newRun);
                    }
                }
                else if (inline is Span span)
                {
                    // Recursively process spans
                    ProcessSpanForSpellCheck(span, misspelledWords);
                    newInlines.Add(span);
                }
                else
                {
                    // Keep other inline types as-is
                    newInlines.Add(inline);
                }
            }

            // Replace all inlines at once (avoid collection modification during enumeration)
            paragraph.Inlines.Clear();
            foreach (var inline in newInlines)
            {
                paragraph.Inlines.Add(inline);
            }
        }

        private void ProcessSpanForSpellCheck(Span span, HashSet<string> misspelledWords)
        {
            foreach (var inline in span.Inlines.ToList())
            {
                if (inline is Run run)
                {
                    var words = System.Text.RegularExpressions.Regex.Matches(run.Text, @"\b[\w']+\b");
                    bool hasMisspelling = false;

                    foreach (System.Text.RegularExpressions.Match match in words)
                    {
                        var word = match.Value.Trim('\'');
                        if (misspelledWords.Contains(word))
                        {
                            hasMisspelling = true;
                            break;
                        }
                    }

                    if (hasMisspelling && !(inline.Parent is Hyperlink))
                    {
                        var decoration = new TextDecoration
                        {
                            Location = TextDecorationLocation.Underline,
                            Pen = new Pen(Brushes.Red, 1)
                            {
                                DashStyle = new DashStyle(new double[] { 2, 2 }, 0)
                            }
                        };
                        
                        if (run.TextDecorations == null)
                        {
                            run.TextDecorations = new TextDecorationCollection();
                        }
                        
                        if (!run.TextDecorations.Any(td => td.Location == TextDecorationLocation.Underline && 
                                                           td.Pen?.Brush == Brushes.Red))
                        {
                            run.TextDecorations.Add(decoration);
                        }
                    }
                }
                else if (inline is Span nestedSpan)
                {
                    ProcessSpanForSpellCheck(nestedSpan, misspelledWords);
                }
            }
        }

        private void ClearFormattedSpellCheck()
        {
            try
            {
                foreach (var paragraph in FlowBlocks.Paragraphs(FormattedEditor.Document).ToList())
                {
                    ClearSpellCheckFromParagraph(paragraph);
                }
            }
            catch
            {
                // Ignore errors during cleanup
            }
        }

        private void ClearSpellCheckFromParagraph(Paragraph paragraph)
        {
            foreach (var inline in paragraph.Inlines.ToList())
            {
                if (inline is Run run && run.TextDecorations != null)
                {
                    var toRemove = run.TextDecorations.Where(td => 
                        td.Location == TextDecorationLocation.Underline && 
                        td.Pen?.Brush == Brushes.Red).ToList();
                    
                    foreach (var decoration in toRemove)
                    {
                        run.TextDecorations.Remove(decoration);
                    }
                }
                else if (inline is Span span)
                {
                    ClearSpellCheckFromSpan(span);
                }
            }
        }

        private void ClearSpellCheckFromSpan(Span span)
        {
            foreach (var inline in span.Inlines.ToList())
            {
                if (inline is Run run && run.TextDecorations != null)
                {
                    var toRemove = run.TextDecorations.Where(td => 
                        td.Location == TextDecorationLocation.Underline && 
                        td.Pen?.Brush == Brushes.Red).ToList();
                    
                    foreach (var decoration in toRemove)
                    {
                        run.TextDecorations.Remove(decoration);
                    }
                }
                else if (inline is Span nestedSpan)
                {
                    ClearSpellCheckFromSpan(nestedSpan);
                }
            }
        }

        public void RefreshSpellCheck()
        {
            UpdateSpellCheckSettings();
            RunSpellCheck();
        }

        public void RefreshBionicReading()
        {
            FlushFormattedSync();
            // Update formatted editor state
            UpdateFormattedEditorState();
            
            // For Source view, just redraw
            if (_viewMode == EditorViewMode.Source)
            {
                SourceEditor.TextArea.TextView.Redraw();
            }
            // For Formatted view, re-parse and apply bionic
            else if (_viewMode == EditorViewMode.Formatted && _markdownParser != null)
            {
                // Use SourceEditor.Text as canonical source
                var markdownText = SourceEditor.Text;
                _lastFormattedMarkdown = markdownText; // Store original before bionic
                var flowDoc = _markdownParser.ParseToFlowDocument(markdownText);
                
                // Apply bionic reading if enabled
                if (App.Settings.EnableBionicReading)
                {
                    BionicReadingProcessor.ApplyBionicReading(flowDoc, App.Settings.BionicStrength);
                }
                
                _isSyncing = true;
                FormattedEditor.Document = flowDoc;
                _isSyncing = false;
            }
        }

        private void UpdateFormattedEditorState()
        {
            SourceEditor.IsReadOnly = _isReadOnly;

            // Bionic Reading no longer forces read-only. Bionic runs are tagged with a
            // BionicRunMarker carrying the author's real font weight, so the serializer
            // round-trips cleanly and the user can keep writing while reading.
            if (_viewMode == EditorViewMode.Formatted)
            {
                FormattedEditor.IsReadOnly = _isReadOnly;
            }
        }

        /// <summary>
        /// Sets whether this editor session can modify its document.
        /// </summary>
        public void SetReadOnly(bool isReadOnly)
        {
            _isReadOnly = isReadOnly;
            SourceEditor.IsReadOnly = isReadOnly;
            UpdateFormattedEditorState();
        }

        public void ApplyFontSettings()
        {
            var fontFamily = new System.Windows.Media.FontFamily(App.Settings.FontFamily);
            var fontSize = App.Settings.FontSize;

            // Apply to Source editor (AvalonEdit) — separate source font settings
            // let the code view stay monospaced while the formatted view follows
            // the writing font.
            SourceEditor.FontFamily = new System.Windows.Media.FontFamily(App.Settings.SourceFontFamily + ", Cascadia Code, Cascadia Mono, Consolas");
            SourceEditor.FontSize = App.Settings.SourceFontSize;
            SourceEditor.WordWrap = App.Settings.WordWrap;
            SourceEditor.ShowLineNumbers = App.Settings.ShowLineNumbers;

            // Apply to Formatted editor (RichTextBox)
            FormattedEditor.FontFamily = fontFamily;
            FormattedEditor.FontSize = fontSize;
            
            // Word wrap is always on for RichTextBox, but we can control horizontal scrollbar
            if (App.Settings.WordWrap)
            {
                FormattedEditor.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                FormattedEditor.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }
        
        private void UpdateSpellCheckSettings()
        {
            // Enable/disable WPF's built-in spell checker for Formatted view
            FormattedEditor.SpellCheck.IsEnabled = App.Settings.EnableSpellCheck;
            
            // Source view uses our custom spell checker (always follows the setting)
            if (App.Settings.EnableSpellCheck && _viewMode == EditorViewMode.Source)
            {
                RunSpellCheck();
            }
            else if (!App.Settings.EnableSpellCheck)
            {
                // Clear spell check markers in source view
                _spellCheckMarkerService?.Clear();
                SourceEditor.TextArea.TextView.Redraw();
            }
        }

        /// <summary>
        /// Re-applies the Bionic Reading effect to the Formatted view after the user pauses
        /// typing, restoring caret/selection by visible character position so writing while
        /// reading-mode is on does not yank the cursor around.
        /// </summary>
        private void ReapplyBionicPreservingCaret()
        {
            if (_viewMode != EditorViewMode.Formatted || _isSyncing || _markdownParser == null)
                return;

            if (!App.Settings.EnableBionicReading || FormattedEditor.IsReadOnly)
                return;

            FlushFormattedSync();
            _isSyncing = true;
            try
            {
                var caretPosition = FlowDocumentPositionMapper.Capture(
                    FormattedEditor.Document,
                    FormattedEditor.CaretPosition);
                var selectionStart = FlowDocumentPositionMapper.Capture(
                    FormattedEditor.Document,
                    FormattedEditor.Selection.Start);
                var selectionEnd = FlowDocumentPositionMapper.Capture(
                    FormattedEditor.Document,
                    FormattedEditor.Selection.End);
                bool hadSelection = !FormattedEditor.Selection.IsEmpty;

                // Flushed above: the debounced formatted->source sync makes
                // SourceEditor canonical again by this point.
                var markdownText = SourceEditor.Text;
                // Nothing new to restyle — rebuilding would only disturb caret/undo.
                if (markdownText == _lastFormattedMarkdown)
                    return;
                _lastFormattedMarkdown = markdownText;

                var newFlowDoc = _markdownParser.ParseToFlowDocument(markdownText);
                BionicReadingProcessor.ApplyBionicReading(newFlowDoc, App.Settings.BionicStrength);
                FormattedEditor.Document = newFlowDoc;

                try
                {
                    if (hadSelection)
                    {
                        var newStart = FlowDocumentPositionMapper.Restore(FormattedEditor.Document, selectionStart);
                        var newEnd = FlowDocumentPositionMapper.Restore(FormattedEditor.Document, selectionEnd);
                        if (newStart != null && newEnd != null)
                        {
                            FormattedEditor.Selection.Select(newStart, newEnd);
                        }
                    }
                    else
                    {
                        var newPosition = FlowDocumentPositionMapper.Restore(FormattedEditor.Document, caretPosition);
                        if (newPosition != null)
                        {
                            FormattedEditor.CaretPosition = newPosition;
                        }
                    }
                }
                catch
                {
                    // Caret restoration is best-effort; never let it break typing.
                }
            }
            finally
            {
                _isSyncing = false;
            }
        }

        /// <summary>
        /// Ordered structural signature of the document — element type, weight and
        /// style for every inline, plus link targets — used to decide whether a
        /// re-parse produced anything the live document doesn't already show.
        /// Text itself is excluded (the editor already holds the new text), but
        /// formatting-only changes like bold or a new link MUST differ so the
        /// rebuild happens. Skipping identical structures preserves caret/undo.
        /// </summary>
        internal static List<string> DocumentStructureSignatures(DependencyObject root)
        {
            var parts = new List<string>();
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (current is Inline inline)
                {
                    var uri = (inline as Hyperlink)?.NavigateUri?.ToString() ?? "";
                    parts.Add($"{inline.GetType().Name}|{inline.FontWeight}|{inline.FontStyle}|{uri}");
                }
                else if (current is Block block)
                {
                    parts.Add(block.GetType().Name);
                }
                foreach (var child in LogicalTreeHelper.GetChildren(current))
                {
                    if (child is DependencyObject dependencyObject)
                        queue.Enqueue(dependencyObject);
                }
            }
            return parts;
        }

        private void DetectAndLinkifyBareUrls()
        {
            // Skip if bionic reading is enabled - the constant re-parsing breaks bionic effect
            // Links will still be detected on initial load and view switches
            if (_viewMode != EditorViewMode.Formatted || _isSyncing || _markdownParser == null || App.Settings.EnableBionicReading)
                return;

            // Flush the debounced edits before inspecting canonical source.
            FlushFormattedSync();
            var currentMarkdown = SourceEditor.Text;
            var previousMarkdown = _lastFormattedMarkdown;

            // Ordinary prose already lives in the RichTextBox. Avoid rebuilding
            // a multi-megabyte FlowDocument just because the link timer fired.
            if (previousMarkdown != null &&
                !FormattedRefreshPolicy.NeedsReparse(previousMarkdown, currentMarkdown))
            {
                _lastFormattedMarkdown = currentMarkdown;
                return;
            }

            _isSyncing = true;

            try
            {
                // Preserve visible character positions rather than WPF symbol offsets. Creating a
                // Hyperlink adds invisible element boundaries, which otherwise shift the caret.
                var caretPosition = FlowDocumentPositionMapper.Capture(
                    FormattedEditor.Document,
                    FormattedEditor.CaretPosition);
                var selectionStart = FlowDocumentPositionMapper.Capture(
                    FormattedEditor.Document,
                    FormattedEditor.Selection.Start);
                var selectionEnd = FlowDocumentPositionMapper.Capture(
                    FormattedEditor.Document,
                    FormattedEditor.Selection.End);
                bool hadSelection = !FormattedEditor.Selection.IsEmpty;

                _lastFormattedMarkdown = currentMarkdown;
                // Only syntax-/link-relevant edits reach the costly reparse.
                var newFlowDoc = _markdownParser.ParseToFlowDocument(currentMarkdown);
                
                // Apply bionic reading if enabled
                if (App.Settings.EnableBionicReading)
                {
                    BionicReadingProcessor.ApplyBionicReading(newFlowDoc, App.Settings.BionicStrength);
                }

                // Replacing the document wipes the caret and the undo stack — skip it
                // when the re-parse produced the exact same set of links (the common
                // case: the user typed ordinary text or pressed Enter).
                _lastFormattedMarkdown = currentMarkdown;
                if (DocumentStructureSignatures(FormattedEditor.Document).SequenceEqual(DocumentStructureSignatures(newFlowDoc)))
                    return;

                // Replace document
                FormattedEditor.Document = newFlowDoc;

                // Restore the exact visible character positions in the rebuilt document.
                try
                {
                    if (hadSelection)
                    {
                        var newStart = FlowDocumentPositionMapper.Restore(FormattedEditor.Document, selectionStart);
                        var newEnd = FlowDocumentPositionMapper.Restore(FormattedEditor.Document, selectionEnd);
                        if (newStart != null && newEnd != null)
                        {
                            FormattedEditor.Selection.Select(newStart, newEnd);
                        }
                    }
                    else
                    {
                        var newPosition = FlowDocumentPositionMapper.Restore(FormattedEditor.Document, caretPosition);
                        if (newPosition != null)
                        {
                            FormattedEditor.CaretPosition = newPosition;
                        }
                    }
                }
                catch
                {
                    // If restoration fails, just leave caret where it is
                }
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void FormattedEditor_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isLoading || _isSyncing || _document == null)
                return;

            if (!_document.IsDirty)
            {
                _document.IsDirty = true;
            }

            if (!_performingTechnicalToolEdit)
                _formattedToolUndoHistory?.Clear();

            // Keep the "Start with a thought" card in sync when editing in Formatted view.
            UpdateEmptyStatePlaceholder();

            if (_viewMode != EditorViewMode.Formatted)
                return;

            // Debounced formatted -> source sync: mark pending and flush after
            // a short idle pause instead of serializing per keystroke. Every
            // reader of canonical source flushes first via FlushFormattedSync.
            _formattedSyncPending = true;
            _formattedSyncTimer?.Stop();
            _formattedSyncTimer?.Start();

            if (App.Settings.EnableBionicReading)
            {
                // Restyle the freshly typed words once the user pauses. Link detection is
                // skipped here because the bionic rebuild re-parses the document anyway.
                _bionicRefreshTimer?.Stop();
                _bionicRefreshTimer?.Start();
            }
            else
            {
                _formattedLinkDetectionTimer?.Stop();
                _formattedLinkDetectionTimer?.Start();
            }

            // Throttle spell check in formatted view
            if (App.Settings.EnableSpellCheck)
            {
                _spellCheckTimer?.Stop();
                _spellCheckTimer?.Start();
            }
        }

        /// <summary>
        /// Custom keyboard handling for copy.
        /// Only intercepts when there is an active selection so that the default
        /// behavior (e.g. AvalonEdit "copy current line") is preserved when nothing is selected.
        /// </summary>
        private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (ReferenceEquals(sender, FormattedEditor) &&
                _viewMode == EditorViewMode.Formatted &&
                Keyboard.Modifiers == ModifierKeys.Control &&
                ((e.Key == Key.Z && TryUndoFormattedTool()) ||
                 (e.Key == Key.Y && TryRedoFormattedTool())))
            {
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && ReferenceEquals(sender, FormattedEditor) &&
                _viewMode == EditorViewMode.Formatted && !FormattedEditor.IsReadOnly &&
                (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift) &&
                TryHandleStructuredEnter())
            {
                e.Handled = true;
                return;
            }

            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                bool hasSelection;
                if (_viewMode == EditorViewMode.Source)
                {
                    hasSelection = !SourceEditor.TextArea.Selection.IsEmpty;
                }
                else
                {
                    hasSelection = !FormattedEditor.Selection.IsEmpty;
                }

                if (hasSelection)
                {
                    HandleCopy();
                    e.Handled = true;
                }
                // When no selection, fall through to default editor behavior
            }
        }

        /// <summary>
        /// WP-17: Enter inside structured blocks. A code block gains a line
        /// break instead of splitting into two paragraphs (which would push
        /// code outside its fence); a table cell stays one line (GFM cells
        /// can't hold newlines); a heading splits into heading + ordinary
        /// paragraph rather than two headings. Returns false to let the
        /// RichTextBox handle every other Enter natively.
        /// </summary>
        private bool TryHandleStructuredEnter()
        {
            var selection = FormattedEditor.Selection;
            var paragraph = selection.Start.Paragraph;
            if (paragraph == null)
                return false;

            if (FlowBlocks.EnclosingCell(paragraph) != null)
                return true; // swallow: a newline has no GFM cell representation

            var isCode = FlowBlocks.IsCodeParagraph(paragraph);
            var isHeading = FlowBlocks.IsHeadingParagraph(paragraph) && Keyboard.Modifiers == ModifierKeys.None;
            if (!isCode && !isHeading)
                return false;

            FormattedEditor.BeginChange();
            try
            {
                if (!selection.IsEmpty)
                    selection.Text = string.Empty;
                var caret = FormattedEditor.Selection.Start;

                if (isCode)
                {
                    FormattedEditor.CaretPosition = caret.InsertLineBreak();
                    return true;
                }

                // Heading. At its very start, open a plain line above and keep
                // the heading intact; otherwise split and strip heading styling
                // (and any copied anchor) from the new second half.
                if (new TextRange(paragraph.ContentStart, caret).Text.Length == 0)
                {
                    var above = new Paragraph(new Run()) { Margin = new Thickness(0), Padding = new Thickness(0) };
                    paragraph.SiblingBlocks?.InsertBefore(paragraph, above);
                    FormattedEditor.CaretPosition = paragraph.ContentStart;
                    return true;
                }

                var next = caret.InsertParagraphBreak();
                var created = next.Paragraph;
                if (created != null && !ReferenceEquals(created, paragraph))
                {
                    created.ClearValue(FrameworkContentElement.TagProperty);
                    created.ClearValue(TextElement.FontSizeProperty);
                    created.ClearValue(TextElement.FontWeightProperty);
                    created.ClearValue(TextElement.ForegroundProperty);
                    created.ClearValue(Block.LineHeightProperty);
                    created.Margin = new Thickness(0);
                    foreach (var run in created.Inlines.OfType<Run>())
                    {
                        run.ClearValue(TextElement.FontSizeProperty);
                        run.ClearValue(TextElement.FontWeightProperty);
                    }
                }
                FormattedEditor.CaretPosition = next;
                return true;
            }
            finally
            {
                FormattedEditor.EndChange();
            }
        }

        /// <summary>
        /// Spreadsheet and CSV clipboards often offer RTF/HTML alongside tab-
        /// separated text. Never ask RichTextBox to interpret the rich payload:
        /// pasted content must remain visible, editable, plain Markdown source.
        /// For code/table cells keep the existing structure-safe manual insertion.
        /// </summary>
        private void FormattedEditor_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (FormattedEditor.IsReadOnly)
            {
                e.CancelCommand();
                return;
            }

            if (!ClipboardPlainText.TryRead(e.SourceDataObject, out var text))
            {
                // Workpad is a text editor; no empty rich/bitmap placeholder
                // should be inserted for a clipboard without usable text.
                e.CancelCommand();
                return;
            }

            var paragraph = FormattedEditor.Selection.Start.Paragraph;
            if (!FlowBlocks.IsCodeParagraph(paragraph) && FlowBlocks.EnclosingCell(paragraph) == null)
            {
                // Preserve the native RichTextBox paste/undo operation, but force
                // Unicode plain text rather than Excel's styled table/RTF payload.
                e.DataObject = new DataObject(DataFormats.UnicodeText, text);
                e.FormatToApply = DataFormats.UnicodeText;
                return;
            }

            e.CancelCommand();
            FormattedEditor.BeginChange();
            try
            {
                if (!FormattedEditor.Selection.IsEmpty)
                    FormattedEditor.Selection.Text = string.Empty;
                FormattedEditor.CaretPosition = FlowBlocks.InsertPlainText(FormattedEditor.Selection.Start, text);
            }
            finally
            {
                FormattedEditor.EndChange();
            }
        }

        /// <summary>
        /// Custom copy handling with multiple clipboard formats.
        /// </summary>
        private void HandleCopy()
        {
            var dataObject = new DataObject();

            if (_viewMode == EditorViewMode.Formatted)
            {
                var selection = FormattedEditor.Selection;
                if (!selection.IsEmpty)
                {
                    // Plain text (pure content, no markers)
                    var plainText = selection.Text;
                    dataObject.SetText(plainText, TextDataFormat.Text);
                    dataObject.SetText(plainText, TextDataFormat.UnicodeText);

                    // RTF format (preserve formatting)
                    try
                    {
                        var range = new TextRange(selection.Start, selection.End);
                        using (var stream = new System.IO.MemoryStream())
                        {
                            range.Save(stream, DataFormats.Rtf);
                            stream.Position = 0;
                            using (var reader = new System.IO.StreamReader(stream))
                            {
                                var rtf = reader.ReadToEnd();
                                dataObject.SetData(DataFormats.Rtf, rtf);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // Plain text is still placed on the clipboard if the
                        // optional rich-text representation cannot be created.
                        Debug.WriteLine($"[EditorControl] RTF copy failed: {ex.Message}");
                    }

                    SetClipboardWithRetry(dataObject);
                }
            }
            else
            {
                // Source view - copy raw markdown
                var selectedText = SourceEditor.SelectedText;
                if (!string.IsNullOrEmpty(selectedText))
                {
                    dataObject.SetText(selectedText, TextDataFormat.Text);
                    dataObject.SetText(selectedText, TextDataFormat.UnicodeText);
                    SetClipboardWithRetry(dataObject);
                }
            }
        }

        /// <summary>
        /// Clipboard.SetDataObject throws COMException CLIPBRD_E_CANT_OPEN when another
        /// process holds or probes the clipboard — retry briefly, then fail quietly
        /// rather than taking down the app on a plain copy.
        /// </summary>
        private static void SetClipboardWithRetry(DataObject dataObject)
        {
            const int attempts = 5;
            for (var i = 1; i <= attempts; i++)
            {
                try
                {
                    Clipboard.SetDataObject(dataObject, true);
                    return;
                }
                catch (System.Runtime.InteropServices.COMException) when (i < attempts)
                {
                    System.Threading.Thread.Sleep(50 * i);
                }
                catch (System.Runtime.InteropServices.COMException ex)
                {
                    Debug.WriteLine($"[EditorControl] Clipboard copy failed after {attempts} attempts: {ex.Message}");
                }
            }
        }

        private void HandleLinkClick(string url)
        {
            _linkNavigationService?.TryNavigate(url, Window.GetWindow(this));
        }

        #region Formatting Methods

        /// <summary>
        /// Applies bold formatting.
        /// </summary>
        public void ApplyBold()
        {
            if (_viewMode == EditorViewMode.Formatted)
            {
                ToggleFormatting(FontWeights.Bold, null);
            }
            else
            {
                WrapSelection("**", "**");
            }
        }

        /// <summary>
        /// Applies italic formatting.
        /// </summary>
        public void ApplyItalic()
        {
            if (_viewMode == EditorViewMode.Formatted)
            {
                ToggleFormatting(null, FontStyles.Italic);
            }
            else
            {
                WrapSelection("*", "*");
            }
        }

        /// <summary>
        /// Toggles bold/italic formatting in formatted view.
        /// </summary>
        private void ToggleFormatting(FontWeight? weight, FontStyle? style)
        {
            var selection = FormattedEditor.Selection;
            if (selection.IsEmpty)
                return;

            // Save selection boundaries so we can restore after property change
            var selStart = selection.Start;
            var selEnd = selection.End;

            if (weight.HasValue)
            {
                var currentWeight = selection.GetPropertyValue(TextElement.FontWeightProperty);
                var newWeight = currentWeight.Equals(FontWeights.Bold) ? FontWeights.Normal : FontWeights.Bold;
                selection.ApplyPropertyValue(TextElement.FontWeightProperty, newWeight);
            }

            if (style.HasValue)
            {
                var currentStyle = selection.GetPropertyValue(TextElement.FontStyleProperty);
                var newStyle = currentStyle.Equals(FontStyles.Italic) ? FontStyles.Normal : FontStyles.Italic;
                selection.ApplyPropertyValue(TextElement.FontStyleProperty, newStyle);
            }

            // Restore the selection (ApplyPropertyValue can collapse or shift it)
            FormattedEditor.Selection.Select(selStart, selEnd);
        }

        /// <summary>
        /// Inserts a Markdown link.
        /// </summary>
        public void InsertLink(string url, string label)
        {
            if (_viewMode == EditorViewMode.Formatted)
            {
                // Stop any pending auto-detection
                _formattedLinkDetectionTimer?.Stop();

                // In formatted view, insert as hyperlink
                var hyperlink = new Hyperlink(new Run(label))
                {
                    Foreground = TryFindResource("App.Accent") as SolidColorBrush ?? Brushes.Blue,
                    TextDecorations = TextDecorations.Underline,
                    Cursor = Cursors.Hand
                };
                // Use TryCreate to avoid crash on malformed URLs
                if (Uri.TryCreate(url, UriKind.RelativeOrAbsolute, out var insertLinkUri))
                {
                    hyperlink.NavigateUri = insertLinkUri;
                }
                hyperlink.Click += (s, e) =>
                {
                    e.Handled = true;
                    HandleLinkClick(url);
                };

                var selection = FormattedEditor.Selection;
                if (!selection.IsEmpty)
                {
                    // Capture the paragraph and insertion point BEFORE deleting text.
                    // TextPointers become unreliable after document modifications.
                    var insertPos = selection.Start;
                    var paragraph = insertPos.Paragraph;
                    
                    // Delete exactly the selected text (not the whole Run).
                    // The old code used DeleteTextInRun which deleted from
                    // the start position to the end of the Run, corrupting text
                    // when the selection was only part of a Run.
                    var selRange = new TextRange(selection.Start, selection.End);
                    selRange.Text = "";

                    // Insert hyperlink at the exact insertion point (not at end of paragraph)
                    // Use the captured paragraph reference for the insert operation
                    if (paragraph != null)
                    {
                        // Get the Run at insertPos to insert before/after it
                        var insertRun = insertPos.Parent as Run;
                        if (insertRun != null)
                        {
                            paragraph.Inlines.InsertBefore(insertRun, hyperlink);
                        }
                        else
                        {
                            // Fallback: add to end if we can't find the exact position
                            paragraph.Inlines.Add(hyperlink);
                        }
                        FormattedEditor.CaretPosition = hyperlink.ContentEnd;
                    }
                }
                else
                {
                    // Insert at caret position
                    var caretPos = FormattedEditor.CaretPosition;
                    
                    // Try to insert at the exact caret position
                    var run = caretPos.Parent as Run;
                    if (run != null && run.Parent is Paragraph para)
                    {
                        // We're inside a run - split it if needed
                        var runText = run.Text;
                        var textBeforeCaret = caretPos.GetTextInRun(LogicalDirection.Backward);
                        var textAfterCaret = caretPos.GetTextInRun(LogicalDirection.Forward);
                        
                        if (!string.IsNullOrEmpty(textBeforeCaret) && !string.IsNullOrEmpty(textAfterCaret))
                        {
                            // Split the run
                            run.Text = textBeforeCaret;
                            var afterRun = new Run(textAfterCaret);
                            
                            var inlineCollection = para.Inlines;
                            inlineCollection.InsertAfter(run, hyperlink);
                            inlineCollection.InsertAfter(hyperlink, afterRun);
                        }
                        else if (!string.IsNullOrEmpty(textBeforeCaret))
                        {
                            // At end of run
                            para.Inlines.InsertAfter(run, hyperlink);
                        }
                        else
                        {
                            // At start of run
                            para.Inlines.InsertBefore(run, hyperlink);
                        }
                        
                        FormattedEditor.CaretPosition = hyperlink.ContentEnd;
                    }
                    else if (caretPos.Paragraph != null)
                    {
                        // At paragraph level - try to insert at current position
                        caretPos.Paragraph.Inlines.Add(hyperlink);
                        FormattedEditor.CaretPosition = hyperlink.ContentEnd;
                    }
                }
            }
            else
            {
                // Source view - insert markdown syntax
                var linkText = $"[{label}]({url})";
                var selection = SourceEditor.TextArea.Selection;

                if (!selection.IsEmpty)
                {
                    var segment = selection.Segments.First();
                    SourceEditor.Document.Replace(segment.StartOffset, segment.EndOffset - segment.StartOffset, linkText);
                }
                else
                {
                    var offset = SourceEditor.CaretOffset;
                    SourceEditor.Document.Insert(offset, linkText);
                    SourceEditor.CaretOffset = offset + linkText.Length;
                }
            }
        }

        /// <summary>
        /// Wraps selection with markdown markers (source view only).
        /// </summary>
        private void WrapSelection(string prefix, string suffix)
        {
            var textArea = SourceEditor.TextArea;
            var document = SourceEditor.Document;
            var selection = textArea.Selection;

            if (!selection.IsEmpty)
            {
                var selectedText = selection.GetText();
                var segment = selection.Segments.First();
                var offset = segment.StartOffset;
                var length = segment.EndOffset - segment.StartOffset;
                var wrappedText = prefix + selectedText + suffix;

                document.Replace(offset, length, wrappedText);
                textArea.Selection = ICSharpCode.AvalonEdit.Editing.Selection.Create(
                    textArea,
                    offset + prefix.Length,
                    offset + prefix.Length + selectedText.Length);
                textArea.Caret.Offset = offset + prefix.Length + selectedText.Length;
            }
            else
            {
                var offset = textArea.Caret.Offset;
                var wordStart = offset;
                var wordEnd = offset;

                while (wordStart > 0 && IsWordChar(document.GetCharAt(wordStart - 1)))
                {
                    wordStart--;
                }

                while (wordEnd < document.TextLength && IsWordChar(document.GetCharAt(wordEnd)))
                {
                    wordEnd++;
                }

                if (wordEnd > wordStart)
                {
                    var word = document.GetText(wordStart, wordEnd - wordStart);
                    var wrappedText = prefix + word + suffix;
                    document.Replace(wordStart, wordEnd - wordStart, wrappedText);
                    textArea.Caret.Offset = wordStart + wrappedText.Length;
                }
                else
                {
                    var placeholder = prefix + suffix;
                    document.Insert(offset, placeholder);
                    textArea.Caret.Offset = offset + prefix.Length;
                }
            }

            SourceEditor.Focus();
        }

        private bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        #endregion

        #region Link Interaction

        /// <summary>
        /// Handles Ctrl+Click to open links in source view.
        /// </summary>
        private void SourceEditor_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!Keyboard.IsKeyDown(Key.LeftCtrl) && !Keyboard.IsKeyDown(Key.RightCtrl))
                return;

            if (_linkDetector == null || _viewMode != EditorViewMode.Source)
                return;

            var position = SourceEditor.GetPositionFromPoint(e.GetPosition(SourceEditor));
            if (position == null)
                return;

            var offset = SourceEditor.Document.GetOffset(position.Value.Location);

            // Check if click is on a link
            var link = _linkDetector.DetectedLinks.FirstOrDefault(l => 
                offset >= l.StartOffset && offset < l.EndOffset);

            if (link != null)
            {
                OpenLink(link.Url);
                e.Handled = true;
            }
        }

        private void SourceEditor_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_viewMode != EditorViewMode.Source)
                return;

            var position = SourceEditor.GetPositionFromPoint(e.GetPosition(SourceEditor));
            if (position != null)
            {
                var offset = SourceEditor.Document.GetOffset(position.Value.Location);
                var selection = SourceEditor.TextArea.Selection;

                // Preserve selection when right-clicking inside it
                bool insideSelection = !selection.IsEmpty &&
                    selection.Segments.Any(s => offset >= s.StartOffset && offset < s.EndOffset);

                if (!insideSelection)
                {
                    SourceEditor.TextArea.Caret.Offset = offset;
                }
            }
        }

        private void FormattedEditor_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_viewMode != EditorViewMode.Formatted)
                return;

            var clickedPosition = FormattedEditor.GetPositionFromPoint(e.GetPosition(FormattedEditor), true);
            if (clickedPosition != null)
            {
                var selection = FormattedEditor.Selection;

                // Preserve selection when right-clicking inside it
                bool insideSelection = !selection.IsEmpty &&
                    clickedPosition.CompareTo(selection.Start) >= 0 &&
                    clickedPosition.CompareTo(selection.End) < 0;

                if (!insideSelection)
                {
                    FormattedEditor.CaretPosition = clickedPosition;
                }
            }
        }

        /// <summary>
        /// Context menu for source view links.
        /// </summary>
        private void SourceEditor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (_viewMode != EditorViewMode.Source)
                return;

            // Cancel the default menu and open our dynamic one programmatically.
            // This avoids the WPF issue where replacing ContextMenu mid-event
            // leaves a stale menu on TextArea and breaks command routing.
            e.Handled = true;

            var offset = SourceEditor.CaretOffset;
            var contextMenu = CreateStandardContextMenu();
            var dynamicItems = new List<object>();

            // Spelling suggestions (source view).
            if (_spellCheckService != null && _spellCheckMarkerService != null && App.Settings.EnableSpellCheck)
            {
                var misspelledWord = _spellCheckMarkerService.GetWordAtOffset(offset);
                if (!string.IsNullOrEmpty(misspelledWord))
                {
                    var suggestions = _spellCheckService.GetSuggestions(misspelledWord, 5);
                    var marker = _spellCheckMarkerService.GetMarkerAtOffset(offset);

                    if (suggestions.Any())
                    {
                        foreach (var suggestion in suggestions)
                        {
                            var capturedSuggestion = suggestion; // capture for closure
                            var suggestionItem = new MenuItem
                            {
                                Header = suggestion,
                                FontWeight = FontWeights.Bold
                            };
                            suggestionItem.Click += (s, args) =>
                            {
                                if (marker != null)
                                {
                                    SourceEditor.Document.Replace(marker.StartOffset, marker.Length, capturedSuggestion);
                                    RunSpellCheck();
                                }
                            };
                            dynamicItems.Add(suggestionItem);
                        }
                    }
                    else
                    {
                        dynamicItems.Add(new MenuItem
                        {
                            Header = "(no suggestions)",
                            IsEnabled = false
                        });
                    }

                    var addToDictItem = new MenuItem { Header = "Add to Dictionary" };
                    addToDictItem.Click += (s, args) =>
                    {
                        _spellCheckService.AddToUserDictionary(misspelledWord);
                        RunSpellCheck();
                    };
                    dynamicItems.Add(addToDictItem);
                }
            }

            // Link actions (source view).
            if (_linkDetector != null)
            {
                var link = _linkDetector.DetectedLinks.FirstOrDefault(l =>
                    offset >= l.StartOffset && offset < l.EndOffset);

                if (link != null)
                {
                    var openItem = new MenuItem { Header = "Open Link" };
                    openItem.Click += (s, args) => OpenLink(link.Url);
                    dynamicItems.Add(openItem);

                    var copyItem = new MenuItem { Header = "Copy Link Address" };
                    copyItem.Click += (s, args) => Clipboard.SetText(link.Url);
                    dynamicItems.Add(copyItem);
                }
            }

            // Technical commands live one level deep in a "Tools" submenu so the
            // root menu stays a normal editing menu; hidden when nothing relevant.
            var targetText = string.IsNullOrEmpty(SourceEditor.SelectedText)
                ? SourceEditor.Text
                : SourceEditor.SelectedText;
            var toolsItem = CreateToolsSubMenu(targetText);
            if (toolsItem != null)
            {
                contextMenu.Items.Insert(9, toolsItem);   // after "Select All" separator
                contextMenu.Items.Insert(10, new Separator());
            }

            PrependDynamicMenuItems(contextMenu, dynamicItems);
            contextMenu.PlacementTarget = SourceEditor;
            contextMenu.IsOpen = true;
        }

        /// <summary>
        /// Context menu for formatted view links.
        /// </summary>
        private void FormattedEditor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (_viewMode != EditorViewMode.Formatted)
                return;

            // Cancel the default menu and open our dynamic one programmatically.
            e.Handled = true;

            var contextMenu = CreateStandardContextMenu();
            var dynamicItems = new List<object>();

            // Spelling suggestions (formatted view).
            var misspelledWord = GetFormattedMisspelledWordAtCaret();
            if (misspelledWord != null && _spellCheckService != null && App.Settings.EnableSpellCheck)
            {
                var suggestions = _spellCheckService.GetSuggestions(misspelledWord.Word, 5);
                if (suggestions.Any())
                {
                    foreach (var suggestion in suggestions)
                    {
                        var capturedWord = misspelledWord; // capture for closure
                        var capturedSuggestion = suggestion; // capture for closure
                        var suggestionItem = new MenuItem
                        {
                            Header = suggestion,
                            FontWeight = FontWeights.Bold
                        };
                        suggestionItem.Click += (s, args) =>
                        {
                            ReplaceFormattedWord(capturedWord, capturedSuggestion);
                            RunSpellCheck();
                        };
                        dynamicItems.Add(suggestionItem);
                    }
                }
                else
                {
                    dynamicItems.Add(new MenuItem
                    {
                        Header = "(no suggestions)",
                        IsEnabled = false
                    });
                }

                var addToDictItem = new MenuItem { Header = "Add to Dictionary" };
                var wordToAdd = misspelledWord.Word; // capture for closure
                addToDictItem.Click += (s, args) =>
                {
                    _spellCheckService.AddToUserDictionary(wordToAdd);
                    RunSpellCheck();
                };
                dynamicItems.Add(addToDictItem);
            }

            // Link actions (formatted view).
            var caretPos = FormattedEditor.CaretPosition;
            var hyperlink = GetHyperlinkAtPosition(caretPos);
            if (hyperlink != null && hyperlink.NavigateUri != null)
            {
                var openItem = new MenuItem { Header = "Open Link" };
                openItem.Click += (s, args) => OpenLink(hyperlink.NavigateUri.ToString());
                dynamicItems.Add(openItem);

                var copyItem = new MenuItem { Header = "Copy Link Address" };
                copyItem.Click += (s, args) => Clipboard.SetText(hyperlink.NavigateUri.ToString());
                dynamicItems.Add(copyItem);
            }

            // Technical commands live one level deep in a "Tools" submenu so the
            // root menu stays a normal editing menu; hidden when nothing relevant.
            var targetText = FormattedEditor.Selection.IsEmpty
                ? new TextRange(FormattedEditor.Document.ContentStart, FormattedEditor.Document.ContentEnd).Text
                : FormattedEditor.Selection.Text;
            var toolsItem = CreateToolsSubMenu(targetText);
            if (toolsItem != null)
            {
                contextMenu.Items.Insert(9, toolsItem);   // after "Select All" separator
                contextMenu.Items.Insert(10, new Separator());
            }

            PrependDynamicMenuItems(contextMenu, dynamicItems);
            contextMenu.PlacementTarget = FormattedEditor;
            contextMenu.IsOpen = true;
        }

        private ContextMenu CreateStandardContextMenu()
        {
            var contextMenu = new ContextMenu();
            contextMenu.Items.Add(CreateContextMenuItem("Undo", ContextUndo_Click, "Ctrl+Z"));
            contextMenu.Items.Add(CreateContextMenuItem("Redo", ContextRedo_Click, "Ctrl+Y"));
            contextMenu.Items.Add(new Separator());
            contextMenu.Items.Add(CreateContextMenuItem("Cut", ContextCut_Click, "Ctrl+X"));
            contextMenu.Items.Add(CreateContextMenuItem("Copy", ContextCopy_Click, "Ctrl+C"));
            contextMenu.Items.Add(CreateContextMenuItem("Paste", ContextPaste_Click, "Ctrl+V"));
            contextMenu.Items.Add(new Separator());
            contextMenu.Items.Add(CreateContextMenuItem("Select All", ContextSelectAll_Click, "Ctrl+A"));
            contextMenu.Items.Add(new Separator());
            contextMenu.Items.Add(CreateContextMenuItem("Bold", ContextBold_Click, "Ctrl+B"));
            contextMenu.Items.Add(CreateContextMenuItem("Italic", ContextItalic_Click, "Ctrl+I"));
            contextMenu.Items.Add(CreateContextMenuItem("Insert Link", ContextInsertLink_Click, "Ctrl+K"));
            return contextMenu;
        }

        /// <summary>
        /// Builds the cascading "Tools" submenu for technical commands, populated
        /// only with groups relevant to the detected content. Returns null when
        /// nothing technical is found so the caller can hide it entirely.
        /// </summary>
        private MenuItem? CreateToolsSubMenu(string targetText)
        {
            var kinds = Services.TechnicalIndicatorService.Detect(targetText);
            if (kinds.Count == 0)
                return null;

            var hasUrlItems = kinds.Contains(Services.TechnicalContentKind.Url)
                || kinds.Contains(Services.TechnicalContentKind.Domain);
            var hasXmlItems = kinds.Contains(Services.TechnicalContentKind.Xml);
            if (!hasUrlItems && !hasXmlItems)
                return null;

            var tools = new MenuItem { Header = "Tools" };
            if (hasUrlItems)
            {
                tools.Items.Add(CreateTechnicalItem("Sanitize URLs", "sanitize"));
                tools.Items.Add(CreateTechnicalItem("Unsanitize URLs", "unsanitize"));
                tools.Items.Add(CreateTechnicalItem("Get Domains", "domains"));
                tools.Items.Add(CreateTechnicalItem("Get Hosts", "hosts"));
            }
            if (hasUrlItems && hasXmlItems)
            {
                tools.Items.Add(new Separator());
            }
            if (hasXmlItems)
            {
                tools.Items.Add(CreateTechnicalItem("Validate XML", "validatexml"));
                tools.Items.Add(CreateTechnicalItem("Beautify XML", "beautifyxml"));
                tools.Items.Add(CreateTechnicalItem("Minify XML", "minifyxml"));
                tools.Items.Add(CreateTechnicalItem("Show XML Tree", "xmltree"));
                tools.Items.Add(CreateTechnicalItem("EPP Inspector", "eppinspect"));
            }
            return tools;
        }

        private MenuItem CreateTechnicalItem(string header, string actionId)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, args) => TechnicalCommandRequested?.Invoke(actionId);
            return item;
        }

        private MenuItem CreateContextMenuItem(string header, RoutedEventHandler clickHandler, string? gestureText = null)
        {
            var item = new MenuItem
            {
                Header = header
            };

            if (!string.IsNullOrWhiteSpace(gestureText))
            {
                item.InputGestureText = gestureText;
            }

            item.Click += clickHandler;
            return item;
        }

        private void PrependDynamicMenuItems(ContextMenu contextMenu, List<object> dynamicItems)
        {
            if (dynamicItems.Count == 0)
                return;

            var insertIndex = 0;
            foreach (var menuItem in dynamicItems)
            {
                contextMenu.Items.Insert(insertIndex++, menuItem);
            }

            contextMenu.Items.Insert(insertIndex, new Separator());
        }

        /// <summary>
        /// Holds a misspelled word's text and its TextPointer boundaries in the FlowDocument.
        /// Using TextPointers avoids the structural-vs-character offset mismatch that breaks
        /// GetOffsetToPosition / GetPositionAtOffset for complex documents.
        /// </summary>
        private class FormattedMisspelledWord
        {
            public string Word { get; set; } = "";
            public TextPointer Start { get; set; } = null!;
            public TextPointer End { get; set; } = null!;
        }

        /// <summary>
        /// Finds the misspelled word at the caret using TextPointer-based word boundary detection.
        /// This replaces the old offset-based approach which used GetOffsetToPosition (structural
        /// symbol count) instead of text character count, causing mismatches in complex documents.
        /// </summary>
        private FormattedMisspelledWord? GetFormattedMisspelledWordAtCaret()
        {
            if (_spellCheckService == null || !App.Settings.EnableSpellCheck)
                return null;

            try
            {
                var caretPos = FormattedEditor.CaretPosition;
                if (caretPos == null)
                    return null;

                // Walk backward from caret to find the start of the word
                var wordStart = caretPos;
                while (wordStart != null && wordStart.CompareTo(FormattedEditor.Document.ContentStart) > 0)
                {
                    var prev = wordStart.GetNextInsertionPosition(LogicalDirection.Backward);
                    if (prev == null)
                        break;

                    var charRange = new TextRange(prev, wordStart);
                    var ch = charRange.Text;
                    if (string.IsNullOrEmpty(ch) || ch.Length != 1 || !char.IsLetter(ch[0]))
                        break;

                    wordStart = prev;
                }

                // Walk forward from caret to find the end of the word
                var wordEnd = caretPos;
                while (wordEnd != null && wordEnd.CompareTo(FormattedEditor.Document.ContentEnd) < 0)
                {
                    var next = wordEnd.GetNextInsertionPosition(LogicalDirection.Forward);
                    if (next == null)
                        break;

                    var charRange = new TextRange(wordEnd, next);
                    var ch = charRange.Text;
                    if (string.IsNullOrEmpty(ch) || ch.Length != 1 || !char.IsLetter(ch[0]))
                        break;

                    wordEnd = next;
                }

                if (wordStart == null || wordEnd == null || wordStart.CompareTo(wordEnd) >= 0)
                    return null;

                var word = new TextRange(wordStart, wordEnd).Text.Trim();
                if (string.IsNullOrEmpty(word) || word.Length < 2)
                    return null;

                // Check if the word is misspelled
                if (_spellCheckService.IsCorrect(word))
                    return null;

                return new FormattedMisspelledWord
                {
                    Word = word,
                    Start = wordStart,
                    End = wordEnd
                };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Replaces a misspelled word in the formatted view using its stored TextPointers.
        /// </summary>
        private void ReplaceFormattedWord(FormattedMisspelledWord wordInfo, string replacement)
        {
            try
            {
                if (wordInfo.Start == null || wordInfo.End == null)
                    return;

                new TextRange(wordInfo.Start, wordInfo.End).Text = replacement;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ReplaceFormattedWord error: {ex.Message}");
            }
        }

        private System.Windows.Documents.Hyperlink? GetHyperlinkAtPosition(TextPointer position)
        {
            var parent = position.Parent;
            while (parent != null)
            {
                if (parent is System.Windows.Documents.Hyperlink hyperlink)
                    return hyperlink;
                
                if (parent is Inline inline)
                    parent = inline.Parent;
                else
                    break;
            }
            return null;
        }

        private void OpenLink(string url)
        {
            _linkNavigationService?.TryNavigate(url, Window.GetWindow(this));
        }

        #endregion

        #region Editor Access

        /// <summary>
        /// Gets the FormattedEditor RichTextBox for split view configuration.
        /// </summary>
        public RichTextBox GetFormattedEditorControl() => FormattedEditor;

        #endregion

        #region Context Menu Handlers

        private void ContextUndo_Click(object sender, RoutedEventArgs e)
        {
            if (_viewMode == EditorViewMode.Source)
            {
                SourceEditor.Undo();
            }
            else
            {
                FormattedEditor.Undo();
            }
        }

        private void ContextRedo_Click(object sender, RoutedEventArgs e)
        {
            if (_viewMode == EditorViewMode.Source)
            {
                SourceEditor.Redo();
            }
            else
            {
                FormattedEditor.Redo();
            }
        }

        private void ContextCut_Click(object sender, RoutedEventArgs e)
        {
            if (_viewMode == EditorViewMode.Source)
            {
                SourceEditor.Cut();
            }
            else
            {
                FormattedEditor.Cut();
            }
        }

        private void ContextCopy_Click(object sender, RoutedEventArgs e)
        {
            // Use the same custom copy logic as Ctrl+C so clipboard
            // content is consistent regardless of invocation method.
            HandleCopy();
        }

        private void ContextPaste_Click(object sender, RoutedEventArgs e)
        {
            if (_viewMode == EditorViewMode.Source)
            {
                SourceEditor.Paste();
            }
            else
            {
                FormattedEditor.Paste();
            }
        }

        private void ContextSelectAll_Click(object sender, RoutedEventArgs e)
        {
            if (_viewMode == EditorViewMode.Source)
            {
                SourceEditor.SelectAll();
            }
            else
            {
                FormattedEditor.SelectAll();
            }
        }

        private void ContextBold_Click(object sender, RoutedEventArgs e)
        {
            ApplyBold();
        }

        private void ContextItalic_Click(object sender, RoutedEventArgs e)
        {
            ApplyItalic();
        }

        private void ContextInsertLink_Click(object sender, RoutedEventArgs e)
        {
            // Show Insert Link dialog
            var selectedText = GetSelectedText();
            var dialog = new Dialogs.InsertLinkDialog(selectedText)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() == true)
            {
                InsertLink(dialog.LinkUrl, dialog.LinkLabel);
            }
        }

        #endregion

        #region Lifecycle / Cleanup

        /// <summary>
        /// Stops all timers and unsubscribes event handlers so this control can be
        /// garbage-collected after its hosting tab is closed. Without this, three
        /// DispatcherTimers and multiple event subscriptions keep the control alive.
        /// </summary>
        private static void SuppressToolTip(object sender, ToolTipEventArgs e)
        {
            e.Handled = true;
        }

        public void Cleanup()
        {
            System.Diagnostics.Debug.WriteLine("[EditorControl] Cleanup — stopping timers, unsubscribing events");

            // Stop all throttle timers
            _linkDetectionTimer?.Stop();
            _formattedLinkDetectionTimer?.Stop();
            _spellCheckTimer?.Stop();
            _bionicRefreshTimer?.Stop();

            // Unsubscribe editor events to break reference chains
            SourceEditor.TextChanged -= SourceEditor_TextChanged;
            FormattedEditor.TextChanged -= FormattedEditor_TextChanged;
            SourceEditor.PreviewMouseLeftButtonDown -= SourceEditor_PreviewMouseLeftButtonDown;
            SourceEditor.PreviewMouseRightButtonDown -= SourceEditor_PreviewMouseRightButtonDown;
            FormattedEditor.PreviewMouseRightButtonDown -= FormattedEditor_PreviewMouseRightButtonDown;
            SourceEditor.ContextMenuOpening -= SourceEditor_ContextMenuOpening;
            FormattedEditor.ContextMenuOpening -= FormattedEditor_ContextMenuOpening;
            SourceEditor.PreviewKeyDown -= Editor_PreviewKeyDown;
            FormattedEditor.PreviewKeyDown -= Editor_PreviewKeyDown;
            DataObject.RemovePastingHandler(FormattedEditor, FormattedEditor_Pasting);
            SourceEditor.RemoveHandler(ToolTipService.ToolTipOpeningEvent,
                new ToolTipEventHandler(SuppressToolTip));
            FormattedEditor.RemoveHandler(ToolTipService.ToolTipOpeningEvent,
                new ToolTipEventHandler(SuppressToolTip));
            this.Loaded -= OnLoaded;
        }

        #endregion
    }
}
