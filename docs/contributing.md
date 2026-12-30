# Contributing to tfx for Windows

Thanks for your interest in contributing. This guide covers the local development workflow, test commands, project layout conventions, and CI expectations.

For the longer-term plan, see [docs/roadmap.md](roadmap.md).

---

## Prerequisites

- Windows 10 22H2 or Windows 11.
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) — preinstalled on Windows 11. Required for the Markdown / HTML preview to render; the app falls back to source view if missing.
- Optional: Visual Studio 2022 / 2025 with the *.NET desktop development* workload, or JetBrains Rider, or VS Code with the C# extension.

The build is plain `dotnet`, so the SDK alone is enough — Visual Studio is not required.

---

## Repository Layout

```text
Tfx.csproj                          Main WPF application (WinExe, net10.0-windows)
Tfx.Core/Tfx.Core.csproj            Pure-logic library used by Tfx and Tfx.Tests
                                    (net10.0, no WPF / no Windows-only dependencies)
Tfx.Tests/Tfx.Tests.csproj          xUnit tests (net10.0)
tfx.sln                             Solution wiring the three projects
.github/workflows/build.yml         CI: restore + build + test on windows-latest
docs/                               Project documentation
scripts/                            Build / release helper scripts
src/                                Application code (partial-class MainWindow,
                                    services, models, controls)
```

The split between **Tfx** (WPF) and **Tfx.Core** (pure logic) lets the test project run without depending on WPF or any Windows-only assembly. Move new pure-logic types into `Tfx.Core` whenever practical so they can be covered by `Tfx.Tests` directly.

---

## Build

```powershell
dotnet build tfx.sln
```

Or build the application alone:

```powershell
dotnet build Tfx.csproj
```

Run it from the IDE or:

```powershell
dotnet run --project Tfx.csproj -- "C:\path\to\folder"
```

The first command-line argument, when it points at an existing directory, becomes the initial folder of the left pane. See `README.md` for the full initial-folder resolution order.

CI restores the dependency graph from the checked-in `packages.lock.json` files and fails on NuGet Audit warnings. When intentionally updating a dependency, run `dotnet restore tfx.sln --force-evaluate` and review the lock-file diff with the package reference change.

### Bundled terminal assets

The embedded dependencies under `Assets/terminal/` match the following npm distribution files. Compare the SHA-256 hashes when auditing or replacing these assets. `terminal.html` is maintained in this repository.

| File | npm distribution | SHA-256 |
| --- | --- | --- |
| `xterm.js` | `xterm@5.3.0`, `lib/xterm.js` | `f0aea0f75f48559013ae6643c2479dd737d26da42d5524e6d2b70915ae6523c7` |
| `xterm.css` | `xterm@5.3.0`, `css/xterm.css` | `832f3f2c603b43ad4351ff04970150cc7a873014276db126a6065c6dd81e4872` |
| `addon-fit.js` | `xterm-addon-fit@0.8.0`, `lib/xterm-addon-fit.js` | `10f3194c5f17c1786fb7d5db865c1ec8539b6736a318063fd38bdaaf7c46848f` |
| `addon-unicode11.js` | `xterm-addon-unicode11@0.6.0`, `lib/xterm-addon-unicode11.js` | `ab10d83642883e5e17ea741cd5b6e5f8c0f6a06e3271f2f0c0e043be4fc5e738` |

---

## Tests

Run the suite from the repo root:

```powershell
dotnet test
```

Run just the Windows test project:

```powershell
dotnet test Tfx.Tests/Tfx.Tests.csproj
```

The test project is `Tfx.Tests` (xUnit). It references `Tfx.Core` only — not the WPF application — so tests do not need a graphical environment to run.

### Adding tests

- Put new tests under `Tfx.Tests/`, one file per class under test (`ArchivePathTests.cs`, `FsHelpersTests.cs`, etc.).
- Use `[Fact]` for self-contained tests and `[Theory] + [InlineData]` for parameterized cases.
- New public mutators on long-lived state (e.g. settings, navigation history, archive helpers) should ship with at least one focused test.
- Tests must not require manual setup. File-system tests should use `Path.GetTempPath()` and clean up after themselves.

### Bench / performance probes

Performance benchmarks live alongside the unit tests in [`Tfx.Tests/Benchmarks/`](../Tfx.Tests/Benchmarks/). They are regular `[Fact]` tests but print per-iteration timings via `ITestOutputHelper` and **never assert** — comparison is manual against rolling baselines on the same machine.

Run them alongside the rest of the suite:

```powershell
dotnet test Tfx.Tests/Tfx.Tests.csproj
```

Or just the benchmarks, with their timings visible:

```powershell
dotnet test Tfx.Tests/Tfx.Tests.csproj --filter "FullyQualifiedName~PerformanceBenchmarks" --logger "console;verbosity=detailed"
```

Enable runtime tracing in the application itself by either:

- Setting the environment variable `TFX_PERFORMANCE_LOGS=1` before launching `Tfx.exe` / `dotnet run`. The env var wins over the in-app setting so CI and scripted runs do not have to flip a flag.
- Toggling the persisted setting `ShowPerformanceLogs` in `settings.json` beside `Tfx.exe`.

When tracing is on, `PerformanceTrace.Begin(...)` and `Measure(...)` calls in hot paths (`DirectoryLoader.Load`, `Directory refresh UI apply`, `PreviewLoader.Load`, `git status`, `Git directory badges`, `CsvParser.Parse`, `JsonPrettyPrinter`) print one line each to `Debug` and the console:

```text
[tfx perf] DirectoryLoader.Load(Downloads)               12.345 ms
```

### Responsiveness regression checks

The file-pane listing and navigation are coordinated on the WPF dispatcher. Each pane has a navigation generation and owns cancellation for its current destination read. A new request invalidates the previous generation, cancels queued work, and ignores outdated success or failure results. The current path, selection and history remain available while the destination is loaded. The pane footer shows the pending destination separately. A successful destination read and final generation/tab check commit the path, listing and history in one dispatcher turn. A failed Back or Forward leaves both history stacks unchanged. A pane swap prepares both listings before committing either. Physical folders are enumerated with access errors enabled. Archive navigation reads the central directory and rejects missing internal folders without decompressing file contents.

A listing generation is invalidated by a new full load, a committed navigation or tab change, or a search. Older asynchronous results cannot replace the current listing, even when the path returns to its original value. Invalidation also cancels any active background directory refresh. Enumeration observes cancellation between entries. A per-pane limit bounds outstanding directory reads, and a cancelled synchronous call retains its slot until the OS returns. A newer request may wait for capacity in that pane. Explicit listing failures are reported in the status bar. If an automatic refresh fails during enumeration, the existing listing is retained. A background refresh of the current folder does not supersede pending navigation. The refresh-request state in `Tfx.Core/RefreshRequests.cs` retains one follow-up request while refresh work is blocked or running.

The detailed navigation and file-mutation contracts, limitations and acceptance cases are recorded in [Async navigation and file operations](async-navigation-and-file-operations.ja.md).

Use the same Release build configuration, machine, dataset and sort order for both sides of a performance comparison. Record median and high-percentile UI latency, elapsed time to the first visible result and completion, and process memory. Separate cold and warm caches. The following checks also cover UI behavior that the cross-platform test project cannot exercise.

For recursive search, compare the `Recursive search UI snapshot`, `Recursive search sort/merge`, and `Recursive search UI apply` trace timings. The snapshot trace covers copying the published rows on the UI thread when a column sort is active; an unsorted search does not take this snapshot. Compare runs with the same matching entries and record the result count alongside the timings.

| Scenario | Expected behavior |
| --- | --- |
| Navigate A → B → A while B is slow; switch tabs or start a search while loading is pending; navigate into a corrupt ZIP or an absent internal folder | Only the current navigation and listing can update the pane or report its failure. History changes after a successful destination read. A failed Back or Forward preserves the path, existing listing and history. Successful navigation clears the old selection and installs the prepared rows in one dispatcher turn. |
| Swap panes while one destination is unavailable; repeatedly request a slow folder while navigating the other pane | A failed swap preserves both panes. Outstanding reads are bounded and cancellation removes queued obsolete work. The other pane remains independently usable. |
| Open distinct folders in multiple tabs in all four panes, select different tabs, close a background tab, and restart. Repeat with deleted folders and with an explicit startup folder list or command-line folder. | Each visible pane restores its remaining tab paths, order and selected tab independently. Unavailable folders are skipped, the nearest surviving tab is selected if needed, and explicit startup folders override the corresponding saved tabs. |
| Watch a large folder while creating or renaming files in a burst, including during a full reload, rename editor or open context menu | The dispatcher receives coalesced notifications. Once the pane is available, the final state appears without replacing search results. Surviving selected rows remain selected. |
| Expand a large directory tree while the active pane reveals the same path, then collapse or navigate away | Shared background enumeration avoids duplicate concurrent reads. A stale reveal does not select or reopen nodes after the user changes direction. Metadata-only refresh leaves existing nodes in place. |
| Search a disposable tree with 10,000 or more matches, with a column sort active | Results appear incrementally in the requested order. Change columns and directions during the walk, select multiple rows, scroll down, rename or remove results, then press Escape or start a new search. Selection and the visible anchor survive publication, and stale workers cannot reinsert replaced rows. Check both panes and both view modes. |
| Hide the persistent preview, move through large text/image/PDF files, then reopen the preview | No persistent preview decoding while hidden; reopening shows the current selection. Quick preview remains available. Explicit external-image consent stays scoped to its render. |
| In each file pane and both view modes, open a UTF-8 text file with Space, close the editor from Normal mode with Escape, then immediately press an arrow key or a listing shortcut. Repeat after using another pane and returning to the open editor with Tab or Shift+Tab, and after choosing Save or Discard in the unsaved changes dialog. | The originating file listing receives keyboard focus and responds without a mouse click. Switching to another pane preserves the editor and allows listing navigation there. If a layout change removes the editor's pane while focus is in another remaining pane, closing the editor preserves focus in the remaining pane. |
| With an unsaved editor open, navigate its pane, add or switch tabs, close the active tab, swap its pane with its neighbor, and remove its pane using a split toggle. Cancel each unsaved-changes prompt, then repeat with Save or Discard. Close a background tab and operate another unaffected pane while editing. | Cancel leaves paths, tabs, layout, split-toggle indicators and edited text intact. Save or Discard permits the requested operation only if it is still current. Closing an unrelated tab or using another pane leaves the editor open. |
| Reload the editor's underlying directory while editing, click the editor's margin, and switch between details and icons. Return to the editor from another pane, including when its command field is open. | The hidden file listing does not receive keyboard or mouse input. The editor retains its contents and receives focus in its text or command field. |
| Reopen a previously cached PDF after restarting the application | The disk cache is read and its access timestamp updated without a duplicate PNG encoding/write. |
| Run a command that emits thousands of lines in the Output tab, including overlapping commands | Headers, individual lines and exit separators retain enqueue order and are posted to WebView in batches. |
| Run a Shell that emits substantial output and immediately exits; repeat with an empty output, split UTF-8/OSC, a hidden pane, rapid resize, and closing the window while output is flowing | Natural exit drains the ConPTY pipe and waits for xterm's last write acknowledgement. A new shell cannot receive preceding-session bytes. Closing the window releases queue waiters without making the dispatcher wait for native closure. |
| Request terminal folder synchronization, then navigate elsewhere, switch panes or tabs, send shell input, or request synchronization again before the first reply | Only the current synchronization can navigate the initiating pane. A marked reply from an older request is ignored, and queued discovery is cancelled. Terminal-generated protocol replies remain distinct from genuine user input. |
| Open an explicitly approved repository with many changed files, or navigate to a deeply nested folder without an approval | Git approval discovery and directory badge aggregation run off the dispatcher. The closest approved ancestor wins; cross-instance revocation, replacement of a saved approval, and unsafe approval records are checked on a fresh lookup. |
| Open and close a file context menu, including its Git status submenu, while navigating between repositories | Only the Git submenu requests the revocation entry. A result for a prior folder or closed submenu cannot add a stale entry. |

Git approval lookup validates the private storage directory once per ancestor search and checks each candidate record independently. The validation is scoped to that search; the launch lock still protects an independent fresh read and process creation, and the result is checked against the current approval before display. Session approvals and blocked roots retain their per-root precedence. The `Git approval lookup` trace is available for comparison on deep paths.

Recursive search without a column sort appends rows in encounter order. With a sort, the producer publishes small initial batches, then grows batches with the number of results already published. A 250 ms deadline publishes sparse matches without waiting for a full batch. A worker sorts incoming rows and merges them with the existing sorted sequence; a column change or an order-affecting rename requests a full sort. The dispatcher publishes one collection reset per sorted batch and restores selection and the visible anchor. A revision check rejects snapshots made before a file operation or sort change. The regular listing restores its column sort on reload. Use the `Recursive search sort/merge` and `Recursive search UI apply` traces to measure the worker and dispatcher separately. Slow producers may still trigger repeated full-list publication, and Windows interaction checks are required.

The read-only Output tab batches captured command lines into up to 16,384 UTF-16 characters per dispatcher callback (an oversized line is sent intact). The interactive Shell has a separate per-session bounded channel of 128 filtered reads and sends up to 64 KiB per message. Only one Shell message is in flight until the xterm write callback acknowledges its session and sequence. The child-process watcher requests native closure while the output reader continues to EOF. A read failure drains queued output and reports an interruption. Native close and resize run on background threads. The next shell resets behind the previous xterm write queue. Natural exit hides the pane after parsing the final bytes. Browser painting can occur later, so the pane can hide before the final frame appears. A missing acknowledgement aborts after 15 seconds when visible, or up to 120 seconds when hidden. The bounded channel applies backpressure to the reader. Explicit application closure cancels pending output delivery and schedules native cleanup. Verify that no shell process remains on supported Windows versions.

The automated ConPTY exit test runs a fixed `cmd.exe` command with output directed to the child's console device, then checks for the unique last marker in the drained pipe. The JavaScript tests exercise acknowledgement timing and stale-session reset ordering. Full desktop responsiveness, hidden WebView behavior and scrollback interaction still need manual Windows profiling.

---

## CI

`.github/workflows/build.yml` runs on every push to `main`, every pull request, and on manual dispatch. It executes on `windows-latest` and performs:

1. Checkout
2. Setup .NET 10 SDK
3. `dotnet restore tfx.sln --locked-mode` with audit enabled for direct and transitive dependencies.
4. `dotnet build tfx.sln --configuration Release --no-restore`
5. `dotnet test Tfx.Tests/Tfx.Tests.csproj --configuration Release --no-build` with TRX output
6. Upload `artifacts/test-results/` as a `test-results` artifact (7-day retention)

`concurrency` cancels superseded runs on the same ref so a follow-up push doesn't queue behind an in-flight run.

Failing CI is a release blocker. Open a PR rather than pushing directly to `main` if your change might affect builds or tests, so CI exercises the change in isolation first.

---

## Code Style

- Follow the existing patterns in `src/` — partial-class `MainWindow.*.cs` files, `Pane`-based helpers, async event handlers as `async void`, cancellation tokens on long-running work.
- No new compiler warnings or WPF binding errors at build time.
- Avoid `using` directive churn — keep imports tight.
- Localization strings go through `Loc.T(...)` / `Loc.F(...)` with both English and Japanese entries.
- Run `dotnet build` before opening a PR to catch warnings.

---

## Release Process

To be expanded once auto-update (§2.11 in the roadmap) lands. For now:

1. Bump `<Version>` in `Tfx.csproj`.
2. Update `README.md`, `CHECKLIST.md`, and the status-bar example in the README.
3. Add a new section to `CHANGELOG.md`.
4. Run `dotnet build` and `dotnet test` locally; ensure CI is green.
5. Tag the commit (`git tag vX.Y.Z`) and push.
6. Run `scripts\build-release.ps1` to publish a self-contained executable to `artifacts\release\`.
7. Upload the artifact to a GitHub Release.

---

## Reporting Issues

Open an issue at <https://github.com/fukuyori/tfx-for-windows/issues> with:

- tfx version (from the status bar).
- Windows build (`winver`).
- WebView2 Runtime status if the issue involves Markdown / HTML preview.
- Steps to reproduce, expected vs. actual behavior, and any relevant log output (set `TFX_PERFORMANCE_LOGS=1` for verbose timings).
