using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Tfx;

public partial class MainWindow
{
    private enum EditorMode { Normal, Insert, Visual, VisualLine }

    private EditorFileSession? _editorSession;
    private Pane _editorPane;
    private EditorMode _editorMode;
    private bool _editorClosePromptOpen;
    private char _editorPrompt;
    private char _editorPrefix;
    private string _editorSearch = "";
    private string? _editorRegister;
    private bool _editorRegisterLinewise;
    private int _editorVisualAnchor;
    private int _editorVisualPosition;
    private int? _editorPreferredColumn;

    private bool EditorOwnsPane(Pane pane) => _editorSession is not null && _editorPane == pane;

    private bool TryCloseEditorForPane(Pane pane) => !EditorOwnsPane(pane) || TryCloseEditor();

    private bool TryFocusEditor(Pane pane)
    {
        if (!EditorOwnsPane(pane)) return false;
        FocusElement(_editorPrompt == '\0' ? QuickEditorText : QuickEditorCommand);
        return true;
    }

    private void OpenEditor(EditorFileSession session)
    {
        _editorSession = session;
        _editorPane = ActivePane;
        _editorMode = EditorMode.Normal;
        _editorPrefix = '\0';
        _editorPrompt = '\0';
        _editorSearch = "";
        _editorRegister = null;
        _editorPreferredColumn = null;
        // The same overlay hosts read-only quick preview and the editor. Limit
        // the latter to the active pane, including in four-pane layout.
        var pane = BorderOf(ActivePane);
        Grid.SetColumn(QuickPreviewOverlay, Grid.GetColumn(pane));
        Grid.SetRow(QuickPreviewOverlay, Grid.GetRow(pane));
        Grid.SetColumnSpan(QuickPreviewOverlay, 1);
        Grid.SetRowSpan(QuickPreviewOverlay, 1);
        QuickPreviewScroll.Visibility = Visibility.Collapsed;
        QuickEditorCommand.Visibility = Visibility.Collapsed;
        QuickEditorText.Visibility = Visibility.Visible;
        QuickEditorText.IsReadOnly = true;
        InputMethod.SetIsInputMethodEnabled(QuickEditorText, false);
        QuickEditorText.IsUndoEnabled = false;
        QuickEditorText.Text = session.Document.Text;
        QuickEditorText.IsUndoEnabled = true;
        QuickEditorText.Select(0, 0);
        QuickEditorText.ScrollToHome();
        QuickEditorText.TextChanged += Editor_TextChanged;
        QuickEditorText.SelectionChanged += Editor_CursorSelectionChanged;
        QuickEditorText.LayoutUpdated += Editor_CursorLayoutUpdated;
        QuickEditorText.PreviewMouseDown += Editor_PreviewMouseDown;
        QuickEditorText.GotKeyboardFocus += Editor_GotKeyboardFocus;
        QuickEditorCommand.GotKeyboardFocus += Editor_GotKeyboardFocus;
        UpdateEditorHeader();
        TryFocusEditor(_editorPane);
        // The editor covers this listing. Disabling its underlying controls
        // also prevents clicks through the overlay's margin and hidden focus.
        GridOf(_editorPane).IsEnabled = false;
        IconViewOf(_editorPane).IsEnabled = false;
        UpdateEditorCursor();
    }

    private void Editor_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_editorSession is not null && ActivePane != _editorPane)
            UpdateActivePane(GridOf(_editorPane));
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e) => UpdateEditorHeader();

    private void Editor_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_editorMode is EditorMode.Visual or EditorMode.VisualLine) SetEditorMode(EditorMode.Normal);
    }

    private void UpdateEditorHeader()
    {
        if (_editorSession is not { } session) return;
        var mode = _editorMode switch
        {
            EditorMode.Insert => "INSERT",
            EditorMode.Visual => "VISUAL",
            EditorMode.VisualLine => "VISUAL LINE",
            _ => "NORMAL"
        };
        var changed = session.IsDirty(QuickEditorText.Text) ? " *" : "";
        QuickPreviewMeta.Text = mode + changed;
    }

    private bool TryCloseEditor()
    {
        if (_editorSession is not { } session) return true;
        if (_editorClosePromptOpen) return false;
        var restoreEditorFocus = QuickPreviewOverlay.IsKeyboardFocusWithin;
        if (session.IsDirty(QuickEditorText.Text))
        {
            _editorClosePromptOpen = true;
            EditorUnsavedDialog.Choice decision;
            try
            {
                var dialog = new EditorUnsavedDialog(System.IO.Path.GetFileName(session.Path)) { Owner = this };
                dialog.ShowDialog();
                decision = dialog.Decision;
            }
            finally
            {
                _editorClosePromptOpen = false;
            }
            if (decision == EditorUnsavedDialog.Choice.Cancel) return false;
            if (decision == EditorUnsavedDialog.Choice.Save && !SaveEditor()) return false;
        }
        CloseEditor(restoreEditorFocus);
        return true;
    }

    private void CloseEditor(bool restoreEditorFocus = true)
    {
        QuickEditorText.GotKeyboardFocus -= Editor_GotKeyboardFocus;
        QuickEditorCommand.GotKeyboardFocus -= Editor_GotKeyboardFocus;
        GridOf(_editorPane).IsEnabled = true;
        IconViewOf(_editorPane).IsEnabled = true;
        // Move keyboard focus off the editor before collapsing its controls.
        // WPF can otherwise clear focus during the editor's visibility change.
        // The active pane may have changed while the editor was open, so return
        // to the pane that owns this editor when closing it from the keyboard.
        if (restoreEditorFocus)
        {
            UpdateActivePane(GridOf(_editorPane));
            FocusElement(_settings.ViewMode == ViewMode.Icons ? IconViewOf(_editorPane) : GridOf(_editorPane));
        }

        QuickEditorText.TextChanged -= Editor_TextChanged;
        QuickEditorText.SelectionChanged -= Editor_CursorSelectionChanged;
        QuickEditorText.LayoutUpdated -= Editor_CursorLayoutUpdated;
        QuickEditorText.PreviewMouseDown -= Editor_PreviewMouseDown;
        QuickEditorCursor.Visibility = Visibility.Collapsed;
        _editorSession = null;
        _editorPrefix = '\0';
        _editorPrompt = '\0';
        QuickEditorText.Visibility = Visibility.Collapsed;
        QuickEditorText.IsReadOnly = true;
        QuickEditorText.Text = "";
        QuickEditorCommand.Visibility = Visibility.Collapsed;
        QuickEditorCommand.Text = "";
        CloseQuickPreview();
        Grid.SetColumn(QuickPreviewOverlay, 0);
        Grid.SetRow(QuickPreviewOverlay, 0);
        Grid.SetColumnSpan(QuickPreviewOverlay, 3);
        Grid.SetRowSpan(QuickPreviewOverlay, 3);
        // The normal pane focus path retries selected-item focus while the
        // listing containers are realized, in both details and icons views.
        if (restoreEditorFocus)
        {
            var pane = _editorPane;
            FocusPane(pane);
            var focusAfterClose = Keyboard.FocusedElement;
            // Visibility changes can leave keyboard focus on the window or
            // clear it. Reacquire the listing even if its first focus failed.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            {
                if (_editorSession is null && IsActive && ActivePane == pane && !IsFocusInActiveListing() &&
                    (Keyboard.FocusedElement is null || Keyboard.FocusedElement == this ||
                        Keyboard.FocusedElement == focusAfterClose))
                    FocusPane(pane);
            }));
        }
    }

    private bool SaveEditor()
    {
        if (_editorSession is not { } session) return false;
        try
        {
            var warning = session.Save(QuickEditorText.Text);
            SetStatus(warning ?? Loc.F("Saved: {0}", session.Path));
            UpdateEditorHeader();
            if (warning is not null) new MessageDialog(Loc.T("Save file"), warning) { Owner = this }.ShowDialog();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or EncoderFallbackException)
        {
            SetStatus(ex.Message);
            new MessageDialog(Loc.T("Save failed"), ex.Message) { Owner = this }.ShowDialog();
            return false;
        }
    }

    private void SetEditorMode(EditorMode mode)
    {
        var position = EditorPosition();
        _editorMode = mode;
        _editorPrefix = '\0';
        QuickEditorText.IsReadOnly = mode != EditorMode.Insert;
        InputMethod.SetIsInputMethodEnabled(QuickEditorText, mode == EditorMode.Insert);
        QuickEditorText.Select(position, 0);
        UpdateEditorHeader();
        UpdateEditorCursor();
    }

    private void HandleEditorKey(KeyEventArgs e)
    {
        // Let the normal Windows close gesture reach Window_Closing.
        if (e.Key == Key.System && e.SystemKey == Key.F4) return;
        if (_editorPrompt != '\0')
        {
            if (!QuickEditorCommand.IsKeyboardFocusWithin) QuickEditorCommand.Focus();
            if (e.Key == Key.Escape)
            {
                CloseEditorPrompt();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                ExecuteEditorPrompt();
                e.Handled = true;
            }
            else if (e.Key == Key.Tab) e.Handled = true;
            return;
        }

        if (!QuickEditorText.IsKeyboardFocusWithin) QuickEditorText.Focus();
        if (_editorMode == EditorMode.Insert)
        {
            if (e.Key == Key.Escape)
            {
                SetEditorMode(EditorMode.Normal);
                var text = QuickEditorText.Text;
                var position = EditorPosition();
                if (position > EditorLineStart(text, position)) MoveEditor(PreviousEditorCharacter(text, position));
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_editorMode is EditorMode.Visual or EditorMode.VisualLine) SetEditorMode(EditorMode.Normal);
            else TryCloseEditor();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab)
        {
            HandleTabFocusCycle(Keyboard.Modifiers == ModifierKeys.Shift);
            e.Handled = true;
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.Control && e.Key == Key.R)
        {
            UndoEditor(redo: true);
            e.Handled = true;
            return;
        }
        if (modifiers == ModifierKeys.Control && e.Key is Key.Home or Key.End)
        {
            MoveEditor(e.Key == Key.Home ? 0 : QuickEditorText.Text.Length);
            e.Handled = true;
            return;
        }
        if (modifiers == ModifierKeys.Control && e.Key == Key.C) return;
        if (e.Key is Key.LeftShift or Key.RightShift) return;

        // Layout-dependent command punctuation is recognized in PreviewTextInput.
        if (e.Key is Key.Oem1 or Key.Oem2 or Key.OemPlus or Key.Oem7 or Key.ImeProcessed) return;
        var key = modifiers switch
        {
            ModifierKeys.None when (int)e.Key >= (int)Key.A && (int)e.Key <= (int)Key.Z => (char)('a' + ((int)e.Key - (int)Key.A)),
            ModifierKeys.Shift when e.Key is Key.G or Key.V or Key.N => (char)('A' + ((int)e.Key - (int)Key.A)),
            ModifierKeys.None when e.Key == Key.Left => 'h',
            ModifierKeys.None when e.Key == Key.Right => 'l',
            ModifierKeys.None when e.Key == Key.Up => 'k',
            ModifierKeys.None when e.Key == Key.Down => 'j',
            _ => '\0'
        };
        if (e.Key == Key.Home) MoveEditor(EditorLineStart(QuickEditorText.Text, EditorPosition()));
        else if (e.Key == Key.End) MoveEditor(EditorLineEnd(QuickEditorText.Text, EditorPosition()));
        else if (!e.IsRepeat || key is 'h' or 'j' or 'k' or 'l' or 'w' or 'b') HandleEditorNormalKey(key);
        e.Handled = true;
    }

    private void HandleEditorNormalKey(char key)
    {
        var prefix = _editorPrefix;
        _editorPrefix = '\0';
        switch (prefix, key)
        {
            case ('g', 'g'): MoveEditor(0); return;
            case ('d', 'd'): YankEditorLine(delete: true); return;
            case ('y', 'y'): YankEditorLine(delete: false); return;
        }

        var text = QuickEditorText.Text;
        var position = EditorPosition();
        switch (key)
        {
            case 'h': MoveEditor(Math.Max(EditorLineStart(text, position), PreviousEditorCharacter(text, position))); return;
            case 'l': MoveEditor(Math.Min(EditorLineEnd(text, position), NextEditorCharacter(text, position))); return;
            case 'j': MoveEditorVertical(1); return;
            case 'k': MoveEditorVertical(-1); return;
            case 'w': MoveEditor(NextEditorWord(text, position)); return;
            case 'b': MoveEditor(PreviousEditorWord(text, position)); return;
            case 'G': MoveEditor(EditorLineStart(text, text.Length)); return;
            case 'g': _editorPrefix = key; return;
            case 'v': ToggleEditorVisual(EditorMode.Visual); return;
            case 'V': ToggleEditorVisual(EditorMode.VisualLine); return;
            case 'n': FindEditorText(backwards: false); return;
            case 'N': FindEditorText(backwards: true); return;
        }
        if (_editorMode is EditorMode.Visual or EditorMode.VisualLine)
        {
            if (key is 'd' or 'y') YankEditorSelection(delete: key == 'd');
            else if (key == 'p') PasteEditor();
            return;
        }

        switch (key)
        {
            case 'i': SetEditorMode(EditorMode.Insert); break;
            case 'a': MoveEditor(Math.Min(EditorLineEnd(text, position), NextEditorCharacter(text, position))); SetEditorMode(EditorMode.Insert); break;
            case 'o': OpenEditorLine(); break;
            case 'd':
            case 'y': _editorPrefix = key; break;
            case 'p': PasteEditor(); break;
            case 'u': UndoEditor(redo: false); break;
        }
    }

    private bool HandleEditorTextInput(string text)
    {
        if (_editorMode == EditorMode.Insert || _editorPrompt != '\0') return false;
        if (text is ":" or "/") OpenEditorPrompt(text[0]);
        return true;
    }

    private void OpenEditorPrompt(char prefix)
    {
        _editorPrompt = prefix;
        _editorPrefix = '\0';
        QuickEditorCommand.Text = prefix.ToString();
        QuickEditorCommand.Visibility = Visibility.Visible;
        QuickEditorCommand.Focus();
        QuickEditorCommand.CaretIndex = 1;
    }

    private void CloseEditorPrompt()
    {
        _editorPrompt = '\0';
        QuickEditorCommand.Visibility = Visibility.Collapsed;
        QuickEditorCommand.Text = "";
        QuickEditorText.Focus();
    }

    private void ExecuteEditorPrompt()
    {
        var prefix = _editorPrompt;
        var command = QuickEditorCommand.Text;
        if (command.StartsWith(prefix)) command = command[1..];
        CloseEditorPrompt();
        if (prefix == '/')
        {
            if (command.Length > 0) _editorSearch = command;
            FindEditorText(backwards: false);
            return;
        }
        switch (command.Trim())
        {
            case "w": SaveEditor(); break;
            case "wq": if (SaveEditor()) CloseEditor(); break;
            case "q": TryCloseEditor(); break;
            case "q!": CloseEditor(); break;
            default: SetStatus(Loc.F("Unknown editor command: {0}", command)); break;
        }
    }
}
