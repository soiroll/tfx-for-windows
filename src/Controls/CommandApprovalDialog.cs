using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace Tfx;

internal sealed class CommandApprovalDialog : ThemedDialog
{
    public bool Remember { get; private set; }

    public CommandApprovalDialog(CommandApprovalSnapshot command, UserCommand definition)
    {
        Title = Loc.T("Allow user command");
        Width = 610;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height;
        Background = SystemColors.WindowBrush;
        Foreground = SystemColors.WindowTextBrush;
        FontSize = 13;
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(Label(Loc.T("Allow this user command to run?")));

        var details = Loc.F("Command name:\n{0}\n\nConfigured command:\n{1}\n\nEffective executable or shell:\n{2}\n\nScripts directory:\n{3}",
            Visible(command.Name), Visible(command.Run), Visible(command.Executable), Visible(command.ScriptsDirectory));
        if (command.ExpandedRun != command.Run)
            details += "\n\n" + Loc.F("After environment expansion:\n{0}", Visible(command.ExpandedRun));
        details += "\n\n" + Loc.F("Execution conditions:\nTarget = {0}\nSelection = {1}\nExtensions = {2}\nRequire Git = {3}\nTerminal = {4}\nShortcut = {5}",
            definition.Target, definition.Selection, definition.Extensions.Count == 0 ? "*" : Visible(string.Join(", ", definition.Extensions)),
            definition.RequireGit, definition.Terminal, definition.Shortcut?.DisplayText ?? Loc.T("None"));
        var text = MakeTextBox(details, 0);
        text.Style = null;
        text.Background = SystemColors.WindowBrush;
        text.Foreground = SystemColors.WindowTextBrush;
        text.BorderBrush = SystemColors.ActiveBorderBrush;
        text.CaretBrush = SystemColors.WindowTextBrush;
        text.IsReadOnly = true;
        text.TextWrapping = TextWrapping.Wrap;
        text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        text.MaxHeight = 280;
        root.Children.Add(text);
        root.Children.Add(Label(Loc.T("This command runs with your Windows account's permissions. External programs, scripts, and shell lookup may change without changing this approval. Only allow commands and referenced files you trust."), 12));
        root.Children.Add(Label(Loc.T("Permission covers future runs of this command with other selections and working directories."), 4));
        root.Children.Add(Label(Loc.T("Invisible control characters are shown as [U+XXXX]."), 4));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var session = new Button { Style = null, Content = Loc.T("Allow for this session"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
        session.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(session);
        var remember = new Button { Style = null, Content = Loc.T("Remember approval"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
        remember.Click += (_, _) => { Remember = true; DialogResult = true; };
        buttons.Children.Add(remember);
        var cancel = new Button { Style = null, Content = Loc.T("Cancel"), IsCancel = true, IsDefault = true, MinWidth = 80 };
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += (_, _) => cancel.Focus();
    }

    private static TextBlock Label(string text, double topMargin = 0) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = SystemColors.WindowTextBrush,
        Margin = new Thickness(0, topMargin, 0, 6)
    };

    // Make bidirectional formatting, zero-width formatting, and control
    // characters visible while preserving ordinary text and line breaks.
    private static string Visible(string text)
    {
        var result = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (rune.Value != '\n' && category is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                result.Append($"[U+{rune.Value:X4}]");
            else
                result.Append(rune.ToString());
        }
        return result.ToString();
    }
}
