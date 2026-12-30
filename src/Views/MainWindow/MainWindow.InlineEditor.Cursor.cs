using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tfx;

public partial class MainWindow
{
    private void Editor_CursorSelectionChanged(object sender, RoutedEventArgs e) => UpdateEditorCursor();
    private void Editor_CursorLayoutUpdated(object? sender, EventArgs e) => UpdateEditorCursor();
    private void Editor_CursorScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateEditorCursor();

    private void UpdateEditorCursor()
    {
        if (QuickEditorCursor is null) return;
        // Keep the native TextBox caret and selection intact so that motion,
        // clipboard operations, undo, and switching modes retain their semantics.
        if (_editorSession is null || _editorMode != EditorMode.Normal ||
            QuickEditorText.SelectionLength != 0 || !QuickEditorText.IsVisible ||
            !QuickEditorText.IsArrangeValid ||
            QuickEditorText.Template?.FindName("PART_ContentHost", QuickEditorText) is not ScrollViewer scroll ||
            scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter viewport)
        {
            QuickEditorCursor.Visibility = Visibility.Collapsed;
            return;
        }

        var position = QuickEditorText.CaretIndex;
        var text = QuickEditorText.Text;
        var start = QuickEditorText.GetRectFromCharacterIndex(position);
        // Some layouts have no character rectangle for an empty document.
        if (start.IsEmpty && text.Length == 0)
        {
            var padding = QuickEditorText.Padding;
            var topLeft = viewport.TranslatePoint(new Point(), QuickEditorText);
            start = new Rect(topLeft.X + padding.Left, topLeft.Y + padding.Top, 0, QuickEditorText.FontSize * 1.2);
        }
        if (start.IsEmpty || start.Height <= 0)
        {
            QuickEditorCursor.Visibility = Visibility.Collapsed;
            return;
        }

        // At end of line (including an empty line), draw a cell of roughly
        // the editor's monospace character width at the insertion position.
        var x = start.X;
        var width = QuickEditorText.FontSize * 0.6;
        if (position < text.Length && text[position] is not ('\r' or '\n'))
        {
            var end = QuickEditorText.GetRectFromCharacterIndex(NextEditorCharacter(text, position) - 1, true);
            if (!end.IsEmpty && Math.Abs(end.Y - start.Y) < 0.5 && Math.Abs(end.X - start.X) > 0.5)
            {
                x = Math.Min(start.X, end.X);
                width = Math.Abs(end.X - start.X);
            }
        }

        var origin = QuickEditorText.TranslatePoint(new Point(x, start.Y), QuickEditorCursorLayer);
        var bounds = new Rect(viewport.TranslatePoint(new Point(), QuickEditorCursorLayer), viewport.RenderSize);
        var cursor = new Rect(origin, new Size(width, start.Height));
        if (!bounds.IntersectsWith(cursor))
        {
            QuickEditorCursor.Visibility = Visibility.Collapsed;
            return;
        }

        if (QuickEditorCursorLayer.Clip is not RectangleGeometry clip || clip.Rect != bounds)
            QuickEditorCursorLayer.Clip = new RectangleGeometry(bounds);
        Canvas.SetLeft(QuickEditorCursor, origin.X);
        Canvas.SetTop(QuickEditorCursor, origin.Y);
        QuickEditorCursor.Width = width;
        QuickEditorCursor.Height = start.Height;
        QuickEditorCursor.Visibility = Visibility.Visible;
    }
}
