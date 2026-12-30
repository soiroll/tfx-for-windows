namespace Tfx;

public partial class MainWindow
{
    private int EditorPosition() => _editorMode is EditorMode.Visual or EditorMode.VisualLine
        ? _editorVisualPosition : QuickEditorText.CaretIndex;

    private static int EditorLineStart(string text, int position)
    {
        while (position > 0 && text[position - 1] is not ('\r' or '\n')) position--;
        return position;
    }

    private static int EditorLineEnd(string text, int position)
    {
        while (position < text.Length && text[position] is not ('\r' or '\n')) position++;
        return position;
    }

    private static int EditorLineEndWithNewline(string text, int position)
    {
        var end = EditorLineEnd(text, position);
        return end < text.Length ? NextEditorCharacter(text, end) : end;
    }

    private static int NextEditorCharacter(string text, int position)
    {
        if (position >= text.Length) return text.Length;
        if (position + 1 < text.Length &&
            (char.IsSurrogatePair(text[position], text[position + 1]) ||
             (text[position] == '\r' && text[position + 1] == '\n'))) return position + 2;
        return position + 1;
    }

    private static int PreviousEditorCharacter(string text, int position)
    {
        if (position <= 0) return 0;
        if (position > 1 &&
            (char.IsSurrogatePair(text[position - 2], text[position - 1]) ||
             (text[position - 2] == '\r' && text[position - 1] == '\n'))) return position - 2;
        return position - 1;
    }

    private static int EditorWordClass(string text, int position)
    {
        var character = text[position];
        if (char.IsWhiteSpace(character)) return 0;
        return char.IsLetterOrDigit(character) || character == '_' || char.IsSurrogate(character) ? 1 : 2;
    }

    private static int NextEditorWord(string text, int position)
    {
        if (position >= text.Length) return text.Length;
        var wordClass = EditorWordClass(text, position);
        while (position < text.Length && EditorWordClass(text, position) == wordClass)
            position = NextEditorCharacter(text, position);
        while (position < text.Length && EditorWordClass(text, position) == 0)
            position = NextEditorCharacter(text, position);
        return position;
    }

    private static int PreviousEditorWord(string text, int position)
    {
        if (position <= 0) return 0;
        position = PreviousEditorCharacter(text, position);
        while (position > 0 && EditorWordClass(text, position) == 0)
            position = PreviousEditorCharacter(text, position);
        var wordClass = EditorWordClass(text, position);
        while (position > 0)
        {
            var previous = PreviousEditorCharacter(text, position);
            if (EditorWordClass(text, previous) != wordClass) break;
            position = previous;
        }
        return position;
    }

    private void MoveEditor(int position, bool preserveColumn = false)
    {
        if (!preserveColumn) _editorPreferredColumn = null;
        var text = QuickEditorText.Text;
        position = Math.Clamp(position, 0, text.Length);
        if (_editorMode is EditorMode.Visual or EditorMode.VisualLine)
        {
            _editorVisualPosition = position;
            var start = Math.Min(_editorVisualAnchor, position);
            var end = Math.Max(_editorVisualAnchor, position);
            if (_editorMode == EditorMode.VisualLine)
            {
                start = EditorLineStart(text, start);
                end = EditorLineEndWithNewline(text, end);
            }
            else
            {
                end = NextEditorCharacter(text, end);
            }
            QuickEditorText.Select(start, end - start);
        }
        else QuickEditorText.Select(position, 0);
        UpdateEditorCursor();
    }

    private void MoveEditorVertical(int direction)
    {
        var text = QuickEditorText.Text;
        var position = EditorPosition();
        var start = EditorLineStart(text, position);
        var column = _editorPreferredColumn ??= position - start;
        if (direction < 0 && start == 0) return;
        var end = EditorLineEnd(text, position);
        if (direction > 0 && end == text.Length) return;
        var targetStart = direction > 0 ? NextEditorCharacter(text, end)
            : EditorLineStart(text, PreviousEditorCharacter(text, start));
        var targetEnd = EditorLineEnd(text, targetStart);
        var target = Math.Min(targetStart + column, targetEnd);
        if (target < text.Length && char.IsLowSurrogate(text[target])) target--;
        MoveEditor(target, preserveColumn: true);
    }

    private void ToggleEditorVisual(EditorMode mode)
    {
        if (_editorMode == mode)
        {
            SetEditorMode(EditorMode.Normal);
            return;
        }
        var position = EditorPosition();
        if (_editorMode is not (EditorMode.Visual or EditorMode.VisualLine)) _editorVisualAnchor = position;
        _editorVisualPosition = position;
        _editorMode = mode;
        MoveEditor(position);
        UpdateEditorHeader();
    }

    private void ReplaceEditorRange(int start, int length, string replacement)
    {
        var wasReadOnly = QuickEditorText.IsReadOnly;
        QuickEditorText.IsReadOnly = false;
        QuickEditorText.BeginChange();
        try
        {
            QuickEditorText.Select(start, length);
            QuickEditorText.SelectedText = replacement;
        }
        finally
        {
            QuickEditorText.EndChange();
            QuickEditorText.IsReadOnly = wasReadOnly;
        }
    }

    private void OpenEditorLine()
    {
        var text = QuickEditorText.Text;
        var end = EditorLineEnd(text, EditorPosition());
        var insertion = EditorLineEndWithNewline(text, end);
        ReplaceEditorRange(insertion, 0, "\r\n");
        MoveEditor(end == text.Length ? insertion + 2 : insertion);
        SetEditorMode(EditorMode.Insert);
    }

    private void SaveEditorRegister(string text, bool linewise)
    {
        _editorRegister = text;
        _editorRegisterLinewise = linewise;
    }

    private void YankEditorLine(bool delete)
    {
        var text = QuickEditorText.Text;
        var start = EditorLineStart(text, EditorPosition());
        var end = EditorLineEndWithNewline(text, start);
        SaveEditorRegister(text[start..end], linewise: true);
        if (!delete) return;
        // Deleting the final unterminated line includes the preceding line break.
        var deleteStart = end == text.Length && EditorLineEnd(text, start) == end && start > 0
            ? PreviousEditorCharacter(text, start) : start;
        ReplaceEditorRange(deleteStart, end - deleteStart, "");
        MoveEditor(EditorLineStart(QuickEditorText.Text, deleteStart));
    }

    private void YankEditorSelection(bool delete)
    {
        var text = QuickEditorText.Text;
        var start = QuickEditorText.SelectionStart;
        var length = QuickEditorText.SelectionLength;
        var linewise = _editorMode == EditorMode.VisualLine;
        SaveEditorRegister(QuickEditorText.SelectedText, linewise);
        SetEditorMode(EditorMode.Normal);
        if (delete)
        {
            if (linewise && start > 0 && start + length == text.Length && text[^1] is not ('\n' or '\r'))
            {
                var previous = PreviousEditorCharacter(text, start);
                length += start - previous;
                start = previous;
            }
            ReplaceEditorRange(start, length, "");
        }
        MoveEditor(start);
    }

    private void PasteEditor()
    {
        if (_editorRegister is not { } register) return;
        if (_editorMode is EditorMode.Visual or EditorMode.VisualLine)
        {
            var start = QuickEditorText.SelectionStart;
            var length = QuickEditorText.SelectionLength;
            SetEditorMode(EditorMode.Normal);
            ReplaceEditorRange(start, length, register);
            MoveEditor(start);
            return;
        }

        var text = QuickEditorText.Text;
        var position = EditorPosition();
        if (!_editorRegisterLinewise)
        {
            var insertion = Math.Min(EditorLineEnd(text, position), NextEditorCharacter(text, position));
            ReplaceEditorRange(insertion, 0, register);
            MoveEditor(insertion);
            return;
        }

        var end = EditorLineEnd(text, position);
        var after = EditorLineEndWithNewline(text, end);
        var lines = Utf8EditorDocument.Normalize(register).Replace("\n", "\r\n", StringComparison.Ordinal);
        if (end != after)
        {
            if (!lines.EndsWith("\r\n", StringComparison.Ordinal)) lines += "\r\n";
        }
        else
        {
            if (lines.EndsWith("\r\n", StringComparison.Ordinal)) lines = lines[..^2];
            if (text.Length > 0) lines = "\r\n" + lines;
        }
        ReplaceEditorRange(after, 0, lines);
        var firstInserted = end == after && text.Length > 0 ? after + 2 : after;
        MoveEditor(firstInserted);
    }

    private void UndoEditor(bool redo)
    {
        if (_editorMode != EditorMode.Normal) return;
        QuickEditorText.IsReadOnly = false;
        try
        {
            if (redo && QuickEditorText.CanRedo) QuickEditorText.Redo();
            else if (!redo && QuickEditorText.CanUndo) QuickEditorText.Undo();
        }
        finally
        {
            QuickEditorText.IsReadOnly = true;
        }
        UpdateEditorHeader();
    }

    private void FindEditorText(bool backwards)
    {
        if (_editorSearch.Length == 0) return;
        var text = QuickEditorText.Text;
        if (text.Length == 0) return;
        var position = EditorPosition();
        int match;
        if (backwards)
        {
            match = position > 0 ? text.LastIndexOf(_editorSearch, Math.Min(position - 1, text.Length - 1), StringComparison.Ordinal) : -1;
            if (match < 0) match = text.LastIndexOf(_editorSearch, StringComparison.Ordinal);
        }
        else
        {
            match = text.IndexOf(_editorSearch, Math.Min(NextEditorCharacter(text, position), text.Length), StringComparison.Ordinal);
            if (match < 0) match = text.IndexOf(_editorSearch, StringComparison.Ordinal);
        }
        if (match >= 0)
        {
            MoveEditor(match);
            var line = QuickEditorText.GetLineIndexFromCharacterIndex(match);
            if (line >= 0 && (line < QuickEditorText.GetFirstVisibleLineIndex() ||
                             line > QuickEditorText.GetLastVisibleLineIndex()))
                QuickEditorText.ScrollToLine(line);
        }
        else SetStatus(Loc.F("Pattern not found: {0}", _editorSearch));
    }
}
