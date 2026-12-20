using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tfx;

/// <summary>
/// Thin wrapper around the Windows Pseudo Console (ConPTY) API. Spawns a child
/// shell attached to a pseudo console, exposes its output as a byte stream
/// (raw VT — the terminal control interprets the escapes), and lets the caller
/// write input and resize the console.
///
/// Lifecycle: construct → <see cref="Start"/> → read <see cref="OutputReceived"/>
/// / call <see cref="Write"/> / <see cref="Resize"/> → <see cref="Dispose"/>.
/// All native handles are released on dispose; the child process is terminated
/// when the pseudo console closes.
/// </summary>
internal sealed class ConPty : IDisposable
{
    private IntPtr _hpc = IntPtr.Zero;             // HPCON
    private SafeFileHandle? _inputWrite;           // we write -> child stdin
    private SafeFileHandle? _outputRead;           // child stdout -> we read
    private SafeFileHandle? _inputReadChild;       // child end of stdin
    private SafeFileHandle? _outputWriteChild;     // child end of stdout
    private readonly object _consoleGate = new();
    private ProcessWaitHandle? _processWait;
    private int _processId;
    private volatile bool _processExited = true;
    private FileStream? _writer;
    private bool _readerStarted;
    private bool _writerStarted;
    private bool _watcherStarted;
    private System.Threading.Channels.Channel<byte[]>? _writeQueue;
    private volatile bool _disposed;
    private int _closeRequested;
    private int _requestedSize;
    private int _resizeScheduled;
    private bool IsClosing => Volatile.Read(ref _closeRequested) != 0;

    /// <summary>Raised on a background thread with raw bytes read from the child.</summary>
    public event Action<byte[]>? OutputReceived;

    /// <summary>Raised on the reader thread only after the output pipe is drained.</summary>
    public event Action? Exited;

    /// <summary>Raised when output could not be read to its end.</summary>
    public event Action<Exception>? OutputFailed;

    public bool IsRunning => !_processExited && !IsClosing && !_disposed;

    /// <summary>PID of the shell process (0 if not started). Used to detect a
    /// multiplexer running inside this pane.</summary>
    public int ProcessId => _processId;

    /// <summary>
    /// Starts <paramref name="commandLine"/> in a new pseudo console of the
    /// given size, with <paramref name="workingDirectory"/> as its cwd.
    /// </summary>
    public void Start(string commandLine, string workingDirectory, short columns, short rows)
    {
        try
        {
            lock (_consoleGate)
            {
                StartCore(commandLine, workingDirectory, columns, rows);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void StartCore(string commandLine, string workingDirectory, short columns, short rows)
    {
        if (columns < 1) columns = 80;
        if (rows < 1) rows = 25;

        // Two anonymous pipes: one for input (we -> child), one for output.
        if (!CreatePipe(out var inputRead, out var inputWrite, IntPtr.Zero, 0))
        {
            throw new InvalidOperationException("CreatePipe(input) failed.");
        }
        if (!CreatePipe(out var outputRead, out var outputWrite, IntPtr.Zero, 0))
        {
            inputRead.Dispose();
            inputWrite.Dispose();
            throw new InvalidOperationException("CreatePipe(output) failed.");
        }

        _inputReadChild = inputRead;
        _inputWrite = inputWrite;
        _outputRead = outputRead;
        _outputWriteChild = outputWrite;

        var size = new COORD { X = columns, Y = rows };
        var hr = CreatePseudoConsole(size, inputRead, outputWrite, 0, out _hpc);
        if (hr != 0)
        {
            throw new InvalidOperationException($"CreatePseudoConsole failed (0x{hr:X8}).");
        }

        // ConPTY owns copies of the child pipe ends now. Retaining ours would
        // prevent EOF, including when child creation fails.
        _inputReadChild.Dispose();
        _inputReadChild = null;
        _outputWriteChild.Dispose();
        _outputWriteChild = null;

        _writer = new FileStream(_inputWrite, FileAccess.Write);
        // Input is queued and written by a background task. Callers (key
        // presses, paste, file drops — all on the UI thread) must never block:
        // the anonymous pipe's buffer is only a few KB, and a foreground child
        // that isn't reading stdin would otherwise freeze the whole window on
        // a large paste.
        _writeQueue = System.Threading.Channels.Channel.CreateUnbounded<byte[]>(
            new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true });
        _ = Task.Run(WriteLoopAsync);
        _writerStarted = true;

        StartChild(commandLine, workingDirectory);
        var readThread = new Thread(ReadLoop) { IsBackground = true, Name = "ConPty-read" };
        readThread.Start();
        _readerStarted = true;

        // Watch the original CreateProcess handle, even if the shell has
        // already exited. The output reader must run before closing ConPTY.
        var watchThread = new Thread(WatchProcess) { IsBackground = true, Name = "ConPty-exit" };
        watchThread.Start();
        _watcherStarted = true;
    }

    private void StartChild(string commandLine, string workingDirectory)
    {
        var attrListSize = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrListSize);
        var attrList = Marshal.AllocHGlobal(attrListSize);
        var envBlock = IntPtr.Zero;
        var initialized = false;
        try
        {
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref attrListSize))
            {
                throw new InvalidOperationException("InitializeProcThreadAttributeList failed.");
            }
            initialized = true;
            if (!UpdateProcThreadAttribute(attrList, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                    _hpc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
            {
                throw new InvalidOperationException("UpdateProcThreadAttribute failed.");
            }

            var startupInfo = new STARTUPINFOEX();
            startupInfo.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            startupInfo.lpAttributeList = attrList;

            var securityAttributes = new SECURITY_ATTRIBUTES();
            securityAttributes.nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>();

            var wd = string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory;
            envBlock = BuildChildEnvironment();
            if (!CreateProcess(
                    null,
                    new System.Text.StringBuilder(commandLine),
                    ref securityAttributes,
                    ref securityAttributes,
                    false,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                    envBlock,
                    wd,
                    ref startupInfo,
                    out var procInfo))
            {
                throw new InvalidOperationException($"CreateProcess failed ({Marshal.GetLastWin32Error()}).");
            }

            try
            {
                _processWait = new ProcessWaitHandle(procInfo.hProcess);
                _processId = procInfo.dwProcessId;
                _processExited = false;
            }
            catch
            {
                CloseHandle(procInfo.hProcess);
                throw;
            }
            finally
            {
                CloseHandle(procInfo.hThread);
            }
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(attrList);
            Marshal.FreeHGlobal(attrList);
            if (envBlock != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(envBlock);
            }
        }
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(IntPtr handle) => SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }

    private void WatchProcess()
    {
        var process = _processWait!;
        try
        {
            process.WaitOne();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        finally
        {
            lock (_consoleGate)
            {
                _processExited = true;
                process.Dispose();
                _processWait = null;
            }
            // conhost retains the write end until its own shutdown. Initiate
            // closure independently of the reader, which must keep draining.
            RequestClose();
        }
    }

    /// <summary>
    /// Builds a Unicode environment block for the child shell: the current
    /// process environment plus terminal-identification variables. The built-in
    /// terminal is xterm.js (an xterm-compatible, UTF-8 terminal), so it
    /// advertises itself as such. Without this, UTF-8-aware CLI tools fall back
    /// to the legacy OEM code page (e.g. CP932) and emit mojibake — the same
    /// tools render correctly under Windows Terminal / WezTerm because those set
    /// WT_SESSION / TERM. Must be passed with CREATE_UNICODE_ENVIRONMENT.
    /// </summary>
    private static IntPtr BuildChildEnvironment()
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = entry.Key?.ToString();
            if (!string.IsNullOrEmpty(key))
            {
                vars[key] = entry.Value?.ToString() ?? "";
            }
        }
        vars["TERM"] = "xterm-256color";
        vars["COLORTERM"] = "truecolor";
        // Lets a `tfx` run inside this terminal hand its folder to this instance
        // instead of opening a second window (see InstanceLink).
        vars[InstanceLink.ParentPidVariable] = Environment.ProcessId.ToString();

        var sb = new System.Text.StringBuilder();
        foreach (var kv in vars)
        {
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        sb.Append('\0'); // block terminator
        return Marshal.StringToHGlobalUni(sb.ToString());
    }

    private void ReadLoop()
    {
        Exception? failure = null;
        try
        {
            using var reader = new FileStream(_outputRead!, FileAccess.Read);
            var buffer = new byte[4096];
            while (true)
            {
                var read = reader.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }
                // On explicit disposal, drain/discard until EOF so an older
                // Windows ClosePseudoConsole call cannot deadlock on output.
                if (_disposed) continue;
                var chunk = new byte[read];
                Array.Copy(buffer, chunk, read);
                OutputReceived?.Invoke(chunk);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            try { _outputRead?.Dispose(); } catch { }
            RequestClose();
            if (!_disposed)
            {
                if (failure is null) Exited?.Invoke();
                else OutputFailed?.Invoke(failure);
            }
        }
    }

    /// <summary>Writes UTF-8 text to the child's stdin.</summary>
    public void Write(string text) => WriteBytes(System.Text.Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// Queues raw bytes for the child's stdin (input from the terminal UI).
    /// Never blocks — a dedicated background task drains the queue into the
    /// pipe, so a stalled child can't freeze the UI thread.
    /// </summary>
    public void WriteBytes(byte[] bytes)
    {
        if (_writeQueue is null || IsClosing || _disposed || bytes.Length == 0)
        {
            return;
        }
        _writeQueue.Writer.TryWrite(bytes);
    }

    private async Task WriteLoopAsync()
    {
        var reader = _writeQueue!.Reader;
        try
        {
            while (!IsClosing && await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (!IsClosing && reader.TryRead(out var bytes))
                {
                    _writer!.Write(bytes, 0, bytes.Length);
                }
                _writer!.Flush();
            }
        }
        catch
        {
            // Child likely exited / pipe closed; remaining queued input is
            // dropped along with the session.
        }
        finally
        {
            _writeQueue?.Writer.TryComplete();
            try { _writer?.Dispose(); } catch { }
            while (reader.TryRead(out _)) { }
        }
    }

    /// <summary>Resizes the pseudo console grid (called when the terminal view is resized).</summary>
    public void Resize(short columns, short rows)
    {
        if (IsClosing || _disposed) return;
        if (columns < 1) columns = 1;
        if (rows < 1) rows = 1;
        Interlocked.Exchange(ref _requestedSize, (rows << 16) | (ushort)columns);
        ScheduleResize();
    }

    private void ScheduleResize()
    {
        if (Interlocked.Exchange(ref _resizeScheduled, 1) == 0)
            _ = Task.Run(ResizeLoop);
    }

    private void ResizeLoop()
    {
        try
        {
            while (!IsClosing)
            {
                var size = Interlocked.Exchange(ref _requestedSize, 0);
                if (size == 0) return;
                // Native resize may wait for conhost to drain output. The UI
                // stays free to service the bounded output queue meanwhile.
                lock (_consoleGate)
                {
                    if (IsClosing || _hpc == IntPtr.Zero) return;
                    ResizePseudoConsole(_hpc, new COORD { X = (short)size, Y = (short)(size >> 16) });
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        finally
        {
            Interlocked.Exchange(ref _resizeScheduled, 0);
            if (!IsClosing && Volatile.Read(ref _requestedSize) != 0) ScheduleResize();
        }
    }

    /// <summary>
    /// Stops publishing output and schedules native cleanup without waiting
    /// for ConPTY or either pipe on the caller's thread. Idempotent.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        RequestClose();
    }

    private void RequestClose()
    {
        if (Interlocked.Exchange(ref _closeRequested, 1) != 0) return;
        _writeQueue?.Writer.TryComplete();
        // Start a dedicated thread even at application shutdown; a pool task
        // might never begin if the dispatcher promptly terminates.
        var closeThread = new Thread(CloseConsole) { IsBackground = true, Name = "ConPty-close" };
        closeThread.Start();
    }

    private void CloseConsole()
    {
        IntPtr hpc;
        lock (_consoleGate)
        {
            hpc = _hpc;
            _hpc = IntPtr.Zero;
        }
        // The reader and writer own their streams once started. In particular
        // keep the reader alive during ClosePseudoConsole (synchronous before
        // Windows 11 24H2; later versions can return before EOF).
        try { _inputReadChild?.Dispose(); } catch { }
        try { _outputWriteChild?.Dispose(); } catch { }
        if (!_readerStarted)
        {
            try { _outputRead?.Dispose(); } catch { }
        }
        if (!_writerStarted)
        {
            try { _writer?.Dispose(); } catch { }
            try { _inputWrite?.Dispose(); } catch { }
        }
        try
        {
            if (hpc != IntPtr.Zero) ClosePseudoConsole(hpc);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        finally
        {
            SafeWaitHandle? processHandle = null;
            var pinned = false;
            lock (_consoleGate)
            {
                // Keep the original process handle alive while resolving its
                // PID, preventing a recycled PID from selecting another process.
                try
                {
                    if (_processWait is { } wait && !wait.WaitOne(0))
                    {
                        processHandle = wait.SafeWaitHandle;
                        processHandle.DangerousAddRef(ref pinned);
                    }
                }
                catch { }
                if (!_watcherStarted)
                {
                    _processWait?.Dispose();
                    _processWait = null;
                    _processExited = true;
                }
            }
            if (pinned)
            {
                try
                {
                    using var process = Process.GetProcessById(_processId);
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch { }
                finally { processHandle!.DangerousRelease(); }
            }
        }
    }

    // ─── Win32 ────────────────────────────────────────────────────────────

    private const int EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const int CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private static readonly IntPtr PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = (IntPtr)0x00020016;

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(COORD size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcess(
        string? lpApplicationName,
        System.Text.StringBuilder lpCommandLine,
        ref SECURITY_ATTRIBUTES lpProcessAttributes,
        ref SECURITY_ATTRIBUTES lpThreadAttributes,
        bool bInheritHandles,
        int dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOEX lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
