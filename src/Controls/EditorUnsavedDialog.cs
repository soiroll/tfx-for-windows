using System.Windows;
using System.Windows.Controls;

namespace Tfx;

internal sealed class EditorUnsavedDialog : ThemedDialog
{
    internal enum Choice { Cancel, Save, Discard }

    public Choice Decision { get; private set; }

    public EditorUnsavedDialog(string fileName)
    {
        Title = Loc.T("Unsaved changes");
        MinWidth = 380;
        var root = new StackPanel { Margin = new Thickness(18) };
        var label = MakeLabel(Loc.F("Save changes to {0}?", fileName));
        label.MaxWidth = 450;
        label.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(label);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        foreach (var (choice, title) in new[]
        {
            (Choice.Save, "Save"), (Choice.Discard, "Discard"), (Choice.Cancel, "Cancel")
        })
        {
            var button = new Button
            {
                Content = Loc.T(title),
                MinWidth = 84,
                Margin = new Thickness(6, 0, 0, 0),
                IsDefault = choice == Choice.Cancel,
                IsCancel = choice == Choice.Cancel
            };
            button.Click += (_, _) =>
            {
                Decision = choice;
                DialogResult = choice != Choice.Cancel;
            };
            if (choice == Choice.Cancel) Loaded += (_, _) => button.Focus();
            buttons.Children.Add(button);
        }
        root.Children.Add(buttons);
        Content = root;
    }
}
