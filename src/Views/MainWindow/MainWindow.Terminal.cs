using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Tfx;

public partial class MainWindow
{
    private ConPty? _terminalPty;
    private ShellSession? _terminalSession;
    private PathShell? _terminalDropShell;
    private WslPathDrop? _terminalWslDrop;
    private bool _terminalDropPending;
    private int _terminalDropGeneration;
    private bool _terminalStarted;
    private bool _terminalWebReady;        // xterm page loaded, waiting for init
    private bool _terminalInitSent;        // init message dispatched
    private bool _terminalPaneOpen;        // pane currently shown (gates PTY spawn)
    private short _terminalCols = 80;
    private short _terminalRows = 25;
    private bool _suppressShellActivate;   // pane opened to run a command in Output
    private bool _shellRequested;          // the interactive shell is actually wanted
    private Task<bool>? _terminalWebInit;
    private Task<CoreWebView2Environment>? _webView2EnvTask;
    private readonly CapturedOutputBatch _capturedOutput = new();

    // "Sync file list to terminal folder" support: the button sends a built-in
    // cwd-printing command to the shell, and the output is scanned for the
    // marker line to drive the active pane.
    private enum TerminalShellKind { PowerShell, Cmd, Bash }
    // The path is bracketed by a start and end marker so it can be extracted
    // without relying on a trailing newline — terminal multiplexers (tmux/wtmux)
    // redraw via the alternate screen and cursor moves, so the marker line often
    // has no CR/LF after it. Both markers are emitted by a single print, so they
    // stay contiguous in the output regardless of redraws.
    private TerminalShellKind _terminalShellKind = TerminalShellKind.PowerShell;
    private CwdSyncRequest? _cwdSyncRequest;
    private bool _cwdSyncPending;
    private readonly List<byte> _cwdSyncBytes = new();

    private sealed record CwdSyncRequest(DataGrid Grid, PaneTab Tab, ConPty Pty,
        ShellSession Session, long NavigationGeneration)
    {
        public TerminalCwdMarker Marker { get; } = new();
        public CancellationTokenSource Cancellation { get; } = new();
        public bool NavigationStarted { get; set; }
        public TaskCompletionSource<string?> Response { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // One output filter, bounded queue and WebView acknowledgement stream per
    // shell. Only the output buffer is shared with the PTY reader thread.
    private sealed class ShellSession
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public ShellOutputBuffer Output { get; } = new();
        public long Sequence { get; set; }
        public bool Started { get; set; }
        public TaskCompletionSource<bool>? Acknowledgement { get; set; }
    }

    /// <summary>
    /// Shared WebView2 environment for both the terminal and the preview. The
    /// user-data folder is pinned to a writable location under %LOCALAPPDATA%;
    /// the default (next to the executable) fails with 0x80070003 when tfx is
    /// installed somewhere read-only such as Program Files.
    /// </summary>
    private Task<CoreWebView2Environment> EnsureWebView2EnvironmentAsync()
    {
        _webView2EnvTask ??= CreateWebView2EnvironmentAsync();
        return _webView2EnvTask;

        static Task<CoreWebView2Environment> CreateWebView2EnvironmentAsync()
        {
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "tfx", "WebView2");
            Directory.CreateDirectory(userData);
            return CoreWebView2Environment.CreateAsync(null, userData);
        }
    }

    /// <summary>
    /// Applies persisted terminal-pane state at startup. The actual xterm.js
    /// page is created lazily the first time the pane is shown.
    /// </summary>
    private void InitializeTerminalPane()
    {
        if (_settings.ShowTerminalPane)
        {
            SetTerminalVisible(true);
        }
        else
        {
            TerminalRow.Height = new GridLength(0);
            if (!IsWebView2RuntimeAvailable())
            {
                return;
            }
            // Warm up the WebView2 + xterm.js page in the background once the UI
            // is idle. The first open is otherwise slow because creating the
            // WebView2 runtime process and loading/parsing xterm happens only on
            // demand. Pre-loading it here means opening the pane just has to spawn
            // the shell. The _terminalPaneOpen guard keeps the warm-up resize from
            // starting a shell before the user actually opens the pane.
            Dispatcher.BeginInvoke(
                () => _ = WarmUpTerminalWebViewAsync(),
                DispatcherPriority.ApplicationIdle);
        }
    }

    private void TerminalPane_Click(object sender, RoutedEventArgs e) => ToggleTerminalPane();

    private void ToggleTerminalPane()
    {
        // A user-driven open/close is a normal interactive session — clear the
        // command-output-only flag so the Shell tab is focused and its shell can
        // start as usual.
        _suppressShellActivate = false;
        SetTerminalVisible(TerminalHost.Visibility != Visibility.Visible);
        SaveSettings();
    }

    private void SetTerminalVisible(bool visible)
    {
        if (visible)
        {
            // The terminal renders with xterm.js inside WebView2. If the Edge
            // WebView2 Runtime isn't installed (common on a fresh Windows 10),
            // the page can't load and the shell never appears. Detect this up
            // front and tell the user how to fix it instead of showing a blank
            // pane.
            if (!IsWebView2RuntimeAvailable())
            {
                SetStatus(Loc.T("Built-in terminal needs the Microsoft Edge WebView2 Runtime. Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703"));
                return;
            }

            _terminalPaneOpen = true;
            // A normal open (toolbar / Ctrl+J / context menu) wants the
            // interactive shell. Opening only to show a command's Output tab sets
            // _suppressShellActivate, in which case no shell is started until the
            // user actually views the Shell tab.
            if (!_suppressShellActivate)
            {
                _shellRequested = true;
            }
            var h = _settings.TerminalPaneHeight;
            TerminalRow.Height = new GridLength(h >= 80 ? h : 220, GridUnitType.Pixel);
            TerminalSplitter.Visibility = Visibility.Visible;
            TerminalHost.Visibility = Visibility.Visible;
            var openingFocus = Keyboard.FocusedElement;
            _ = EnsureTerminalStartedAsync();
            Dispatcher.BeginInvoke(() =>
            {
                if (!_terminalPaneOpen) return;
                // Re-opening: when the session is still alive, just re-fit to the
                // restored pane size — this keeps the scrollback and resumes the
                // same shell. Only when there is no session (first open, or after
                // the shell exited) do we "reset" so the page's next resize spawns
                // a fresh shell via StartOrResizePty.
                if (_terminalWebReady)
                {
                    PostToTerminal(_terminalPty is null
                        ? new { type = "reset" }
                        : new { type = "fit" });
                }
                // The user may have returned to the file list before this callback.
                if (!IsFocusInTerminal() && Keyboard.FocusedElement != openingFocus) return;
                Terminal.Focus();
                // When the pane was opened to run a command in the Output tab,
                // don't steal focus back to the Shell tab.
                PostToTerminal(new { type = _suppressShellActivate ? "focusActive" : "focus" });
            }, DispatcherPriority.Input);
        }
        else
        {
            var restoreFileFocus = IsFocusInTerminal() ||
                IsInside(Keyboard.FocusedElement as DependencyObject, TerminalHost);
            _terminalPaneOpen = false;
            _terminalDropGeneration++;
            EndCwdSync();
            // Remember the current (possibly user-dragged) height before collapsing
            // so reopening restores that size instead of the default.
            if (TerminalRow.Height.IsAbsolute && TerminalRow.Height.Value >= 80)
            {
                _settings.TerminalPaneHeight = TerminalRow.Height.Value;
            }
            TerminalSplitter.Visibility = Visibility.Collapsed;
            TerminalHost.Visibility = Visibility.Collapsed;
            TerminalRow.Height = new GridLength(0);
            if (restoreFileFocus) FocusActiveFilePane();
            // Closing only HIDES the pane — the shell session keeps running so the
            // next open resumes it (the WebView2 page and xterm buffer stay alive).
            // The session is torn down only when the shell itself exits (the user
            // types `exit`), handled in OnTerminalExited.
        }
        UpdatePaneLayout();
        TerminalPaneButton.IsChecked = visible;
    }

    /// <summary>
    /// Initializes the WebView2 (once), loads the bundled xterm.js page, and
    /// starts the shell. The PTY is created after the page reports its initial
    /// size so the pseudo console matches the rendered grid.
    /// </summary>
    private async Task EnsureTerminalStartedAsync()
    {
        if (_terminalStarted)
        {
            return;
        }
        _terminalStarted = true;

        try
        {
            await EnsureTerminalWebViewAsync();
        }
        catch (Exception ex)
        {
            SetStatus(Loc.F("Terminal failed to start: {0}", ex.Message));
            _terminalStarted = false;
        }
    }

    /// <summary>
    /// Background warm-up wrapper: observes (and swallows) init failures so
    /// they don't land as unobserved task exceptions. A real open goes through
    /// <see cref="EnsureTerminalStartedAsync"/>, which retries and reports.
    /// </summary>
    private async Task WarmUpTerminalWebViewAsync()
    {
        try
        {
            await EnsureTerminalWebViewAsync();
        }
        catch
        {
        }
    }

    private Task<bool> EnsureTerminalWebViewAsync()
    {
        // A failed init must not be cached forever: a transient WebView2 error
        // (runtime updating itself, disk pressure) would otherwise leave the
        // terminal dead for the rest of the session. Drop the faulted task so
        // the next open retries from scratch.
        if (_terminalWebInit is { IsCompleted: true } completed
            && (completed.IsFaulted || completed.IsCanceled))
        {
            _terminalWebInit = null;
        }
        _terminalWebInit ??= InitTerminalWebViewAsync();
        return _terminalWebInit;
    }

    private static bool IsTerminalOrigin(Uri uri) => uri.Scheme == "https"
        && uri.Host == TerminalAssetHost && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    // Isolate the embedded terminal from data the old virtual host could have saved.
    private const string TerminalAssetHost = "tfx-terminal.invalid";

    private static bool IsTerminalDocument(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && IsTerminalOrigin(uri) && uri.AbsolutePath == "/terminal.html";

    private static void ServeTerminalResource(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri) || !IsTerminalOrigin(uri)
            || args.Request.Method != "GET")
        {
            args.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            return;
        }

        var name = uri.AbsolutePath switch
        {
            "/terminal.html" => "terminal.html",
            "/xterm.js" => "xterm.js",
            "/xterm.css" => "xterm.css",
            "/addon-fit.js" => "addon-fit.js",
            "/addon-unicode11.js" => "addon-unicode11.js",
            _ => null
        };
        if (name is null)
        {
            args.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            return;
        }
        // WebView2 retains the response stream until it has consumed the body.
        // Serving assembly bytes avoids writable cached script files entirely.
        var body = typeof(MainWindow).Assembly.GetManifestResourceStream("TfxTerminal." + name);
        var type = name.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript"
            : name.EndsWith(".css", StringComparison.Ordinal) ? "text/css" : "text/html";
        args.Response = core.Environment.CreateWebResourceResponse(body, body is null ? 404 : 200,
            body is null ? "Not Found" : "OK", "Content-Type: " + type + "\r\nCache-Control: no-store");
    }

    /// <summary>
    /// True if the Edge WebView2 Runtime is installed. Preinstalled on Windows
    /// 11; may be absent on a clean Windows 10. Without it the terminal (and the
    /// Markdown / HTML preview) can't render.
    /// </summary>
    private static bool IsWebView2RuntimeAvailable()
    {
        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            return !string.IsNullOrEmpty(version);
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> InitTerminalWebViewAsync()
    {
        CoreWebView2Environment env;
        try { env = await EnsureWebView2EnvironmentAsync(); }
        catch (Exception ex) { throw new InvalidOperationException($"[env] {ex.Message}", ex); }

        try { await Terminal.EnsureCoreWebView2Async(env); }
        catch (Exception ex) { throw new InvalidOperationException($"[ensure] {ex.Message}", ex); }

        var core = Terminal.CoreWebView2;

        var settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.AreHostObjectsAllowed = false;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) => ServeTerminalResource(core, e);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;

        core.WebMessageReceived += Terminal_WebMessageReceived;
        core.ProcessFailed += (_, e) =>
        {
            if ((e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessExited)
                && _terminalSession is { } session)
                AbortShell(session, e.ProcessFailedKind.ToString());
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!IsTerminalDocument(e.Uri))
            {
                e.Cancel = true;
            }
        };
        // Allow the loaded xterm page to read the clipboard for Ctrl+V paste.
        core.PermissionRequested += (_, e) =>
        {
            e.SavesInProfile = false;
            e.State = IsTerminalDocument(core.Source) && Uri.TryCreate(e.Uri, UriKind.Absolute, out var origin)
                && IsTerminalOrigin(origin) && e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        };

        core.Navigate($"https://{TerminalAssetHost}/terminal.html");
        return true;
    }

    /// <summary>Messages from the xterm.js page (loaded / ready / input / resize / error).</summary>
    private void Terminal_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsTerminalDocument(e.Source)) return;
        string json;
        try { json = e.TryGetWebMessageAsString(); }
        catch { return; }

        TerminalMessage? msg;
        try { msg = JsonSerializer.Deserialize<TerminalMessage>(json); }
        catch { return; }
        if (msg is null)
        {
            return;
        }

        switch (msg.type)
        {
            case "loaded":
                if (_terminalSession is { } previous)
                    AbortShell(previous, "terminal page reloaded");
                _terminalInitSent = false;
                _terminalWebReady = true;
                SendTerminalInit();
                break;
            case "resize":
                _terminalCols = (short)Math.Clamp(msg.cols, 1, 1000);
                _terminalRows = (short)Math.Clamp(msg.rows, 1, 1000);
                StartOrResizePty("resize");
                break;
            case "input":
            case "focusReport":
                if (!string.IsNullOrEmpty(msg.dataB64) && _terminalPty is not null
                    && _terminalSession is { Started: true })
                {
                    try
                    {
                        var bytes = Convert.FromBase64String(msg.dataB64);
                        if (msg.type != "focusReport" ||
                            !(bytes.AsSpan().SequenceEqual("\u001b[I"u8) || bytes.AsSpan().SequenceEqual("\u001b[O"u8)))
                        {
                            _terminalDropGeneration++;
                            if (msg.userInput is not false) EndCwdSync();
                        }
                        _terminalPty.WriteBytes(bytes);
                    }
                    catch { }
                }
                break;
            case "shellAck":
            case "shellError":
                if (_terminalSession is { } session && msg.sessionId == session.Id
                    && msg.sequence == session.Sequence)
                {
                    if (msg.type == "shellAck") session.Acknowledgement?.TrySetResult(true);
                    else session.Acknowledgement?.TrySetException(
                        new InvalidOperationException(msg.message ?? "script error"));
                }
                break;
            case "ready":
                // Don't force the Shell tab when the pane was opened to show a
                // command's Output (the page applies its own pendingActivate).
                if (_terminalPaneOpen && IsFocusInTerminal())
                {
                    PostToTerminal(new { type = _suppressShellActivate ? "focusActive" : "focus" });
                }
                break;
            case "shellActivated":
                if (!_terminalPaneOpen) break;
                // The user clicked the Shell tab. Start the shell lazily if it
                // isn't running yet (the pane may have opened only for Output) and
                // stop suppressing Shell-tab focus.
                _suppressShellActivate = false;
                _shellRequested = true;
                _terminalCols = (short)Math.Clamp(msg.cols, 1, 1000);
                _terminalRows = (short)Math.Clamp(msg.rows, 1, 1000);
                StartOrResizePty("shellActivated");
                break;
            case "outputActivated":
                _terminalDropGeneration++;
                EndCwdSync();
                break;
            case "focusFiles":
                // The user pressed the focusFilePane shortcut inside the terminal.
                // Move focus out of the WebView and back to the active file list.
                Dispatcher.BeginInvoke(() =>
                {
                    if (_terminalPaneOpen && IsFocusInTerminal()) FocusActiveFilePane();
                }, DispatcherPriority.Input);
                break;
            case "toggleTerminal":
                Dispatcher.BeginInvoke(() =>
                {
                    if (_terminalPaneOpen && IsFocusInTerminal()) ToggleTerminalPane();
                }, DispatcherPriority.Input);
                break;
            case "error":
                SetStatus(Loc.F("Terminal failed to start: {0}", msg.message ?? "script error"));
                break;
        }
    }

    private sealed class TerminalMessage
    {
        public string type { get; set; } = "";
        public string? dataB64 { get; set; }
        public bool? userInput { get; set; }
        public int cols { get; set; }
        public int rows { get; set; }
        public string? message { get; set; }
        public string? sessionId { get; set; }
        public long sequence { get; set; }
    }

    /// <summary>Sends the xterm init message with theme / font from config.toml.</summary>
    private void SendTerminalInit()
    {
        if (_terminalInitSent || !_terminalWebReady)
        {
            return;
        }
        _terminalInitSent = true;

        PostToTerminal(new { type = "init", options = BuildTerminalOptions() });
    }

    /// <summary>
    /// Pushes the current config-derived options (theme, font) to the already-
    /// running xterm page, so a config.toml auto-reload restyles the terminal
    /// without recreating it. Never resend "init" — the page would build a
    /// second pair of terminals. allowTransparency is init-only in xterm.js, so
    /// adding/removing an explicit background takes effect on the next pane open.
    /// </summary>
    private void SendTerminalOptionsUpdate()
    {
        if (!_terminalInitSent || !_terminalWebReady)
        {
            return;
        }
        PostToTerminal(new { type = "options", options = BuildTerminalOptions() });
    }

    private object BuildTerminalOptions()
    {
        var theme = BuildTerminalTheme();
        // Terminal font: dedicated [terminal] shell font → [font] terminal → global
        // mono → built-in default. Size: [terminal] fontSize → [font] terminalSize
        // → the saved pane size.
        var terminalFamily = _config.Terminal.Font ?? _config.FontTerminal ?? _config.FontMono;
        return new
        {
            fontFamily = string.IsNullOrWhiteSpace(terminalFamily)
                ? "Cascadia Mono, Consolas, monospace"
                : terminalFamily,
            fontSize = _config.Terminal.FontSize ?? _config.FontTerminalSize ?? _settings.TerminalPaneFontSize,
            scrollback = 5000,
            // Transparent unless the user set an explicit background color.
            allowTransparency = !_config.Terminal.Colors.ContainsKey("background"),
            // Both xterm tabs handle these host shortcuts.
            focusFilesKey = BuildTerminalKeySpec("focusFilePane"),
            toggleTerminalKey = BuildTerminalKeySpec("toggleTerminal"),
            theme
        };
    }

    /// <summary>Translates a configured shortcut into its Windows virtual key and modifiers.</summary>
    private object? BuildTerminalKeySpec(string action)
    {
        if (!_shortcuts.TryGetValue(action, out var sc))
        {
            return null;
        }
        return new
        {
            ctrl = sc.Modifiers.HasFlag(ModifierKeys.Control),
            shift = sc.Modifiers.HasFlag(ModifierKeys.Shift),
            alt = sc.Modifiers.HasFlag(ModifierKeys.Alt),
            keyCode = KeyInterop.VirtualKeyFromKey(sc.Key)
        };
    }

    /// <summary>
    /// Builds an xterm.js theme object from config.toml [terminal] colors,
    /// falling back to a Campbell-style default. Omitting background keeps it
    /// transparent so the WebView (and the window translucency) shows through.
    /// </summary>
    private Dictionary<string, string> BuildTerminalTheme()
    {
        var c = _config.Terminal.Colors;
        string Hex(string key, string fallback) =>
            c.TryGetValue(key, out var col) ? $"#{col.R:X2}{col.G:X2}{col.B:X2}" : fallback;

        var theme = new Dictionary<string, string>
        {
            ["foreground"] = Hex("foreground", "#CCCCCC"),
            ["cursor"] = Hex("cursor", CssColor("TfxAccent")),
            ["black"] = Hex("black", "#0C0C0C"),
            ["red"] = Hex("red", "#C50F1F"),
            ["green"] = Hex("green", "#13A10E"),
            ["yellow"] = Hex("yellow", "#C19C00"),
            ["blue"] = Hex("blue", "#0037DA"),
            ["magenta"] = Hex("magenta", "#881798"),
            ["cyan"] = Hex("cyan", "#3A96DD"),
            ["white"] = Hex("white", "#CCCCCC"),
            ["brightBlack"] = Hex("brightBlack", "#5A5A5A"),
            ["brightRed"] = Hex("brightRed", "#E74856"),
            ["brightGreen"] = Hex("brightGreen", "#16C60C"),
            ["brightYellow"] = Hex("brightYellow", "#F9F1A5"),
            ["brightBlue"] = Hex("brightBlue", "#3B78FF"),
            ["brightMagenta"] = Hex("brightMagenta", "#B4009E"),
            ["brightCyan"] = Hex("brightCyan", "#61D6D6"),
            ["brightWhite"] = Hex("brightWhite", "#F2F2F2"),
        };
        // Background: explicit color → opaque; omitted → transparent so the
        // window's translucency shows through. xterm.js rejects 8-digit hex,
        // so transparency uses rgba() and the page sets allowTransparency.
        theme["background"] = c.ContainsKey("background")
            ? Hex("background", "#0C0C0C")
            : "rgba(0,0,0,0)";
        return theme;
    }

    private bool PostToTerminal(object message)
    {
        if (Terminal.CoreWebView2 is null)
        {
            return false;
        }
        try
        {
            Terminal.CoreWebView2.PostWebMessageAsString(JsonSerializer.Serialize(message));
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Starts the pseudo console once we know the grid size, or resizes the
    /// existing one. Called on every "resize" message from the page.
    /// </summary>
    private void StartOrResizePty(string reason = "?")
    {
        if (_terminalPty is not null)
        {
            // While the pane is hidden the WebView collapses to ~0 height and the
            // page can report a 1-row fit. Don't shrink the live session to that;
            // keep its size until the pane is shown again (reopen re-fits it).
            if (_terminalPaneOpen)
            {
                _terminalPty.Resize(_terminalCols, _terminalRows);
            }
            return;
        }

        // Only spawn a shell when one is actually wanted — the pane is open AND
        // the interactive Shell tab has been requested. Opening the pane just to
        // show a command's Output tab must not start a shell (it would be an
        // unused ConPTY session). The shell starts lazily when the user views the
        // Shell tab (see "shellActivated" from the page).
        if (!_terminalPaneOpen || !_shellRequested)
        {
            return;
        }

        var cwd = ResolveTerminalCwd();
        var commandLine = ResolveTerminalShell();
        var dropShell = ShellPath.ForExecutable(CommandRunner.SplitCommandLine(commandLine).Executable);
        var wslDrop = WslPathDrop.Parse(commandLine, WslPathDropRunner.SystemWsl, out commandLine);
        _terminalShellKind = wslDrop is null ? DetectShellKind(commandLine) : TerminalShellKind.Bash;
        commandLine = InjectCwdReporting(commandLine, _terminalShellKind);
        try
        {
            var session = new ShellSession();
            _terminalSession = session;
            _terminalPty = new ConPty();
            _terminalPty.OutputReceived += session.Output.Write;
            _terminalPty.Exited += session.Output.Complete;
            _terminalPty.OutputFailed += session.Output.Fail;
            _terminalPty.Start(commandLine, cwd, _terminalCols, _terminalRows);
            _terminalDropShell = dropShell;
            _terminalWslDrop = wslDrop;
            _ = DrainShellOutputAsync(session);
        }
        catch (Exception ex)
        {
            SetStatus(Loc.F("Terminal failed to start: {0}", ex.Message));
            DisposeTerminalIfAny();
        }
    }

    private async Task SendShellMessageAsync(ShellSession session, object message)
    {
        var acknowledgement = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Acknowledgement = acknowledgement;
        if (!PostToTerminal(message))
            throw new InvalidOperationException("terminal page unavailable");
        try
        {
            await acknowledgement.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException) when (!_terminalPaneOpen)
        {
            // Chromium can throttle timers in a hidden WebView to minute
            // intervals. The xterm write parser relies on those timers.
            await acknowledgement.Task.WaitAsync(TimeSpan.FromSeconds(105));
        }
        session.Acknowledgement = null;
    }

    /// <summary>
    /// Sends at most one batch at a time. The page acknowledges when xterm has
    /// parsed it, keeping even xterm's asynchronous write buffer bounded.
    /// </summary>
    private async Task DrainShellOutputAsync(ShellSession session)
    {
        try
        {
            await SendShellMessageAsync(session, new { type = "shellStart", sessionId = session.Id, sequence = session.Sequence });
            if (!ReferenceEquals(session, _terminalSession)) return;
            session.Started = true;

            while (await session.Output.WaitToReadAsync())
            {
                // Yield to input and rendering even when the pipe continually
                // has output ready. One operation for a batch, not every read.
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (!ReferenceEquals(session, _terminalSession)) return;

                var chunks = session.Output.TakeBatch();
                if (chunks.Count == 0) continue;
                using var batch = new MemoryStream();
                foreach (var chunk in chunks)
                {
                    if (_cwdSyncPending) TryParseCwdSync(chunk);
                    batch.Write(chunk);
                }
                var sequence = ++session.Sequence;
                var b64 = Convert.ToBase64String(batch.GetBuffer(), 0, (int)batch.Length);
                await SendShellMessageAsync(session,
                    new { type = "shellBatch", sessionId = session.Id, sequence, dataB64 = b64 });
                if (!ReferenceEquals(session, _terminalSession)) return;
            }

            // EOF completes the channel. Reaching this point also guarantees
            // that every batch sent to the page has been parsed by xterm.
            // Keep the existing auto-hide behavior once parsing is finished;
            // the next shell's start barrier clears the previous buffer.
            if (ReferenceEquals(session, _terminalSession)) OnTerminalExited();
        }
        catch (Exception ex)
        {
            AbortShell(session, ex.Message);
        }
    }

    private void AbortShell(ShellSession session, string reason)
    {
        if (!ReferenceEquals(session, _terminalSession)) return;
        OnTerminalExited();
        SetStatus(Loc.F("Terminal output interrupted: {0}", reason));
    }

    /// <summary>
    /// Navigates the active file pane to the terminal's current directory. When a
    /// multiplexer (wtmux/tmux) is running in this pane, its current path is read
    /// directly via <c>wtmux display-message</c> run as a separate process — no
    /// command is typed into the shell. Otherwise a built-in "print current
    /// directory" command is sent to the shell and its marked output is read in
    /// <see cref="DrainShellOutputAsync"/>.
    /// </summary>
    private async void TerminalSyncCwd_Click(object sender, RoutedEventArgs e)
    {
        var pty = _terminalPty;
        var session = _terminalSession;
        if (pty is not { IsRunning: true } || session is null)
        {
            return;
        }

        EndCwdSync();
        var grid = _activeGrid;
        var pane = PaneOf(grid);
        var request = new CwdSyncRequest(grid, ActiveTab(pane), pty, session,
            InvalidateNavigation(pane));
        _cwdSyncRequest = request;
        var shellPid = pty.ProcessId;
        var launchKind = _terminalShellKind;
        var token = request.Cancellation.Token;
        try
        {
            Terminal.Focus();
            // Multiplexer present → query it out-of-band (nothing typed into the shell).
            var (muxPath, failedSession) = await Task.Run(() => GetMultiplexerCwd(shellPid, token), token);
            if (!IsCurrentCwdSync(request))
                return;
            if (muxPath is not null)
            {
                if (await NavigateSyncedCwdAsync(request, muxPath) && IsCurrentCwdSyncContext(request))
                    SetStatus(Loc.F("Synced to {0}", muxPath));
                return;
            }
            if (failedSession is not null) SetStatus(Loc.F("wtmux query failed (session {0})", failedSession));

            // The active shell may be a sub-shell launched inside the one tfx started.
            // Detect it from the process tree before trusting the tracked value.
            var activeKind = await Task.Run(() => DetectActiveShellKind(shellPid, launchKind), token);
            if (!IsCurrentCwdSync(request))
                return;

            // Only the PowerShell foreground has tfx's injected OSC reporter.
            // A missing tracked folder falls back to the active shell's query.
            var tracked = session.Output.CurrentDirectory;
            if (activeKind == TerminalShellKind.PowerShell && !string.IsNullOrEmpty(tracked))
            {
                var exists = await RunListingReadAsync(pane, () => Directory.Exists(tracked), token);
                if (!IsCurrentCwdSync(request))
                    return;
                if (exists)
                {
                    await NavigateSyncedCwdAsync(request, tracked);
                    return;
                }
            }

            // Ask the active shell for its cwd. The unique markers prevent an
            // earlier command's delayed output from satisfying this request.
            var start = request.Marker.Start;
            var end = request.Marker.End;
            var command = activeKind switch
            {
                TerminalShellKind.Cmd => $"echo {start}\"%CD%\"{end}",
                TerminalShellKind.Bash => $"printf '{start}%s{end}\\n' \"$PWD\"",
                _ => $"Write-Output (\"{start}\" + $PWD.ProviderPath + \"{end}\")",
            };

            _cwdSyncBytes.Clear();
            _cwdSyncPending = true;
            _terminalDropGeneration++;
            pty.WriteBytes(Encoding.UTF8.GetBytes(command + "\r"));
            var candidate = await request.Response.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (candidate is not null && IsCurrentCwdSync(request))
                await NavigateSyncedCwdAsync(request, candidate);
        }
        catch (TimeoutException)
        {
            // A shell may not respond, for example while a command is running.
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (IsCurrentCwdSync(request))
                SetStatus(Loc.F("Terminal synchronization failed: {0}", ex.Message));
        }
        finally
        {
            if (ReferenceEquals(_cwdSyncRequest, request)) EndCwdSync();
            request.Cancellation.Dispose();
        }
    }

    private bool IsCurrentCwdSyncContext(CwdSyncRequest request) =>
        ReferenceEquals(_cwdSyncRequest, request)
        && ReferenceEquals(_activeGrid, request.Grid)
        && ReferenceEquals(ActiveTab(PaneOf(request.Grid)), request.Tab)
        && ReferenceEquals(_terminalPty, request.Pty)
        && ReferenceEquals(_terminalSession, request.Session)
        && request.Pty.IsRunning;

    private bool IsCurrentCwdSync(CwdSyncRequest request) => IsCurrentCwdSyncContext(request)
        && IsCurrentNavigation(PaneOf(request.Grid), request.NavigationGeneration);

    /// <summary>
    /// When a wtmux/tmux process is running inside this pane's shell, reads its
    /// current pane path via <c>wtmux display-message -p '#{pane_current_path}'</c>
    /// (run as a child process, not typed into the terminal). Returns no path when
    /// no multiplexer is detected in this pane or the query yields no usable path.
    /// </summary>
    private static (string? Path, string? FailedSession) GetMultiplexerCwd(int shellPid, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (shellPid == 0)
        {
            return (null, null);
        }

        // Detect whether wtmux is actually running IN THIS PANE: a wtmux process
        // must be a descendant of this pane's shell. This prevents an unrelated
        // wtmux server running elsewhere from hijacking a plain-shell pane.
        GetShellProcessTree(shellPid, out var descendants, out var hasWtmux);
        if (!hasWtmux)
        {
            return (null, null);
        }

        // Enumerate clients. A bare `display-message` has no "current client" when
        // run from outside the session, so the session is resolved explicitly:
        // match the client PID to this pane's shell subtree, falling back to the
        // sole session (safe now that wtmux is confirmed present in this pane).
        token.ThrowIfCancellationRequested();
        var clients = RunWtmux("list-clients", "-F", "#{client_pid}\t#{session_id}");
        if (string.IsNullOrWhiteSpace(clients))
        {
            return (null, null);
        }

        var sessions = new HashSet<string>();
        string? session = null;
        foreach (var line in clients.Split('\n'))
        {
            var parts = line.Trim().Split('\t');
            if (parts.Length < 2)
            {
                continue;
            }
            var sess = parts[1].Trim();
            if (sess.Length > 0)
            {
                sessions.Add(sess);
            }
            if (int.TryParse(parts[0].Trim(), out var clientPid) && descendants.Contains(clientPid))
            {
                session = sess;
                break;
            }
        }
        session ??= sessions.Count == 1 ? sessions.First() : null;
        if (session is null)
        {
            return (null, null);
        }

        token.ThrowIfCancellationRequested();
        var result = RunWtmux("display-message", "-p", "-t", session, "#{pane_current_path}");
        if (string.IsNullOrWhiteSpace(result))
        {
            return (null, session);
        }
        return (result.Trim(), null);
    }

    private async Task<bool> NavigateSyncedCwdAsync(CwdSyncRequest request, string candidate)
    {
        if (!IsCurrentCwdSync(request)) return false;
        candidate = candidate.Trim().Trim('"');
        if (candidate.Length == 0 || ArchivePath.Contains(candidate))
        {
            return false;
        }
        try
        {
            var full = Path.GetFullPath(candidate);
            request.NavigationStarted = true;
            return await NavigateAsync(request.Grid, full, true, reloadSamePath: false,
                isStillCurrent: () => IsCurrentCwdSyncContext(request));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Runs the wtmux CLI with the given args; returns stdout, or null on any failure.</summary>
    private static string? RunWtmux(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "wtmux",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }
            // Drain both pipes asynchronously BEFORE waiting: a synchronous
            // ReadToEnd() first meant the 1500ms timeout never ran (the read
            // blocks forever if wtmux hangs without closing stdout), and an
            // unread stderr can fill its pipe and deadlock the child.
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            _ = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(1500))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            if (proc.ExitCode != 0)
            {
                return null;
            }
            // Normally the pipe closes with the process; the extra timeout
            // covers a grandchild inheriting (and holding open) the handle.
            return stdoutTask.Wait(500) ? stdoutTask.Result : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Walks the process table once and returns the PID subtree rooted at
    /// <paramref name="rootPid"/> (including itself), plus whether any process in
    /// that subtree is a wtmux executable (i.e. wtmux is running in this pane).
    /// </summary>
    private static void GetShellProcessTree(int rootPid, out HashSet<int> descendants, out bool hasWtmux)
    {
        descendants = new HashSet<int> { rootPid };
        hasWtmux = false;

        var children = new Dictionary<int, List<int>>();
        var names = new Dictionary<int, string>();

        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return;
        }
        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32First(snapshot, ref entry))
            {
                return;
            }
            do
            {
                var pid = (int)entry.th32ProcessID;
                var ppid = (int)entry.th32ParentProcessID;
                if (!children.TryGetValue(ppid, out var list))
                {
                    list = [];
                    children[ppid] = list;
                }
                list.Add(pid);
                names[pid] = entry.szExeFile ?? "";
            }
            while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var queue = new Queue<int>();
        queue.Enqueue(rootPid);
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            if (children.TryGetValue(p, out var kids))
            {
                foreach (var k in kids)
                {
                    if (descendants.Add(k))
                    {
                        queue.Enqueue(k);
                    }
                }
            }
        }

        foreach (var pid in descendants)
        {
            if (names.TryGetValue(pid, out var name) &&
                name.StartsWith("wtmux", StringComparison.OrdinalIgnoreCase))
            {
                hasWtmux = true;
                break;
            }
        }
    }

    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32FirstW")]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32NextW")]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    /// <summary>
    /// Determines the shell currently in the foreground of the pane by walking the
    /// process tree from the shell tfx started and taking the deepest descendant
    /// that is itself a shell (so `cmd` typed inside PowerShell is detected as cmd).
    /// Falls back to the launch-time shell kind when nothing deeper is found.
    /// </summary>
    private static TerminalShellKind DetectActiveShellKind(int shellPid, TerminalShellKind launchKind)
    {
        if (shellPid == 0)
        {
            return launchKind;
        }

        var children = new Dictionary<int, List<int>>();
        var names = new Dictionary<int, string>();

        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return launchKind;
        }
        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32First(snapshot, ref entry))
            {
                return launchKind;
            }
            do
            {
                var pid = (int)entry.th32ProcessID;
                var ppid = (int)entry.th32ParentProcessID;
                if (!children.TryGetValue(ppid, out var list))
                {
                    list = [];
                    children[ppid] = list;
                }
                list.Add(pid);
                names[pid] = entry.szExeFile ?? "";
            }
            while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var best = launchKind;
        var bestDepth = -1;
        var queue = new Queue<(int Pid, int Depth)>();
        var seen = new HashSet<int> { shellPid };
        queue.Enqueue((shellPid, 0));
        while (queue.Count > 0)
        {
            var (pid, depth) = queue.Dequeue();
            if (names.TryGetValue(pid, out var name) && ShellKindFromExe(name) is { } kind && depth >= bestDepth)
            {
                best = kind;
                bestDepth = depth;
            }
            if (children.TryGetValue(pid, out var kids))
            {
                foreach (var k in kids)
                {
                    if (seen.Add(k))
                    {
                        queue.Enqueue((k, depth + 1));
                    }
                }
            }
        }
        return best;
    }

    private static TerminalShellKind? ShellKindFromExe(string exe)
    {
        var s = exe.ToLowerInvariant();
        if (s.StartsWith("cmd", StringComparison.Ordinal))
        {
            return TerminalShellKind.Cmd;
        }
        if (s.StartsWith("powershell", StringComparison.Ordinal) || s.StartsWith("pwsh", StringComparison.Ordinal))
        {
            return TerminalShellKind.PowerShell;
        }
        if (s.StartsWith("bash", StringComparison.Ordinal) || s.StartsWith("wsl", StringComparison.Ordinal) ||
            s is "sh.exe" or "sh")
        {
            return TerminalShellKind.Bash;
        }
        return null;
    }

    private static TerminalShellKind DetectShellKind(string commandLine)
    {
        var s = commandLine.ToLowerInvariant();
        if (s.Contains("pwsh") || s.Contains("powershell"))
        {
            return TerminalShellKind.PowerShell;
        }
        if (s.Contains("bash") || s.Contains("wsl") || s.Contains("git\\bin\\sh") || s.Contains("/sh"))
        {
            return TerminalShellKind.Bash;
        }
        if (s.Contains("cmd"))
        {
            return TerminalShellKind.Cmd;
        }
        return TerminalShellKind.PowerShell; // default shell is PowerShell
    }

    private void EndCwdSync()
    {
        var request = _cwdSyncRequest;
        _cwdSyncRequest = null;
        _cwdSyncPending = false;
        _cwdSyncBytes.Clear();
        request?.Cancellation.Cancel();
        request?.Response.TrySetResult(null);
    }

    private void CancelCwdSyncForNavigation(Pane pane)
    {
        if (_cwdSyncRequest is { NavigationStarted: false } request && PaneOf(request.Grid) == pane)
            EndCwdSync();
    }

    private void TryParseCwdSync(byte[] data)
    {
        if (_cwdSyncRequest is not { } request || !IsCurrentCwdSync(request))
        {
            EndCwdSync();
            return;
        }
        _cwdSyncBytes.AddRange(data);
        if (_cwdSyncBytes.Count > 262144)
        {
            EndCwdSync();
            return;
        }

        var candidate = request.Marker.Extract(CollectionsMarshal.AsSpan(_cwdSyncBytes));
        if (candidate is not null)
        {
            // Keep the request identity until NavigateAsync finishes validating
            // the path, but stop collecting terminal output for this query.
            _cwdSyncPending = false;
            _cwdSyncBytes.Clear();
            request.Response.TrySetResult(candidate);
        }
    }

    private void OnTerminalExited()
    {
        DisposeTerminalIfAny();
        SetTerminalVisible(false);
        _settings.ShowTerminalPane = false;
        SaveSettings();
    }

    private string ResolveTerminalCwd()
    {
        var path = GetCurrentPath(_activeGrid);
        if (string.IsNullOrEmpty(path) || ArchivePath.Contains(path) || !Directory.Exists(path))
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        return path;
    }

    /// <summary>
    /// Shell command line for the built-in pane. Priority: config.toml
    /// [terminal] shell → PowerShell → %ComSpec% / cmd.
    /// </summary>
    private string ResolveTerminalShell() => ResolveTerminalShell(_config);

    private static string ResolveTerminalShell(AppConfig config)
    {
        var configured = config.Terminal.Shell;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }
        var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var powershell = Path.Combine(system32, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(powershell))
        {
            return powershell + " -NoLogo";
        }
        var comspec = Environment.GetEnvironmentVariable("ComSpec");
        return string.IsNullOrEmpty(comspec) ? "cmd.exe" : comspec;
    }

    /// <summary>
    /// Augments the shell command line so the shell reports its working directory
    /// via an invisible <c>OSC 9;9</c> on each prompt — tfx strips and tracks it
    /// (see <see cref="TerminalOutputFilter.Filter"/>), giving the "sync to terminal folder"
    /// button an accurate cwd without printing anything to the prompt. Currently
    /// done for PowerShell (the default shell); other shells fall back to OSC from
    /// their own shell integration, or to the visible marker command.
    /// </summary>
    private static string InjectCwdReporting(string commandLine, TerminalShellKind kind)
    {
        if (kind != TerminalShellKind.PowerShell)
        {
            return commandLine;
        }

        // Don't clobber an explicit command/script the user configured.
        var lower = commandLine.ToLowerInvariant();
        if (lower.Contains("-command") || lower.Contains("-encodedcommand") ||
            lower.Contains("-file") || lower.Contains(" -c ") || lower.EndsWith(" -c") ||
            lower.Contains(" -e ") || lower.EndsWith(" -e"))
        {
            return commandLine;
        }

        // Runs after the profile (so it wraps oh-my-posh / Starship / a custom
        // prompt) and emits OSC 9;9 only for real filesystem locations. Passed as
        // -EncodedCommand (base64 UTF-16LE) to avoid command-line quoting issues;
        // -NoExit keeps the interactive session after the setup runs.
        const string setup =
            "$global:__tfxOrigPrompt = $function:prompt; " +
            "function global:prompt { " +
            "$__l = $ExecutionContext.SessionState.Path.CurrentLocation; " +
            "if ($__l -and $__l.Provider.Name -eq 'FileSystem') { " +
            "[Console]::Out.Write([char]27 + ']9;9;' + $__l.ProviderPath + [char]7) } " +
            "if ($global:__tfxOrigPrompt) { & $global:__tfxOrigPrompt } " +
            "else { 'PS ' + $__l.Path + '> ' } }";

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(setup));
        return $"{commandLine} -NoExit -EncodedCommand {encoded}";
    }

    /// <summary>
    /// Tears down the PTY (shell) only. The WebView2 page and its readiness
    /// flags are intentionally kept so the same xterm instance is reused on the
    /// next open; the caller sends a "reset" message to clear the screen and a
    /// fresh PTY is created from the page's next resize message.
    /// </summary>
    private void DisposeTerminalIfAny()
    {
        // The shell is gone; the next open must explicitly request it again (so
        // reopening only for command Output doesn't resurrect a shell).
        _shellRequested = false;
        _terminalDropShell = null;
        _terminalWslDrop = null;
        _terminalDropGeneration++;
        EndCwdSync();
        // Invalidate the session before stopping its output publisher. Completing
        // the channel wakes a reader blocked on backpressure during disposal.
        var session = _terminalSession;
        _terminalSession = null;
        session?.Output.Stop();
        session?.Acknowledgement?.TrySetCanceled();
        if (_terminalPty is not null)
        {
            _terminalPty.Dispose();
            _terminalPty = null;
        }
    }

    /// <summary>Full teardown including WebView lifecycle flags (window close).</summary>
    private void ShutdownTerminal()
    {
        _terminalPaneOpen = false;
        _capturedOutput.Stop();
        DisposeTerminalIfAny();
        _terminalStarted = false;
        _terminalWebReady = false;
        _terminalInitSent = false;
    }

    /// <summary>Persists the current terminal-pane layout into settings.</summary>
    private void CaptureTerminalSettings()
    {
        _settings.ShowTerminalPane = TerminalHost.Visibility == Visibility.Visible;
        if (TerminalRow.Height.IsAbsolute && TerminalRow.Height.Value >= 80)
        {
            _settings.TerminalPaneHeight = TerminalRow.Height.Value;
        }
    }

    private void TerminalClose_Click(object sender, RoutedEventArgs e)
    {
        SetTerminalVisible(false);
        _settings.ShowTerminalPane = false;
        SaveSettings();
    }

    // Header buttons that send a control byte to the running shell. The keyboard
    // equivalents inside the WebView2 terminal aren't reliably delivered on all
    // setups, so these provide a dependable way to send the common signals.
    //   Ctrl+C = 0x03 (ETX / interrupt), Ctrl+\ = 0x1C (FS / quit),
    //   Ctrl+Z = 0x1A (SUB / EOF on Windows shells).
    private void TerminalInterrupt_Click(object sender, RoutedEventArgs e) => SendTerminalControl(0x03);
    private void TerminalQuit_Click(object sender, RoutedEventArgs e) => SendTerminalControl(0x1C);
    private void TerminalEof_Click(object sender, RoutedEventArgs e) => SendTerminalControl(0x1A);

    private void SendTerminalControl(byte controlByte)
    {
        _terminalDropGeneration++;
        EndCwdSync();
        _terminalPty?.WriteBytes([controlByte]);
        Terminal.Focus();
        PostToTerminal(new { type = "focus" });
    }

    // ─── Drag & drop: files dropped onto the terminal insert their paths ─────
    // The WebView2's own AllowExternalDrop is off (set in XAML) so the drop
    // reaches WPF here rather than the web page — the page (a browser context)
    // can't read full paths for security reasons, but the WPF FileDrop data can.

    /// <summary>
    /// Shows / hides the drop overlay Popup that sits on top of the WebView2
    /// during a drag. The Popup has its own HWND (a same-HWND WPF element can't
    /// receive a drop over the native WebView2 child window). Only shown when the
    /// pane is open and a shell is running, and sized to match the WebView2.
    /// </summary>
    private void ShowTerminalDropOverlay(bool show)
    {
        if (show && _terminalPaneOpen && _terminalPty is not null
            && Terminal.ActualWidth > 0 && Terminal.ActualHeight > 0)
        {
            TerminalDropOverlayBorder.Width = Terminal.ActualWidth;
            TerminalDropOverlayBorder.Height = Terminal.ActualHeight;
            TerminalDropOverlay.IsOpen = true;
        }
        else
        {
            TerminalDropOverlay.IsOpen = false;
        }
    }

    private void Terminal_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>
    /// Writes the dropped files' full paths to the shell as if typed at the
    /// prompt as shell literals; multiple paths are separated by spaces.
    /// No command terminator is sent.
    /// </summary>
    private async void Terminal_FileDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        TerminalDropOverlay.IsOpen = false;
        var pty = _terminalPty;
        if (pty is not { IsRunning: true } || !_terminalPaneOpen ||
            (e.AllowedEffects & DragDropEffects.Copy) == 0 ||
            !e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }

        if (_terminalDropPending)
        {
            SetStatus(Loc.T("A terminal path drop is already in progress."));
            return;
        }

        if (_terminalWslDrop is not { } wsl)
        {
            try
            {
                var shell = _terminalDropShell
                    ?? throw new ArgumentException("Path drops require PowerShell, cmd, Bash, or WSL with an explicit distribution configured directly.");
                var text = string.Join(" ", paths.Select(path => ShellPath.Literal(path, shell))) + " ";
                EndCwdSync();
                pty.Write(text);
                _terminalPathDropAccepted = true;
                e.Effects = DragDropEffects.Copy;
                Terminal.Focus();
                PostToTerminal(new { type = "focus" });
            }
            catch (ArgumentException ex)
            {
                SetStatus(Loc.T(ex.Message));
            }
            return;
        }

        try
        {
            wsl.PreparePaths(paths);
        }
        catch (ArgumentException ex)
        {
            SetStatus(Loc.T(ex.Message));
            return;
        }

        // OLE returns as soon as the handler yields. Complete its effect and
        // focus changes synchronously; only insert text after the helper returns.
        _terminalPathDropAccepted = true;
        e.Effects = DragDropEffects.Copy;
        var generation = _terminalDropGeneration;
        _terminalDropPending = true;
        try
        {
            Terminal.Focus();
            PostToTerminal(new { type = "focus" });
            var text = await Task.Run(() => WslPathDropRunner.TranslateAsync(wsl, paths));
            if (!ReferenceEquals(pty, _terminalPty) || !_terminalPaneOpen || !pty.IsRunning)
                return;
            if (generation != _terminalDropGeneration)
            {
                SetStatus(Loc.T("Terminal path drop canceled because the terminal changed."));
                return;
            }
            EndCwdSync();
            pty.Write(text);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or IOException or OperationCanceledException
            or UnauthorizedAccessException)
        {
            if (ReferenceEquals(pty, _terminalPty) && _terminalPaneOpen)
                SetStatus(Loc.T(generation != _terminalDropGeneration
                    ? "Terminal path drop canceled because the terminal changed."
                    : ex is ArgumentException and not DecoderFallbackException
                        ? ex.Message : "Could not translate paths in WSL."));
        }
        finally
        {
            _terminalDropPending = false;
        }
    }

    /// <summary>
    /// Runs a user-defined command (with <c>terminal = true</c>) and streams its
    /// stdout / stderr into the terminal pane's read-only **Output** tab. Opens
    /// the pane and activates the Output tab; the command runs with redirected
    /// output (no separate console window).
    /// </summary>
    private void RunCommandInTerminal(UserCommand command, CommandApprovalSnapshot snapshot, long generation,
        IReadOnlyList<FileItem> selection, string cwd)
    {
        if (!IsWebView2RuntimeAvailable())
        {
            SetStatus(Loc.T("Built-in terminal needs the Microsoft Edge WebView2 Runtime. Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703"));
            return;
        }

        // Opening the pane normally focuses the Shell tab (and a reopen sends a
        // "reset" that re-activates Shell). Suppress that here so the Output tab
        // we switch to below isn't immediately overridden.
        _suppressShellActivate = true;
        if (TerminalHost.Visibility != Visibility.Visible)
        {
            SetTerminalVisible(true);
            SaveSettings();
        }

        // The xterm page loads asynchronously; activate / output messages sent
        // before it signals "ready" are dropped. Wait for readiness, then switch
        // to the Output tab and stream the command's output there.
        RunWhenTerminalReady(() => RunCommandCaptured(command, snapshot, generation, selection, cwd));
    }

    private void RunCommandCaptured(UserCommand command, CommandApprovalSnapshot snapshot, long generation,
        IReadOnlyList<FileItem> selection, string cwd)
    {
        if (!IsCommandAuthorized(command, snapshot, generation))
        {
            SetStatus(Loc.T("Command approval required or changed."));
            return;
        }

        // Keep _suppressShellActivate set while showing command output so a late
        // "ready" focus message can't pull focus back to the Shell tab. It is
        // cleared on the next user-driven open (ToggleTerminalPane) or when the
        // user clicks the Shell tab.
        _terminalDropGeneration++;
        EndCwdSync();
        PostToTerminal(new { type = "activate", target = "output", focus = _terminalPaneOpen && IsFocusInTerminal() });

        // Header line so successive runs are distinguishable in the Output tab.
        QueueOutputLine($"[90m$ {command.Name}[0m");

        var ok = CommandRunner.RunCaptured(
            snapshot, selection, cwd, () => IsCommandAuthorized(command, snapshot, generation),
            onLine: QueueOutputLine,
            onExit: () => QueueOutputLine(""),
            out var error);

        if (!ok)
        {
            SetStatus(Loc.F("Command failed: {0}", error ?? command.Name));
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> once the xterm page has signalled it is
    /// ready (so posted messages aren't dropped). Ensures the WebView is starting,
    /// then polls a short-interval timer; gives up after a few seconds.
    /// </summary>
    private void RunWhenTerminalReady(Action action, int attempt = 0)
    {
        _ = EnsureTerminalWebViewAsync();
        if (_terminalWebReady)
        {
            action();
            return;
        }
        if (attempt > 100) // ~5s at 50ms.
        {
            return;
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RunWhenTerminalReady(action, attempt + 1);
        };
        timer.Start();
    }

    private void QueueOutputLine(string line)
    {
        if (_capturedOutput.Enqueue(line)) ScheduleOutputDrain();
    }

    private void ScheduleOutputDrain()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            _capturedOutput.Stop();
            return;
        }
        // Drain one bounded batch per callback so sustained output leaves time
        // for input and rendering. All commands share the same ordered queue.
        var operation = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DrainOutputTab));
        if (operation.Status == DispatcherOperationStatus.Aborted)
            _capturedOutput.Stop();
    }

    private void DrainOutputTab()
    {
        var batch = _capturedOutput.TakeBatch(out var hasMore);
        if (batch is null) return;
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(batch));
        PostToTerminal(new { type = "output", target = "output", dataB64 = b64 });
        if (hasMore) ScheduleOutputDrain();
    }
}
