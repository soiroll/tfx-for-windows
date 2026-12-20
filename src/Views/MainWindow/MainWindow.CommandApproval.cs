using System.Windows.Controls;

namespace Tfx;

public partial class MainWindow
{
    private readonly CommandApprovals _commandApprovals = new(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    private CommandApprovalSnapshot CaptureCommandApproval(AppConfig config, UserCommand command)
    {
        var occurrence = config.Commands.TakeWhile(c => !ReferenceEquals(c, command)).Count(c => c.Name == command.Name);
        return CommandApprovalSnapshot.Capture(_configPath, occurrence,
            new CommandApprovalDefinition(command.Name, command.Run, command.Shell, command.Target, command.Selection,
                command.Extensions, command.RequireGit, command.Terminal, command.Shortcut?.ToString()),
            ScriptsDirectory(), ResolveTerminalShell(config));
    }

    private bool IsCurrentCommand(UserCommand command, CommandApprovalSnapshot snapshot) =>
        _config.Commands.Contains(command) && CaptureCommandApproval(_config, command) == snapshot;

    private bool TryApproveCommand(UserCommand command, out CommandApprovalSnapshot snapshot, out long generation)
    {
        generation = 0;
        snapshot = CaptureCommandApproval(_config, command);
        if (!IsCurrentCommand(command, snapshot))
        {
            SetStatus(Loc.T("Command approval required or changed."));
            return false;
        }
        if (!_commandApprovals.TryCheck(snapshot, out var approved))
        {
            ShowCommandApprovalError();
            return false;
        }
        if (approved)
        {
            generation = _commandApprovals.Generation(snapshot.Key);
            return true;
        }

        var dialog = new CommandApprovalDialog(snapshot, command);
        if (dialog.ShowDialog() != true)
            return false;
        // Config reload and environment changes can occur while the modal dialog is open.
        if (!IsCurrentCommand(command, snapshot))
        {
            SetStatus(Loc.T("Command approval required or changed."));
            return false;
        }
        if (!_commandApprovals.Grant(snapshot, dialog.Remember))
        {
            ShowCommandApprovalError();
            return false;
        }
        generation = _commandApprovals.Generation(snapshot.Key);
        return true;
    }

    private bool IsCommandAuthorized(UserCommand command, CommandApprovalSnapshot snapshot, long generation) =>
        IsCurrentCommand(command, snapshot) && _commandApprovals.Generation(snapshot.Key) == generation &&
        _commandApprovals.TryCheck(snapshot, out var approved) && approved &&
        _commandApprovals.Generation(snapshot.Key) == generation;

    private void ShowCommandApprovalError()
    {
        var message = Loc.T("Command approval storage failed. Affected commands are blocked in this tfx instance. Saved approvals may remain on disk.");
        SetStatus(message);
        new MessageDialog(Loc.T("Allow user command"), message).ShowDialog();
    }

    // Forget known changed or removed definitions when the configuration is reloaded.
    // A change discovered only at invocation is also handled by TryCheck.
    private bool InvalidateChangedCommandApprovals(AppConfig previous)
    {
        var current = _config.Commands.Select(c => CaptureCommandApproval(_config, c)).ToDictionary(c => c.Key);
        var success = true;
        foreach (var command in previous.Commands)
        {
            var old = CaptureCommandApproval(previous, command);
            if (!current.TryGetValue(old.Key, out var replacement))
                success &= _commandApprovals.Revoke(old.Key);
            else if (old.Fingerprint != replacement.Fingerprint)
                success &= _commandApprovals.Revoke(old.Key);
        }
        return success;
    }

    private MenuItem CreateCommandApprovalMenu()
    {
        var menu = new MenuItem { Header = Loc.T("User command approvals") };
        var nameCounts = _config.Commands.GroupBy(command => command.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var command in _config.Commands)
        {
            var occurrence = occurrences.GetValueOrDefault(command.Name);
            occurrences[command.Name] = occurrence + 1;
            var key = CommandApprovalSnapshot.ComputeKey(_configPath, command.Name, occurrence);
            var label = command.Name;
            if (nameCounts[command.Name] > 1)
                label += Loc.F(" (line {0})", command.SourceLine);
            var revoke = new MenuItem { Header = Loc.F("Revoke approval: {0}", label) };
            revoke.Click += (_, _) =>
            {
                if (_commandApprovals.Revoke(key))
                    SetStatus(Loc.T("Command approval revoked."));
                else
                    ShowCommandApprovalError();
            };
            menu.Items.Add(revoke);
        }
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        var revokeAll = new MenuItem { Header = Loc.T("Revoke all user command approvals...") };
        revokeAll.Click += (_, _) =>
        {
            if (!Confirm(Loc.T("Revoke all saved user command approvals (including removed commands) for this Windows user and all session approvals in this tfx instance?"),
                    Loc.T("Revoke all user command approvals"), defaultToCancel: true))
                return;
            if (_commandApprovals.RevokeAll())
                SetStatus(Loc.T("Command approvals revoked."));
            else
                ShowCommandApprovalError();
        };
        menu.Items.Add(revokeAll);
        return menu;
    }
}
