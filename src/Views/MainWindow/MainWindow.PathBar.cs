using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using Path = System.IO.Path;

namespace Tfx;

public partial class MainWindow
{
    // Shared with `tfx --version` (StartupOptions.WriteVersion).
    private static readonly string _appVersion = AppVersion.Value;

    private void UpdatePathText()
    {
        foreach (var pane in AllPanes)
        {
            var pathBar = PathBarOf(pane);
            if (!pathBar.IsEditing) pathBar.Path = PathOf(pane);
        }

        var prefix = string.IsNullOrEmpty(_appVersion) ? "tfx" : $"tfx {_appVersion}";
        Title = $"{prefix} - {GetCurrentPath(_activeGrid)}";
        VersionStatusText.Text = _appVersion;

        // Dim the Back / Forward arrows when the active tab has no history in
        // that direction. The ToolbarButton style renders IsEnabled=false at
        // Opacity 0.38, giving the muted look without hiding the buttons.
        var tab = ActiveTab(ActivePane);
        BackButton.IsEnabled = tab.Back.Count > 0;
        ForwardButton.IsEnabled = tab.Forward.Count > 0;
    }

    private PathBar PathBarOf(Pane pane) => pane switch
    {
        Pane.Left => LeftPathBar,
        Pane.Right => RightPathBar,
        Pane.BottomLeft => BottomLeftPathBar,
        Pane.BottomRight => BottomRightPathBar,
        _ => throw new ArgumentOutOfRangeException(nameof(pane))
    };

    private PathBar GetActivePathBar() => PathBarOf(ActivePane);

    private void LeftPathBar_PathRequested(object? sender, string path) => HandlePathRequest(LeftGrid, path);

    private void RightPathBar_PathRequested(object? sender, string path) => HandlePathRequest(RightGrid, path);

    private void BottomLeftPathBar_PathRequested(object? sender, string path) => HandlePathRequest(GridOf(Pane.BottomLeft), path);

    private void BottomRightPathBar_PathRequested(object? sender, string path) => HandlePathRequest(GridOf(Pane.BottomRight), path);

    private void HandlePathRequest(DataGrid grid, string requested)
    {
        InvalidateNavigation(PaneOf(grid));
        var expanded = Environment.ExpandEnvironmentVariables(requested);

        try
        {
            expanded = Path.GetFullPath(expanded);
        }
        catch
        {
            SetStatus(Loc.F("Invalid path: {0}", requested));
            return;
        }

        Navigate(grid, expanded, true);
        if (!TryFocusEditor(PaneOf(grid))) grid.Focus();
    }
}
