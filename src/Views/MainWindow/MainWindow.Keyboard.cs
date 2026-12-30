using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Tfx;

public partial class MainWindow
{
    private static readonly Dictionary<string, string> DefaultShortcutText = new(StringComparer.OrdinalIgnoreCase)
    {
        ["reload"] = "f5",
        ["openTerminal"] = "ctrl+shift+t",
        ["togglePreview"] = "ctrl+shift+p",
        ["toggleFolderTree"] = "ctrl+b",
        ["collapseFolders"] = "ctrl+shift+b",
        ["toggleRendered"] = "ctrl+shift+r",
        ["loadExternalImages"] = "ctrl+shift+i",
        ["toggleSplit"] = "ctrl+backslash",
        ["toggleHorizontalSplit"] = "ctrl+shift+backslash",
        ["swapPanes"] = "ctrl+shift+x",
        ["focusSearch"] = "ctrl+f",
        ["focusFilePane"] = "ctrl+1",
        ["focusTerminal"] = "ctrl+2",
        ["toggleHidden"] = "ctrl+shift+.",
        ["goBack"] = "alt+left",
        ["goForward"] = "alt+right",
        ["goUp"] = "alt+up",
        ["openItem"] = "enter",
        ["newFolder"] = "ctrl+shift+n",
        ["newFile"] = "ctrl+n",
        ["rename"] = "f2",
        ["moveToTrash"] = "delete",
        ["compressToZip"] = "ctrl+k",
        ["extractZip"] = "ctrl+shift+e",
        ["copyItems"] = "ctrl+c",
        ["cutItems"] = "ctrl+x",
        ["pasteItems"] = "ctrl+v",
        ["pasteAsText"] = "ctrl+shift+v",
        ["selectAll"] = "ctrl+a",
        ["newTab"] = "ctrl+t",
        ["closeTab"] = "ctrl+w",
        ["nextTab"] = "ctrl+shift+]",
        ["prevTab"] = "ctrl+shift+[",
        ["toggleTerminal"] = "ctrl+j",
        ["quit"] = "ctrl+q",
        ["editConfig"] = "ctrl+,",
        ["showProperties"] = "alt+enter",
        ["quickPreview"] = "space",
        ["undoFileOperation"] = "ctrl+z",
        ["redoFileOperation"] = "ctrl+y",
    };

    private bool InArchiveContext => ArchivePath.Contains(GetCurrentPath(_activeGrid));

    private bool IsShortcut(string action, KeyEventArgs e) =>
        _shortcuts.TryGetValue(action, out var shortcut) && shortcut.Matches(e);

    private string ShortcutText(string action) =>
        _shortcuts.TryGetValue(action, out var shortcut) ? shortcut.DisplayText : "";

    /// <summary>
    /// True while keyboard focus is inside the built-in terminal pane. The
    /// terminal owns all keystrokes (they're written to the shell), so the
    /// window-level shortcut handlers must not intercept anything except the
    /// terminal toggle and the shortcut that returns focus to the file list.
    /// </summary>
    private bool IsFocusInTerminal()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        // WebView2 hosts a native child HWND, so WPF keyboard focus alone can
        // miss focus in the terminal (including forwarded accelerator events).
        return TerminalHost?.Visibility == Visibility.Visible
            && (((IKeyboardInputSink)Terminal).HasFocusWithin() || IsInside(focused, Terminal));
    }

    private bool IsTerminalKeyEvent(KeyEventArgs e) => IsFocusInTerminal()
        || (TerminalHost?.Visibility == Visibility.Visible && IsInside(e.OriginalSource as DependencyObject, Terminal));

    /// <summary>
    /// Runs the first user-defined command whose shortcut matches and whose
    /// filters (extension / target / selection / git) match the current context.
    /// Returns true if one was run.
    /// </summary>
    private bool TryRunCommandShortcut(KeyEventArgs e)
    {
        if (_config.Commands.Count == 0)
        {
            return false;
        }

        var selection = ActiveSelectedItems().Where(i => !i.IsParent).ToList();
        bool? isGitRepo = null;
        foreach (var command in _config.Commands)
        {
            if (command.Shortcut is { } sc && sc.Matches(e) &&
                CommandRunner.Matches(command, selection, command.RequireGit &&
                    (isGitRepo ??= GitWorkingTree.FindRoot(PathOf(ActivePane)) is not null)))
            {
                ExecuteUserCommand(command, selection);
                return true;
            }
        }
        return false;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        // The inline editor owns keys only while it has focus.
        if (_editorSession is not null && QuickPreviewOverlay.IsKeyboardFocusWithin) return;

        if (IsTerminalKeyEvent(e))
        {
            if (IsShortcut("toggleTerminal", e))
            {
                if (!e.IsRepeat) ToggleTerminalPane();
                e.Handled = true;
            }
            else if (IsShortcut("focusFilePane", e))
            {
                // Move focus back to the file list. Primary path while the
                // terminal is focused is the xterm page forwarding a "focusFiles"
                // message (WebView2 owns most keys); this is a WPF fallback.
                FocusActiveFilePane();
                e.Handled = true;
            }
            return;
        }

        if (NativePreviewOwnsKey(e))
        {
            return;
        }

        // User-defined command shortcuts take precedence so they can be bound
        // freely. Only fire when the current context matches the command's
        // filters (same check as the context menu).
        var listingAvailable = !EditorOwnsPane(ActivePane);
        if (listingAvailable && TryRunCommandShortcut(e))
        {
            e.Handled = true;
            return;
        }

        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        // Clipboard / select-all must stay with a focused TextBox (preview,
        // search box, inline rename). WPF translates the TextBox's own
        // Ctrl+A/C/X/V command gestures only AFTER this bubbling handler runs
        // unhandled, so stealing them here would break text editing.
        var inTextBox = Keyboard.FocusedElement is TextBox;

        // Esc anywhere outside a text box leaves subfolder-search mode, so
        // the walk can be stopped from the results list too (the search box
        // handles its own Esc; rename / address-bar editing keep theirs).
        if (e.Key == Key.Escape && !inTextBox && _subfolderSearchShown)
        {
            LeaveSubfolderSearch();
            FocusActiveListing();
            e.Handled = true;
            return;
        }

        if (IsShortcut("focusSearch", e))
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (IsShortcut("focusFilePane", e))
        {
            FocusActiveFilePane();
            e.Handled = true;
        }
        else if (IsShortcut("focusTerminal", e))
        {
            FocusTerminalPane();
            e.Handled = true;
        }
        else if (e.Key == Key.F4)
        {
            GetActivePathBar().EnterEditMode();
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("newFile", e))
        {
            if (!InArchiveContext) NewFile();
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("newFolder", e))
        {
            if (!InArchiveContext) NewFolder();
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("compressToZip", e))
        {
            if (!InArchiveContext) CompressSelection();
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("extractZip", e))
        {
            if (!InArchiveContext) ExtractSelectedArchives();
            e.Handled = true;
        }
        else if (IsShortcut("reload", e))
        {
            Reload(_activeGrid);
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("copyItems", e) && !inTextBox)
        {
            CopySelection(false);
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("cutItems", e) && !inTextBox)
        {
            if (!InArchiveContext) CopySelection(true);
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("pasteItems", e) && !inTextBox)
        {
            if (!InArchiveContext) PasteIntoActivePane();
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("selectAll", e) && !inTextBox)
        {
            if (_settings.ViewMode == ViewMode.Icons)
            {
                IconViewOf(ActivePane).SelectAll();
            }
            else
            {
                _activeGrid.SelectAll();
            }
            e.Handled = true;
        }
        else if (IsShortcut("goBack", e))
        {
            NavigateBack();
            e.Handled = true;
        }
        else if (IsShortcut("goForward", e))
        {
            NavigateForward();
            e.Handled = true;
        }
        else if (IsShortcut("goUp", e))
        {
            NavigateParent();
            e.Handled = true;
        }
        else if (IsShortcut("openTerminal", e))
        {
            if (!InArchiveContext) OpenTerminal();
            e.Handled = true;
        }
        else if (IsShortcut("toggleHidden", e))
        {
            ToggleHidden();
            e.Handled = true;
        }
        else if (IsShortcut("toggleSplit", e))
        {
            ToggleSplit();
            e.Handled = true;
        }
        else if (IsShortcut("toggleHorizontalSplit", e))
        {
            ToggleHorizontalSplit();
            e.Handled = true;
        }
        else if (IsShortcut("togglePreview", e))
        {
            TogglePreview();
            e.Handled = true;
        }
        else if (IsShortcut("toggleFolderTree", e))
        {
            ToggleFolderTree();
            e.Handled = true;
        }
        else if (IsShortcut("collapseFolders", e))
        {
            CollapseAllFolders();
            e.Handled = true;
        }
        else if (IsShortcut("toggleRendered", e) && RenderedToggle.IsVisible)
        {
            // Flip the toggle, then run its handler (which reads IsChecked).
            RenderedToggle.IsChecked = RenderedToggle.IsChecked != true;
            RenderedToggle_Click(RenderedToggle, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (IsShortcut("loadExternalImages", e) && LoadImagesButton.IsVisible)
        {
            LoadImages_Click(LoadImagesButton, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (IsShortcut("swapPanes", e))
        {
            SwapPanes();
            e.Handled = true;
        }
        else if (IsShortcut("newTab", e))
        {
            NewTabInActivePane();
            e.Handled = true;
        }
        else if (IsShortcut("closeTab", e))
        {
            CloseActiveTab();
            e.Handled = true;
        }
        else if (IsShortcut("nextTab", e))
        {
            CycleTab(1);
            e.Handled = true;
        }
        else if (IsShortcut("prevTab", e))
        {
            CycleTab(-1);
            e.Handled = true;
        }
        else if (IsShortcut("toggleTerminal", e))
        {
            if (!e.IsRepeat) ToggleTerminalPane();
            e.Handled = true;
        }
        else if (IsShortcut("quit", e))
        {
            // Closing the window runs Window_Closing (saves session, tears down
            // the terminal). Skipped while the terminal is focused so the shell
            // keeps Ctrl+Q (XON/XOFF flow control).
            Close();
            e.Handled = true;
        }
        else if (IsShortcut("editConfig", e))
        {
            OpenConfigInEditor();
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("showProperties", e))
        {
            ShowPropertiesDialog();
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("moveToTrash", e))
        {
            if (!InArchiveContext)
            {
                if (shift)
                {
                    DeletePermanently();
                }
                else
                {
                    MoveSelectionToTrash();
                }
            }
            e.Handled = true;
        }
        else if (listingAvailable && IsShortcut("rename", e) && _activeGrid.SelectedItem is FileItem renameItem && !renameItem.IsParent)
        {
            if (!InArchiveContext) StartRename(_activeGrid, renameItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Back)
        {
            NavigateParent();
            e.Handled = true;
        }
        else if (e.Key == Key.Left || e.Key == Key.Right)
        {
            // Left / Right move focus between file panes only when focus is
            // already inside a pane. From the toolbar, folder tree, search
            // box, etc. these keys fall through to default behavior.
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (!IsInsidePane(focused, ActivePane)) return;

            Pane? target = (ActivePane, e.Key) switch
            {
                (Pane.Right, Key.Left) => Pane.Left,
                (Pane.Left, Key.Right) => Pane.Right,
                (Pane.BottomRight, Key.Left) => Pane.BottomLeft,
                (Pane.BottomLeft, Key.Right) => Pane.BottomRight,
                _ => null
            };
            if (target is { } pane && IsPaneVisible(pane))
            {
                FocusPane(pane);
                e.Handled = true;
            }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ResetListingVimPrefixIfInterrupted(e);
        if (_editorSession is not null && QuickPreviewOverlay.IsKeyboardFocusWithin)
        {
            HandleEditorKey(e);
            return;
        }

        // When the terminal has focus it consumes every key itself (forwarded
        // to the shell). Don't let the window-level navigation / selection
        // shortcuts steal Enter, arrows, Tab, etc.
        if (IsTerminalKeyEvent(e))
        {
            return;
        }

        if (HandlePreviewBoundaryKey(e))
        {
            e.Handled = true;
            return;
        }

        // WebView2 and the CSV grid have their own document navigation. In
        // particular, native WebView2 focus can outlive WPF's listing focus.
        if (NativePreviewOwnsKey(e))
        {
            return;
        }

        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var inTextBox = Keyboard.FocusedElement is TextBox;

        if (HandleQuickPreviewKey(e, inTextBox))
        {
            e.Handled = true;
            return;
        }

        // Clipboard copy / cut / paste for the file list, handled in the tunneling
        // pass so the DataGrid's built-in Ctrl+C (and any other control handling)
        // can't intercept them before the bubbling Window_KeyDown runs.
        if (!inTextBox && IsFocusInActiveListing())
        {
            if (IsShortcut("undoFileOperation", e))
            {
                if (!e.IsRepeat) UndoFileOperation();
                e.Handled = true;
                return;
            }
            if (IsShortcut("redoFileOperation", e))
            {
                if (!e.IsRepeat) RedoFileOperation();
                e.Handled = true;
                return;
            }
            if (IsShortcut("copyItems", e))
            {
                CopySelection(false);
                e.Handled = true;
                return;
            }
            if (IsShortcut("cutItems", e))
            {
                if (!InArchiveContext) CopySelection(true);
                e.Handled = true;
                return;
            }
            if (IsShortcut("pasteItems", e))
            {
                if (!InArchiveContext) PasteIntoActivePane();
                e.Handled = true;
                return;
            }
            if (IsShortcut("pasteAsText", e))
            {
                if (!InArchiveContext) PasteAsPlainText();
                e.Handled = true;
                return;
            }
        }

        // Alt+Left / Alt+Right / Alt+Up navigation. WPF delivers Alt combos as
        // Key.System (real key in SystemKey), and the DataGrid / ListBox can
        // consume arrow keys via bubbling before the bubbling Window_KeyDown
        // ever runs. Handling them here in the tunneling preview pass — which
        // fires on the Window before any pane control — makes them reliable.
        if (!inTextBox && e.Key == Key.System && e.SystemKey is Key.Left or Key.Right or Key.Up)
        {
            if (IsShortcut("goBack", e))
            {
                NavigateBack();
                e.Handled = true;
                return;
            }
            if (IsShortcut("goForward", e))
            {
                NavigateForward();
                e.Handled = true;
                return;
            }
            if (IsShortcut("goUp", e))
            {
                NavigateParent();
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Tab && !inTextBox)
        {
            if (HandleTabFocusCycle(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
            {
                e.Handled = true;
            }
            return;
        }

        if (ctrl && e.Key == Key.L && !inTextBox)
        {
            GetActivePathBar().EnterEditMode();
            e.Handled = true;
            return;
        }

        // Keyboard focus can be on a toolbar button or another non-listing
        // control while the editor still covers the active pane. Do not send
        // file-list navigation or destructive commands to that hidden list.
        if (EditorOwnsPane(ActivePane)) return;

        // Always own Up / Down / PageUp / PageDown while focus is anywhere
        // inside the active pane (container, row, or cell). Relying on the
        // DataGrid / ListBox built-in handler races with focus settling after
        // a Tab switch — sometimes focus ends up on the container and the
        // built-in handler does nothing. Intercepting here makes navigation
        // deterministic regardless of where focus landed inside the pane.
        // Shift extends the selection (range); otherwise it is a single move.
        // Icon mode also owns Left / Right (they move within the row there;
        // in details mode they keep switching panes via Window_KeyDown).
        var listingNavKey = e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown
            || (_settings.ViewMode == ViewMode.Icons && e.Key is Key.Left or Key.Right);
        if (!inTextBox && listingNavKey
            && (IsFocusInActiveListing() || ShouldStartListingNavigation()))
        {
            var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            MoveActiveListingSelection(e.Key, shift);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete && !inTextBox)
        {
            if (!InArchiveContext)
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    DeletePermanently();
                }
                else
                {
                    MoveSelectionToTrash();
                }
            }
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.Enter || IsShortcut("openItem", e)) && !inTextBox && _activeGrid.SelectedItem is FileItem item)
        {
            OpenItem(_activeGrid, item);
            e.Handled = true;
            return;
        }

        if (HandleListingVimKey(e, inTextBox)) e.Handled = true;
    }

    private bool NativePreviewOwnsKey(KeyEventArgs e)
    {
        if (!IsFocusInNativePreview()) return false;
        var modifiers = Keyboard.Modifiers;
        return IsPreviewBoundaryKey(e)
            || (modifiers == ModifierKeys.Control && e.Key is Key.A or Key.C or Key.X or Key.V or Key.Z or Key.Y)
            || ((modifiers is ModifierKeys.None or ModifierKeys.Shift) &&
                e.Key is Key.Enter or Key.Delete or Key.Back or Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Space);
    }

    private bool IsFocusInActiveListing()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (_settings.ViewMode == ViewMode.Icons)
        {
            return IsInside(focused, IconViewOf(ActivePane));
        }

        return IsInside(focused, _activeGrid);
    }

    /// <summary>
    /// True when an Up / Down press should "adopt" the active listing even though
    /// focus isn't inside it — specifically when nothing is selected there and
    /// focus is somewhere neutral (not the folder tree, search box, terminal, or
    /// the other pane). This makes Down land on the ".." row when the listing has
    /// no current selection.
    /// </summary>
    private bool ShouldStartListingNavigation()
    {
        if (ActiveListingSelectedItem() is not null)
        {
            return false;
        }

        var focused = Keyboard.FocusedElement as DependencyObject;
        // Don't steal arrows from the folder tree or the inactive pane's listing.
        if (IsInside(focused, FolderTree)
            || VisiblePanes.Any(pane => pane != ActivePane && IsInsidePane(focused, pane)))
        {
            return false;
        }
        return true;
    }

    private object? ActiveListingSelectedItem() =>
        _settings.ViewMode == ViewMode.Icons
            ? IconViewOf(ActivePane).SelectedItem
            : _activeGrid.SelectedItem;

    private bool HandleTabFocusCycle(bool backwards)
    {
        var panes = VisiblePanes.ToArray();
        if (panes.Length <= 1) return false;

        var focused = Keyboard.FocusedElement as DependencyObject;
        var index = _editorSession is not null && QuickPreviewOverlay.IsKeyboardFocusWithin
            ? Array.IndexOf(panes, _editorPane)
            : Array.FindIndex(panes, pane => IsInsidePane(focused, pane));
        if (index < 0) return false;

        var direction = backwards ? -1 : 1;
        FocusPane(panes[(index + direction + panes.Length) % panes.Length]);
        return true;
    }

    private bool IsInsidePane(DependencyObject? focused, Pane pane) =>
        focused is not null && (IsInside(focused, GridOf(pane)) || IsInside(focused, IconViewOf(pane)));

    /// <summary>Moves keyboard focus to the active file listing.</summary>
    private void FocusActiveFilePane() => FocusPane(ActivePane);

    /// <summary>
    /// Moves keyboard focus into the built-in terminal pane. Opens the pane first
    /// if it is hidden (which also focuses it).
    /// </summary>
    private void FocusTerminalPane()
    {
        if (TerminalHost.Visibility == Visibility.Visible)
        {
            Terminal.Focus();
            PostToTerminal(new { type = "focus" });
        }
        else
        {
            // Hidden → open it; SetTerminalVisible(true) focuses the shell.
            ToggleTerminalPane();
        }
    }

    private void FocusPane(Pane pane)
    {
        var grid = GridOf(pane);
        var iconView = IconViewOf(pane);
        UpdateActivePane(grid);
        if (TryFocusEditor(pane)) return;
        ResumeListingPreview();

        // Ensure something is selected so Up / Down have a starting point.
        if (_settings.ViewMode == ViewMode.Icons)
        {
            if (iconView.SelectedItem is null && iconView.Items.Count > 0)
            {
                iconView.SelectedIndex = 0;
            }
        }
        else
        {
            if (grid.SelectedItem is null && grid.Items.Count > 0)
            {
                grid.SelectedIndex = 0;
            }
        }

        var selected = _settings.ViewMode == ViewMode.Icons
            ? iconView.SelectedItem as FileItem
            : grid.SelectedItem as FileItem;
        if (selected is not null)
        {
            // Use the queued variant: the single-shot version sometimes fires
            // before the DataGrid row container is realized after a Tab focus
            // switch, leaving focus on the container instead of the row. The
            // queued version retries at Input / ContextIdle / ApplicationIdle
            // priorities so the row receives focus once it exists.
            FocusSelectedListingItem(grid, iconView, selected);
        }
        else
        {
            FocusElement(_settings.ViewMode == ViewMode.Icons ? iconView : grid);
        }
    }

    private void FocusView(IInputElement element)
    {
        if (element is DataGrid grid)
        {
            if (grid.SelectedItem == null && grid.Items.Count > 0)
            {
                grid.SelectedIndex = 0;
            }
            grid.Focus();
            UpdateActivePane(grid);
        }
        else if (element is TreeView tree)
        {
            if (tree.SelectedItem is TreeViewItem selected)
            {
                selected.Focus();
            }
            else
            {
                tree.Focus();
            }
        }
        else
        {
            element.Focus();
        }
    }

    private static bool IsInside(DependencyObject? element, DependencyObject ancestor)
    {
        while (element != null)
        {
            if (element == ancestor)
            {
                return true;
            }

            DependencyObject? parent = null;
            if (element is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                parent = VisualTreeHelper.GetParent(element);
            }
            parent ??= LogicalTreeHelper.GetParent(element);
            element = parent;
        }
        return false;
    }
}
