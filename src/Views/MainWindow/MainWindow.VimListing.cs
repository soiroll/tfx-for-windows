using System.Windows.Input;

namespace Tfx;

public partial class MainWindow
{
    private char _vimListingPrefix;
    private DateTime _vimListingPrefixTime;
    private Pane _vimListingPrefixPane;
    private FileItem[] _vimListingPrefixSelection = [];

    private void ResetListingVimPrefix()
    {
        if (_vimListingPrefix != '\0') PreviewMouseDown -= ClearListingVimPrefixOnMouse;
        _vimListingPrefix = '\0';
        _vimListingPrefixSelection = [];
    }

    private void ClearListingVimPrefixOnMouse(object sender, MouseButtonEventArgs e) => ResetListingVimPrefix();

    private void ResetListingVimPrefixIfInterrupted(KeyEventArgs e)
    {
        if (_vimListingPrefix == '\0') return;
        var continuation = _vimListingPrefix switch
        {
            'g' => e.Key is Key.G or Key.T or Key.LeftShift or Key.RightShift,
            'd' => e.Key == Key.D,
            'y' => e.Key == Key.Y,
            _ => false
        };
        if (!continuation || !IsFocusInActiveListing() || ActivePane != _vimListingPrefixPane ||
            DateTime.UtcNow - _vimListingPrefixTime > TypeAheadTimeout ||
            !ActiveSelectedItems().SequenceEqual(_vimListingPrefixSelection))
            ResetListingVimPrefix();
    }

    private bool HandleListingVimKey(KeyEventArgs e, bool inTextBox)
    {
        if (!_config.VimEnabled || inTextBox || !IsFocusInActiveListing() ||
            _shortcuts.Values.Any(shortcut => shortcut.Matches(e)))
        {
            ResetListingVimPrefix();
            return false;
        }

        var modifiers = Keyboard.Modifiers;
        if (e.Key is Key.LeftShift or Key.RightShift) return false;
        if ((modifiers is ModifierKeys.None or ModifierKeys.Shift) && InputMethod.Current.ImeState == InputMethodState.On)
        {
            ResetListingVimPrefix();
            return false;
        }
        var key = modifiers switch
        {
            ModifierKeys.None when (int)e.Key >= (int)Key.A && (int)e.Key <= (int)Key.Z => (char)('a' + ((int)e.Key - (int)Key.A)),
            ModifierKeys.Shift when e.Key is Key.G or Key.T => (char)('A' + ((int)e.Key - (int)Key.A)),
            ModifierKeys.None when e.Key == Key.Oem2 => '/',
            ModifierKeys.Control when e.Key == Key.R => '\u0012',
            _ => '\0'
        };
        if (key == '\0')
        {
            ResetListingVimPrefix();
            return false;
        }

        // Configured command gestures win when their normal context filters match.
        // Do this before consuming printable keys in the tunneling pass.
        if (TryRunCommandShortcut(e))
        {
            ResetListingVimPrefix();
            return true;
        }

        if (DateTime.UtcNow - _vimListingPrefixTime > TypeAheadTimeout) ResetListingVimPrefix();
        if (e.IsRepeat && key is not ('j' or 'k'))
            return _vimListingPrefix != '\0' || key is 'g' or 'y' or 'd' or 'h' or 'l' or 'G' or 'x' or 'p' or 'r' or 'o' or 'u' or '\u0012' or '/';
        var prefix = _vimListingPrefix;
        ResetListingVimPrefix();
        switch (prefix, key)
        {
            case ('g', 'g'):
                SelectVimListingBoundary(last: false);
                break;
            case ('g', 't'):
                CycleTab(1);
                break;
            case ('g', 'T'):
                CycleTab(-1);
                break;
            case ('y', 'y'):
                CopySelection(false);
                break;
            case ('d', 'd'):
                if (!InArchiveContext) MoveSelectionToTrash();
                break;
            default:
                if (!HandleListingVimSingleKey(key)) return false;
                break;
        }

        ResetTypeAhead(restoreStatus: true);
        return true;
    }

    private bool HandleListingVimSingleKey(char key)
    {
        switch (key)
        {
            case 'g':
            case 'y':
            case 'd':
                _vimListingPrefix = key;
                _vimListingPrefixTime = DateTime.UtcNow;
                _vimListingPrefixPane = ActivePane;
                _vimListingPrefixSelection = ActiveSelectedItems().ToArray();
                PreviewMouseDown += ClearListingVimPrefixOnMouse;
                return true;
            case 'j': MoveActiveListingSelection(Key.Down); return true;
            case 'k': MoveActiveListingSelection(Key.Up); return true;
            case 'h': NavigateParent(); return true;
            case 'l':
                if (ActiveListingSelectedItem() is FileItem item &&
                    (item.IsDirectory || ArchivePath.IsZipFile(item.FullPath)))
                    OpenItem(_activeGrid, item);
                return true;
            case 'G': SelectVimListingBoundary(last: true); return true;
            case 'x': if (!InArchiveContext) CopySelection(true); return true;
            case 'p': if (!InArchiveContext) PasteIntoActivePane(); return true;
            case 'r':
                if (!InArchiveContext && ActiveListingSelectedItem() is FileItem { IsParent: false } renameItem)
                {
                    CloseQuickPreview();
                    StartRename(_activeGrid, renameItem);
                }
                return true;
            case 'o':
                if (!InArchiveContext)
                {
                    CloseQuickPreview();
                    NewFile();
                }
                return true;
            case 'u': UndoFileOperation(); return true;
            case '\u0012': RedoFileOperation(); return true;
            case '/': SearchBox.Focus(); SearchBox.SelectAll(); return true;
            default: return false;
        }
    }

    private void SelectVimListingBoundary(bool last)
    {
        var items = _settings.ViewMode == ViewMode.Icons ? IconViewOf(ActivePane).Items : _activeGrid.Items;
        SelectAndFocusActiveIndex(last ? items.Count - 1 : 0);
        SchedulePreviewUpdate(ActiveSelectedItems());
        UpdateStatus();
    }
}
