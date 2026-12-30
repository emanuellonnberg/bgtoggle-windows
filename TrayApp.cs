using System.Text.Json;

namespace BgToggle;

public class TrayApp : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private Config _config;
    private HotkeyManager _hotkeys;
    private List<RecipeIssue> _recipeIssues = new();
    private List<ConfigIssue> _configIssues = new();
    private TriggerWatcher? _triggers;
    private readonly TriggerCoordinator _triggerCoordinator = new();
    private readonly OperationHistory _history = new();
    private readonly ProfileUndoTracker _undo = new();
    private string? _operationStatus;
    private readonly Control _controlDispatcher = new();
    private TrayControlServer? _controlServer;

    public TrayApp()
    {
        _config = LoadConfigOrDefault();
        RefreshConfigIssues();
        var recipes = RecipeStore.Load();
        _recipeIssues = RecipeValidator.Validate(recipes);
        if (_recipeIssues.Count > 0)
        {
            Logger.Info($"Recipe validator found {_recipeIssues.Count} issue(s):");
            foreach (var i in _recipeIssues) Logger.Info($"  {i}");
        }

        _icon = new NotifyIcon
        {
            Icon = IconFactory.Create(active: true),
            Text = "BgToggle",
            Visible = true
        };

        ProcessManager.Helper = new HelperClient(HelperProtocol.PipeName,
            () => ServiceManager.ProcessId(HelperProtocol.ServiceName));
        _controlDispatcher.CreateControl();
        _controlServer = new TrayControlServer(DispatchControlRequest);
        _controlServer.Start();

        _hotkeys = new HotkeyManager();
        RebuildMenu();
        WarnIfElevated();
        StartUpdateChecks();
        RegisterHotkeys();
        StartTriggerWatcher();
    }

    /// <summary>
    /// A hand-edited config with a typo must not keep the app from starting.
    /// Back the broken file up first: the next Save overwrites it.
    /// </summary>
    private static Config LoadConfigOrDefault()
    {
        try
        {
            return ConfigStore.Load();
        }
        catch (ConfigLoadException ex)
        {
            Logger.Error("Config load failed at startup; using defaults", ex);
            var backup = ConfigStore.BackupBroken(ex.Path);
            var where = backup is null
                ? "The broken file could not be backed up and will be overwritten on the next save."
                : $"The broken file was copied to:\n{backup}";
            MessageBox.Show(
                $"{ex.Message}\n\nStarting with an empty default config. {where}",
                "BgToggle — config error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return ConfigStore.Default();
        }
    }

    /// <summary>
    /// Anything BgToggle launches inherits its token, so an elevated tray
    /// starts Spotify & co. as admin. The installer never does this; say so
    /// if someone ran it that way by hand.
    /// </summary>
    private void WarnIfElevated()
    {
        if (!Elevation.IsElevated()) return;
        Logger.Warn("BgToggle is running as administrator; apps it starts will be too");
        _icon.ShowBalloonTip(5000, "BgToggle",
            "BgToggle is running as administrator; apps it starts will be too.", ToolTipIcon.Warning);
    }

    // --- update check ---

    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 30_000 };
    private LatestRelease? _availableUpdate;
    private string? _balloonUrl;

    private void StartUpdateChecks()
    {
        _icon.BalloonTipClicked += (_, _) => { if (_balloonUrl is { } url) OpenUrl(url); };
        _icon.BalloonTipClosed += (_, _) => _balloonUrl = null;
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = 60 * 60 * 1000;   // first tick 30 s after start, then hourly
            await CheckForUpdateAsync();
        };
        _updateTimer.Start();
    }

    private async Task CheckForUpdateAsync()
    {
        var current = typeof(Program).Assembly.GetName().Version ?? new Version(0, 0, 0);
        if (!_config.CheckForUpdates || UpdateCheck.IsDevBuild(current)) return;

        var state = AppStateStore.Load();
        if (!UpdateCheck.ShouldCheck(state.LastUpdateCheckUtc, DateTime.UtcNow)) return;

        LatestRelease? latest = null;
        try { latest = await Task.Run(() => UpdateCheck.FetchLatestAsync(current)); }
        catch (Exception ex) { Logger.Info($"Update check failed: {ex.GetType().Name}: {ex.Message}"); }

        // Record every attempt, failed or not, so a bad network doesn't mean
        // hitting GitHub every hour.
        state = state with { LastUpdateCheckUtc = DateTime.UtcNow };
        if (latest is not null && UpdateCheck.IsNewer(latest, current))
        {
            Logger.Info($"Update available: {latest.TagName}");
            _availableUpdate = latest;
            RebuildMenu();
            if (state.LastNotifiedVersion != latest.TagName)
            {
                _balloonUrl = latest.HtmlUrl;
                _icon.ShowBalloonTip(5000, "BgToggle", $"Version {latest.TagName} is available. Click to open the release page.", ToolTipIcon.Info);
                state = state with { LastNotifiedVersion = latest.TagName };
            }
        }
        try { AppStateStore.Save(state); }
        catch (Exception ex) { Logger.Error("Saving app state failed", ex); }
    }

    private void StartTriggerWatcher()
    {
        _triggers?.Dispose();
        _triggers = new TriggerWatcher(
            triggersProvider: () => (IReadOnlyList<Trigger>)(_config.Triggers ?? new()),
            isRunningMany: names =>
            {
                var snapshot = ProcessSnapshot.Take();
                return names.ToDictionary(
                    name => name,
                    snapshot.Contains,
                    StringComparer.OrdinalIgnoreCase);
            },
            onEvent: HandleTriggerEvent
        );
        _triggers.Start();
    }

    private void HandleTriggerEvent(Trigger trigger, TriggerEvent ev)
    {
        var currentProfileName = _applyingProfileName ?? _config.ActiveProfile;
        var targetProfileName = _triggerCoordinator.Resolve(
            trigger,
            ev,
            currentProfileName);

        if (string.IsNullOrEmpty(targetProfileName))
        {
            Logger.Info($"Trigger '{trigger.ExeName}' {ev}: no target profile (stash empty); skipping");
            return;
        }
        if (string.Equals(targetProfileName, currentProfileName, StringComparison.Ordinal))
        {
            Logger.Info($"Trigger '{trigger.ExeName}' {ev}: target profile '{targetProfileName}' already active; skipping");
            return;
        }

        var profile = _config.Profiles.FirstOrDefault(p =>
            string.Equals(p.Name, targetProfileName, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            Logger.Warn($"Trigger '{trigger.ExeName}' {ev}: profile '{targetProfileName}' not found");
            return;
        }

        Logger.Info($"Trigger '{trigger.ExeName}' {ev} → applying profile '{profile.Name}'");
        _icon.ShowBalloonTip(2000, "BgToggle",
            $"{trigger.ExeName} {(ev == TriggerEvent.Running ? "started" : "exited")} → {profile.Name}",
            ToolTipIcon.Info);
        ApplyProfile(profile, isTriggerDriven: true);
    }

    private void RebuildMenu()
    {
        var menu = new ContextMenuStrip();

        if (_operationStatus is { } operationStatus)
        {
            var busyItem = new ToolStripMenuItem(operationStatus)
            {
                Enabled = false,
                ForeColor = Color.DarkOrange
            };
            menu.Items.Add(busyItem);
            menu.Items.Add(new ToolStripSeparator());
        }

        if (_availableUpdate is { } update)
        {
            menu.Items.Add(new ToolStripMenuItem($"Update available: {update.TagName}…", null, (_, _) => OpenUrl(update.HtmlUrl))
            { Font = new Font(menu.Font, FontStyle.Bold) });
            menu.Items.Add(new ToolStripSeparator());
        }

        if (_config.Profiles.Count > 0)
        {
            var profilesItem = new ToolStripMenuItem("Profiles");
            foreach (var profile in _config.Profiles)
            {
                var label = string.IsNullOrEmpty(profile.Hotkey)
                    ? profile.Name
                    : $"{profile.Name}\t{profile.Hotkey}";
                var item = new ToolStripMenuItem(label) { Checked = profile.Name == _config.ActiveProfile };
                var captured = profile;
                item.Click += (_, _) => ApplyProfile(captured);
                profilesItem.DropDownItems.Add(item);
            }
            profilesItem.Enabled = !_busy;
            menu.Items.Add(profilesItem);
            if (_undo.ProfileName is not null &&
                _config.Profiles.Any(p => string.Equals(
                    p.Name,
                    _undo.ProfileName,
                    StringComparison.OrdinalIgnoreCase)))
            {
                var undoName = _undo.ProfileName;
                menu.Items.Add($"Undo last profile: {undoName}", null, (_, _) => UndoProfile(undoName));
            }
        }

        if (_config.Apps.Count > 0)
        {
            var appsItem = new ToolStripMenuItem("Apps");
            var snapshot = ProcessSnapshot.Take(_config.Apps.Select(AppResolver.Resolve));
            foreach (var app in _config.Apps)
            {
                var resolved = AppResolver.Resolve(app);
                var running = ProcessManager.IsRunning(resolved, snapshot);
                var label = AppLabel(app.DisplayName, resolved.RequiresAdmin, ProcessManager.Helper?.Status);
                var item = new ToolStripMenuItem(label) { Checked = running, Tag = app.Id };
                if (!string.IsNullOrEmpty(resolved.Notes))
                    item.ToolTipText = resolved.Notes;
                var captured = resolved;
                item.Click += (_, _) => ToggleApp(captured);
                appsItem.DropDownItems.Add(item);
            }
            menu.Items.Add(appsItem);
            appsItem.Enabled = !_busy;
        }

        if (menu.Items.Count > (_availableUpdate is null ? 0 : 2))
            menu.Items.Add(new ToolStripSeparator());

        var manageMenu = new ToolStripMenuItem("Manage");
        manageMenu.DropDownItems.Add("Profiles…", null, (_, _) => ManageProfiles());
        manageMenu.DropDownItems.Add("Apps…", null, (_, _) => ManageApps());
        manageMenu.DropDownItems.Add("Triggers…", null, (_, _) => ManageTriggers());
        manageMenu.Enabled = !_busy;
        menu.Items.Add(manageMenu);

        var toolsMenu = new ToolStripMenuItem("Tools");
        toolsMenu.DropDownItems.Add("Preview profile…", null, (_, _) => PreviewProfile());
        toolsMenu.DropDownItems.Add("Recent operations…", null, (_, _) => ShowOperationHistory());
        toolsMenu.DropDownItems.Add(new ToolStripSeparator());
        toolsMenu.DropDownItems.Add("Scan running processes…", null, (_, _) => RunScanner());
        toolsMenu.DropDownItems.Add("Suggest recipe from running…", null, (_, _) => SuggestRecipe());
        toolsMenu.Enabled = !_busy;
        menu.Items.Add(toolsMenu);

        var sysMenu = new ToolStripMenuItem("System");
        var helperItem = new ToolStripMenuItem(HelperStatusText(), null, (_, _) => OpenUrl(HelperHelpUrl));
        sysMenu.DropDownItems.Add(helperItem);
        sysMenu.DropDownItems.Add(new ToolStripSeparator());
        var startAtLogon = new ToolStripMenuItem("Start BgToggle at logon", null, (_, _) => ToggleStartAtLogon())
        { Checked = SafeIsStartAtLogon() };
        var restoreAll = new ToolStripMenuItem("Restore all autostart entries", null, (_, _) => RestoreAllAutostart());
        var openLogs = new ToolStripMenuItem("Open logs folder", null, (_, _) => OpenFolder(Logger.LogDir));
        sysMenu.DropDownItems.Add(startAtLogon);
        sysMenu.DropDownItems.Add(restoreAll);
        sysMenu.DropDownItems.Add(new ToolStripSeparator());
        sysMenu.DropDownItems.Add(openLogs);
        menu.Items.Add(sysMenu);

        if (_recipeIssues.Count > 0)
        {
            var issuesItem = new ToolStripMenuItem($"Recipe issues: {_recipeIssues.Count}", null,
                (_, _) => ShowRecipeIssues())
            { ForeColor = Color.DarkOrange };
            menu.Items.Add(issuesItem);
        }
        if (_configIssues.Count > 0)
        {
            var issuesItem = new ToolStripMenuItem($"Config issues: {_configIssues.Count}", null,
                (_, _) => ShowConfigIssues())
            { ForeColor = Color.DarkOrange };
            menu.Items.Add(issuesItem);
        }

        var advancedMenu = new ToolStripMenuItem("Advanced");
        advancedMenu.DropDownItems.Add("Edit config…", null, (_, _) => OpenConfigInEditor());
        advancedMenu.DropDownItems.Add("Reload config", null, (_, _) => Reload());
        menu.Items.Add(advancedMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        menu.Opening += (_, _) =>
        {
            RefreshAppCheckmarks(menu);
            helperItem.Text = HelperStatusText();
        };
        _icon.ContextMenuStrip = menu;
    }

    private void RefreshAppCheckmarks(ContextMenuStrip menu)
    {
        foreach (ToolStripItem topItem in menu.Items)
        {
            if (topItem is ToolStripMenuItem { Text: "Apps" } appsItem)
            {
                var snapshot = ProcessSnapshot.Take(_config.Apps.Select(AppResolver.Resolve));
                foreach (ToolStripItem sub in appsItem.DropDownItems)
                {
                    if (sub is ToolStripMenuItem mi && mi.Tag is string id)
                    {
                        var app = _config.Apps.FirstOrDefault(a => a.Id == id);
                        if (app is not null)
                        {
                            var resolved = AppResolver.Resolve(app);
                            mi.Checked = ProcessManager.IsRunning(resolved, snapshot);
                        }
                    }
                }
            }
        }
    }

    private void RegisterHotkeys()
    {
        _hotkeys.UnregisterAll();
        var failures = new List<string>();
        foreach (var p in _config.Profiles)
        {
            if (string.IsNullOrWhiteSpace(p.Hotkey)) continue;
            var captured = p;
            if (!_hotkeys.Register(
                    p.Hotkey,
                    p.ToggleHotkey
                        ? () => ToggleProfileShortcut(captured)
                        : () => ApplyProfile(captured)))
            {
                failures.Add(p.Hotkey);
            }
        }
        if (!string.IsNullOrWhiteSpace(_config.UndoHotkey))
        {
            if (!_hotkeys.Register(_config.UndoHotkey, UndoLastProfile))
                failures.Add(_config.UndoHotkey);
        }
        if (failures.Count > 0)
        {
            _icon.ShowBalloonTip(
                5000,
                "BgToggle — hotkey conflict",
                $"Could not register: {string.Join(", ", failures)}\nChoose another shortcut in Manage profiles.",
                ToolTipIcon.Warning);
        }
    }

    private void ApplyProfile(Profile profile) =>
        _ = ApplyProfileAsync(profile, isTriggerDriven: false);

    private void ApplyProfile(Profile profile, bool isTriggerDriven) =>
        _ = ApplyProfileAsync(profile, isTriggerDriven);

    private void ToggleProfileShortcut(Profile profile)
    {
        if (string.Equals(
                _config.ActiveProfile,
                profile.Name,
                StringComparison.OrdinalIgnoreCase) &&
            _undo.ProfileName is { } previous)
        {
            var previousProfile = _config.Profiles.FirstOrDefault(p =>
                string.Equals(
                    p.Name,
                    previous,
                    StringComparison.OrdinalIgnoreCase));
            if (previousProfile is not null)
            {
                _ = ApplyProfileAsync(previousProfile, isTriggerDriven: false, isUndo: true);
                return;
            }
        }

        _ = ApplyProfileAsync(profile, isTriggerDriven: false);
    }

    private void UndoLastProfile()
    {
        if (_undo.ProfileName is not { } previous)
        {
            _icon.ShowBalloonTip(
                2000,
                "BgToggle",
                "Nothing to undo.",
                ToolTipIcon.Info);
            return;
        }
        UndoProfile(previous);
    }

    // Applies and toggles run off the UI thread: graceful waits and service
    // stops can take tens of seconds, which used to freeze the tray, hotkeys
    // and trigger polling. One runs at a time; a profile requested meanwhile
    // is queued (latest wins) and applied when the current one finishes.
    private bool _busy;
    private (string ProfileName, bool IsTriggerDriven, bool IsUndo)? _queued;
    private string? _applyingProfileName;

    private async Task<ProfileApplyResult?> ApplyProfileAsync(
        Profile profile,
        bool isTriggerDriven,
        DiffResult? precomputedDiff = null,
        bool isUndo = false,
        bool bypassConfirmation = false)
    {
        if (_busy)
        {
            if (precomputedDiff is not null)
            {
                _icon.ShowBalloonTip(
                    2000,
                    "BgToggle",
                    "Wait for the current operation before applying this preview.",
                    ToolTipIcon.Info);
                return null;
            }
            Logger.Info($"Busy; queued profile '{profile.Name}'");
            _queued = (profile.Name, isTriggerDriven, isUndo);
            return null;
        }

        // Busy from here on: the confirm dialog pumps messages, so a hotkey
        // or trigger could otherwise start a second apply underneath it.
        _busy = true;
        try
        {
            var diff = precomputedDiff ?? ProfileApplier.Diff(profile, _config);
            var previousProfileName = _config.ActiveProfile;
            var changes = diff.ToStart.Count + diff.ToStop.Count;

            // Trigger-driven applies skip the confirm dialog — the user is in a
            // game and can't see / click a UAC-style prompt under fullscreen.
            if (!bypassConfirmation &&
                !isTriggerDriven &&
                _config.ConfirmLargeDiffs &&
                changes >= _config.LargeDiffConfirmThreshold)
            {
                var summary = BuildDiffSummary(diff);
                var ok = MessageBox.Show(
                    $"Applying \"{profile.Name}\" will make {changes} changes:\n\n{summary}\n\nContinue?",
                    "BgToggle — confirm profile apply",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (ok != DialogResult.Yes) return null;
            }

            // Record the in-flight target separately so trigger restoration
            // sees the transition target without persisting a failed apply.
            _applyingProfileName = profile.Name;
            _operationStatus = $"Applying {profile.Name}…";

            _icon.Text = $"BgToggle — applying {profile.Name}…";
            RebuildMenu();
            Logger.Info($"Applying profile '{profile.Name}' (start {diff.ToStart.Count}, stop {diff.ToStop.Count})");
            var result = await Task.Run(() => ProfileApplier.Apply(
                diff,
                msg => Logger.Info(msg),
                (completed, total, message) => _controlDispatcher.BeginInvoke(() =>
                {
                    _operationStatus = $"{completed}/{total} — {message}";
                    _icon.Text = _operationStatus;
                    RebuildMenu();
                })));
            if (result.Success)
            {
                _config = _config with { ActiveProfile = profile.Name };
                ConfigStore.Save(_config);
                _undo.RecordSuccessfulApply(
                    previousProfileName,
                    profile.Name,
                    wasUndo: isUndo || isTriggerDriven);
                RecordProfileResult(profile, result);
                _icon.ShowBalloonTip(2000, "BgToggle", $"Profile applied: {profile.Name}", ToolTipIcon.Info);
            }
            else
            {
                RecordProfileResult(profile, result);
                var failed = string.Join(", ", result.Failures.Select(x => x.App.DisplayName));
                _icon.ShowBalloonTip(5000, "BgToggle",
                    $"Profile partially applied: {profile.Name}\nFailed: {failed}", ToolTipIcon.Warning);
            }
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error($"ApplyProfile '{profile.Name}' threw", ex);
            RecordHistory(
                new OperationHistoryEntry(
                    DateTime.UtcNow,
                    OperationKind.ApplyProfile,
                    null,
                    profile.Name,
                    false,
                    ex.Message,
                    ShouldRun: true,
                    CanRetry: false));
            _icon.ShowBalloonTip(3000, "BgToggle", $"Apply failed: {ex.Message}", ToolTipIcon.Error);
            return null;
        }
        finally
        {
            _busy = false;
            _applyingProfileName = null;
            _operationStatus = null;
            _icon.Text = "BgToggle";
            RebuildMenu();
            RunQueued();
        }
    }

    private void RunQueued()
    {
        if (_queued is not { } next) return;
        _queued = null;

        // Look the profile up again: it may have been edited while queued.
        var profile = _config.Profiles.FirstOrDefault(p => p.Name == next.ProfileName);
        if (profile is null)
        {
            Logger.Warn($"Queued profile '{next.ProfileName}' no longer exists; skipping");
            return;
        }
        _ = ApplyProfileAsync(
            profile,
            next.IsTriggerDriven,
            isUndo: next.IsUndo);
    }

    private static string BuildDiffSummary(DiffResult diff)
    {
        var sb = new System.Text.StringBuilder();
        if (diff.ToStop.Count > 0)
        {
            sb.AppendLine($"Stop ({diff.ToStop.Count}):");
            foreach (var a in diff.ToStop.Take(10)) sb.AppendLine($"  • {a.DisplayName}");
            if (diff.ToStop.Count > 10) sb.AppendLine($"  …and {diff.ToStop.Count - 10} more");
        }
        if (diff.ToStart.Count > 0)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine($"Start ({diff.ToStart.Count}):");
            foreach (var a in diff.ToStart.Take(10)) sb.AppendLine($"  • {a.DisplayName}");
            if (diff.ToStart.Count > 10) sb.AppendLine($"  …and {diff.ToStart.Count - 10} more");
        }
        return sb.ToString().TrimEnd();
    }

    private async void ToggleApp(ResolvedApp app)
    {
        if (_busy)
        {
            _icon.ShowBalloonTip(2000, "BgToggle", "Busy applying a profile; try again in a moment.", ToolTipIcon.Info);
            return;
        }

        _busy = true;
        var shouldRun = !ProcessManager.IsRunning(app);
        _operationStatus = shouldRun
            ? $"Starting {app.DisplayName}…"
            : $"Stopping {app.DisplayName}…";
        RebuildMenu();
        try
        {
            var changed = await Task.Run(() =>
            {
                return ApplyRequestedAppState(app, shouldRun);
            });
            RecordHistory(
                new OperationHistoryEntry(
                    DateTime.UtcNow,
                    shouldRun ? OperationKind.StartApp : OperationKind.StopApp,
                    app.Id,
                    app.DisplayName,
                    changed,
                    changed
                        ? (shouldRun ? "Started" : "Stopped")
                        : "Did not reach the requested state",
                    shouldRun,
                    !changed));
            if (!changed)
                _icon.ShowBalloonTip(3000, "BgToggle", $"{app.DisplayName} did not reach the requested state.", ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            Logger.Error($"Toggle '{app.DisplayName}' threw", ex);
            RecordHistory(
                new OperationHistoryEntry(
                    DateTime.UtcNow,
                    ProcessManager.IsRunning(app)
                        ? OperationKind.StopApp
                        : OperationKind.StartApp,
                    app.Id,
                    app.DisplayName,
                    false,
                    ex.Message,
                    !ProcessManager.IsRunning(app),
                    CanRetry: true));
        }
        finally
        {
            _busy = false;
            _operationStatus = null;
            RebuildMenu();
            RunQueued();
        }
    }

    private static bool ApplyRequestedAppState(ResolvedApp app, bool shouldRun)
    {
        var diff = shouldRun
            ? new DiffResult(
                new[] { app },
                Array.Empty<ResolvedApp>(),
                Array.Empty<ResolvedApp>())
            : new DiffResult(
                Array.Empty<ResolvedApp>(),
                new[] { app },
                Array.Empty<ResolvedApp>());
        return ProfileApplier.Apply(diff, msg => Logger.Info(msg)).Success;
    }

    private void PreviewProfile()
    {
        using var dialog = new ProfilePreviewDialog(_config);
        if (dialog.ShowDialog() != DialogResult.OK ||
            dialog.SelectedProfile is not { } profile ||
            dialog.Preview is not { } preview)
        {
            return;
        }

        var current = ProfilePreviewBuilder.Build(profile, _config);
        if (!string.Equals(
            preview.ConfigFingerprint,
            current.ConfigFingerprint,
            StringComparison.Ordinal))
        {
            MessageBox.Show(
                "Configuration or running process state changed after this preview was created. Preview the profile again.",
                "BgToggle — preview stale",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _ = ApplyProfileAsync(
            profile,
            isTriggerDriven: false,
            precomputedDiff: preview.Diff,
            bypassConfirmation: true);
    }

    private void UndoProfile(string profileName)
    {
        var profile = _config.Profiles.FirstOrDefault(p =>
            string.Equals(p.Name, profileName, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            _undo.Clear();
            RebuildMenu();
            return;
        }
        _ = ApplyProfileAsync(profile, isTriggerDriven: false, isUndo: true);
    }

    private void ShowOperationHistory()
    {
        using var dialog = new OperationHistoryDialog(_history.Entries);
        if (dialog.ShowDialog() == DialogResult.OK &&
            dialog.SelectedRetry is { } retry)
        {
            RetryOperation(retry);
        }
    }

    private async void RetryOperation(OperationHistoryEntry entry)
    {
        if (_busy)
        {
            _icon.ShowBalloonTip(
                2000,
                "BgToggle",
                "Wait for the current operation before retrying.",
                ToolTipIcon.Info);
            return;
        }

        var definition = _config.Apps.FirstOrDefault(a =>
            string.Equals(a.Id, entry.AppId, StringComparison.OrdinalIgnoreCase));
        if (definition is null)
        {
            _icon.ShowBalloonTip(
                3000,
                "BgToggle",
                $"Cannot retry: app '{entry.Target}' is no longer configured.",
                ToolTipIcon.Warning);
            return;
        }

        var app = AppResolver.Resolve(definition);
        _busy = true;
        _operationStatus = $"Retrying {app.DisplayName}…";
        RebuildMenu();
        try
        {
            var success = await Task.Run(() => ApplyRequestedAppState(app, entry.ShouldRun));
            RecordHistory(entry with
            {
                Timestamp = DateTime.UtcNow,
                Success = success,
                Detail = success ? "Retry succeeded" : "Retry did not reach the requested state",
                CanRetry = !success
            });
            _icon.ShowBalloonTip(
                3000,
                "BgToggle",
                success ? $"Retry succeeded: {app.DisplayName}" : $"Retry failed: {app.DisplayName}",
                success ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            Logger.Error($"Retry '{entry.Target}' threw", ex);
            RecordHistory(entry with
            {
                Timestamp = DateTime.UtcNow,
                Success = false,
                Detail = ex.Message,
                CanRetry = true
            });
            _icon.ShowBalloonTip(
                3000,
                "BgToggle",
                $"Retry failed: {entry.Target}\n{ex.Message}",
                ToolTipIcon.Warning);
        }
        finally
        {
            _busy = false;
            _operationStatus = null;
            RebuildMenu();
            RunQueued();
        }
    }

    private void RecordProfileResult(Profile profile, ProfileApplyResult result)
    {
        RecordHistory(
            new OperationHistoryEntry(
                DateTime.UtcNow,
                OperationKind.ApplyProfile,
                null,
                profile.Name,
                result.Success,
                result.Success
                    ? $"{result.Apps.Count} app operation(s) completed"
                    : $"{result.Failures.Count} app operation(s) failed",
                ShouldRun: true,
                CanRetry: false));

        foreach (var app in result.Apps)
        {
            RecordHistory(
                new OperationHistoryEntry(
                    DateTime.UtcNow,
                    app.ShouldRun ? OperationKind.StartApp : OperationKind.StopApp,
                    app.App.Id,
                    app.App.DisplayName,
                    app.Success,
                    app.Success
                        ? (app.ShouldRun ? "Started" : "Stopped")
                        : string.Join("; ", app.Errors),
                    app.ShouldRun,
                    !app.Success));
        }
    }

    private void RecordHistory(OperationHistoryEntry entry) =>
        _history.Add(entry);

    private Task<TrayControlResponse> DispatchControlRequest(TrayControlRequest request)
    {
        var completion = new TaskCompletionSource<TrayControlResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (_controlDispatcher.IsDisposed)
        {
            completion.SetResult(new TrayControlResponse(
                TrayControlProtocol.Version,
                false,
                ExitCode.NotRunning,
                Error: "BgToggle is shutting down."));
            return completion.Task;
        }

        try
        {
            _controlDispatcher.BeginInvoke(async () =>
            {
                try
                {
                    completion.TrySetResult(await HandleControlRequest(request));
                }
                catch (Exception ex)
                {
                    Logger.Error("Control command failed", ex);
                    completion.TrySetResult(new TrayControlResponse(
                        TrayControlProtocol.Version,
                        false,
                        ExitCode.GeneralError,
                        Error: ex.Message));
                }
            });
        }
        catch (ObjectDisposedException ex)
        {
            completion.TrySetException(ex);
        }
        return completion.Task;
    }

    private async Task<TrayControlResponse> HandleControlRequest(TrayControlRequest request)
    {
        if (request.Protocol != TrayControlProtocol.Version)
            return ControlFailure(ExitCode.InvalidCommand, "unsupported control protocol");

        return request.Command switch
        {
            "status" => ControlSuccess(BuildStatusOutput(request.Json)),
            "listProfiles" => ControlSuccess(BuildProfilesOutput(request.Json)),
            "listApps" => ControlSuccess(BuildAppsOutput(request.Json)),
            "applyProfile" => await ApplyControlProfile(request),
            _ => ControlFailure(
                ExitCode.InvalidCommand,
                $"unknown command '{request.Command}'. Run `BgToggle.exe help` for usage.")
        };
    }

    private string BuildStatusOutput(bool json)
    {
        var status = new
        {
            version = typeof(Program).Assembly.GetName().Version?.ToString(3),
            activeProfile = _config.ActiveProfile,
            applyingProfile = _applyingProfileName,
            busy = _busy,
            helper = ProcessManager.Helper?.Status.ToString()
        };
        return json
            ? JsonSerializer.Serialize(status, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            : $"Version: {status.version}\nActive profile: {status.activeProfile ?? "(none)"}\n" +
              $"Applying: {status.applyingProfile ?? "(none)"}\nHelper: {status.helper ?? "unknown"}";
    }

    private string BuildProfilesOutput(bool json)
    {
        var profiles = _config.Profiles.Select(profile => new
        {
            name = profile.Name,
            active = string.Equals(
                profile.Name,
                _config.ActiveProfile,
                StringComparison.OrdinalIgnoreCase),
            appCount = profile.AllApps ? _config.Apps.Count : profile.AppIds.Count,
            allApps = profile.AllApps
        }).ToList();
        return json
            ? JsonSerializer.Serialize(profiles, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            : string.Join(
                Environment.NewLine,
                profiles.Select(p => $"{(p.active ? "*" : " ")} {p.name} ({p.appCount} apps)"));
    }

    private string BuildAppsOutput(bool json)
    {
        var snapshot = ProcessSnapshot.Take(_config.Apps.Select(AppResolver.Resolve));
        var apps = _config.Apps.Select(AppResolver.Resolve).Select(app => new
        {
            id = app.Id,
            name = app.DisplayName,
            running = ProcessManager.IsRunning(app, snapshot),
            requiresAdmin = app.RequiresAdmin,
            recipe = app.RecipeId
        }).ToList();
        return json
            ? JsonSerializer.Serialize(apps, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            : string.Join(
                Environment.NewLine,
                apps.Select(a => $"{(a.running ? "*" : " ")} {a.id} — {a.name}"));
    }

    private async Task<TrayControlResponse> ApplyControlProfile(TrayControlRequest request)
    {
        if (!request.Confirmed)
            return ControlFailure(
                ExitCode.ConfirmationRequired,
                "Profile changes require --yes.");

        var profile = _config.Profiles.FirstOrDefault(p =>
            string.Equals(
                p.Name,
                request.Target,
                StringComparison.OrdinalIgnoreCase));
        if (profile is null)
            return ControlFailure(
                ExitCode.InvalidCommand,
                $"Profile '{request.Target}' was not found.");

        var result = await ApplyProfileAsync(
            profile,
            isTriggerDriven: false,
            bypassConfirmation: true);
        if (result is null)
            return ControlFailure(
                _busy ? ExitCode.GeneralError : ExitCode.NotRunning,
                $"Profile '{profile.Name}' was not applied.");
        if (!result.Success)
            return ControlFailure(
                ExitCode.GeneralError,
                $"Profile '{profile.Name}' partially failed: " +
                string.Join(", ", result.Failures.Select(f => f.App.DisplayName)));

        var payload = request.Json
            ? JsonSerializer.Serialize(
                new { profile = profile.Name, applied = true, operations = result.Apps.Count },
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
            : $"Profile applied: {profile.Name}";
        return ControlSuccess(payload);
    }

    private static TrayControlResponse ControlSuccess(string output) =>
        new(TrayControlProtocol.Version, true, ExitCode.Success, output);

    private static TrayControlResponse ControlFailure(int exitCode, string error) =>
        new(TrayControlProtocol.Version, false, exitCode, Error: error);

    private void RunScanner()
    {
        var existingIds = _config.Apps.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = RecipeScanner.Scan().Where(m => !existingIds.Contains(m.Recipe.Id)).ToList();

        if (matches.Count == 0)
        {
            MessageBox.Show("No new known apps detected (or all already in config).",
                "BgToggle scan", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new ScanDialog(matches);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        var apps = _config.Apps.ToList();
        foreach (var picked in dlg.Selected)
        {
            apps.Add(new AppDefinition(
                Id: picked.Recipe.Id,
                DisplayName: picked.Recipe.DisplayName,
                ExeName: picked.Recipe.ProcessNames.FirstOrDefault() ?? "",
                LaunchPath: picked.DetectedLaunchPath,
                RecipeId: picked.Recipe.Id
            ));
        }
        var updated = _config with { Apps = apps };
        if (!TrySaveValidated(updated, "scanned apps")) return;
        _config = updated;
        RebuildMenu();
    }

    private void SuggestRecipe()
    {
        Cursor.Current = Cursors.WaitCursor;
        List<ProcessCandidate> candidates;
        try { candidates = ProcessSuggester.Suggest(); }
        finally { Cursor.Current = Cursors.Default; }

        if (candidates.Count == 0)
        {
            MessageBox.Show(
                "No unmatched user processes found. Either everything running is already covered by a recipe, or all candidates are Windows-internal.",
                "BgToggle", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new RecipeSuggestDialog(candidates);
        dlg.ShowDialog();
        // After save, force a recipe reload so saved local recipes appear.
        RecipeStore.Load(forceReload: true);
        RebuildMenu();
    }

    private void ManageProfiles()
    {
        using var dlg = new ProfileEditor(
            _config.Profiles,
            _config.Apps,
            _config.UndoHotkey);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        var newProfiles = dlg.Result.ToList();
        var updated = _config with
        {
            Profiles = newProfiles,
            UndoHotkey = dlg.UndoHotkeyResult
        };
        foreach (var rename in dlg.Renames)
            updated = ConfigValidator.ReplaceProfileReferences(updated, rename.Key, rename.Value);
        if (updated.ActiveProfile is not null &&
            !updated.Profiles.Any(p => string.Equals(p.Name, updated.ActiveProfile, StringComparison.OrdinalIgnoreCase)))
        {
            updated = updated with { ActiveProfile = null };
        }
        if (!TrySaveValidated(updated, "profiles")) return;
        _config = updated;
        RegisterHotkeys();
        RebuildMenu();
    }

    private void ManageApps()
    {
        using var dlg = new AppEditor(_config.Apps, RecipeStore.Load());
        if (dlg.ShowDialog() != DialogResult.OK) return;

        var newApps = dlg.Result.ToList();
        var newIds = newApps.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var renamed = ConfigValidator.ReplaceAppReferences(_config, dlg.Renames);

        // Preserve profile memberships across app ID edits, and strip only
        // memberships for apps that were actually removed.
        var newProfiles = renamed.Profiles
            .Select(p => p with
            {
                AppIds = new HashSet<string>(
                    p.AppIds.Where(id => newIds.Contains(id)))
            })
            .ToList();

        var updated = _config with { Apps = newApps, Profiles = newProfiles };
        if (!TrySaveValidated(updated, "apps")) return;
        _config = updated;
        RebuildMenu();
    }

    private void ManageTriggers()
    {
        var existing = _config.Triggers ?? new List<Trigger>();
        using var dlg = new TriggerEditor(existing, _config.Profiles.Select(p => p.Name));
        if (dlg.ShowDialog() != DialogResult.OK) return;

        var updated = _config with { Triggers = dlg.Result.ToList() };
        if (!TrySaveValidated(updated, "triggers")) return;
        _config = updated;
        _triggerCoordinator.Reset();
        // Re-prime so newly added triggers don't fire for already-running apps.
        _triggers?.Prime();
        Logger.Info($"Saved {_config.Triggers!.Count} trigger(s); re-primed watcher");
    }

    private static bool SafeIsStartAtLogon()
    {
        try { return TrayAutostart.IsEnabled(); }
        catch (Exception ex) { Logger.Error("Reading start-at-logon failed", ex); return false; }
    }

    private void ToggleStartAtLogon()
    {
        try
        {
            var enable = !TrayAutostart.IsEnabled();
            TrayAutostart.Set(enable, Application.ExecutablePath);
            Logger.Info($"Start at logon {(enable ? "enabled" : "disabled")}");
        }
        catch (Exception ex)
        {
            Logger.Error("Changing start-at-logon failed", ex);
        }
        RebuildMenu();
    }

    private void RestoreAllAutostart()
    {
        try
        {
            var n = AutostartManager.RestoreAllForCurrentUser();
            Logger.Info($"Restored {n} autostart entr{(n == 1 ? "y" : "ies")}");
            _icon.ShowBalloonTip(2000, "BgToggle", $"Restored {n} autostart entr{(n == 1 ? "y" : "ies")}", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Logger.Error("Restore all autostart entries failed", ex);
            _icon.ShowBalloonTip(3000, "BgToggle", $"Restore failed: {ex.Message}", ToolTipIcon.Error);
        }
    }

    private void ShowRecipeIssues()
    {
        var text = string.Join(Environment.NewLine, _recipeIssues.Select(i => i.ToString()));
        MessageBox.Show(text, "Recipe issues", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ShowConfigIssues()
    {
        var text = string.Join(Environment.NewLine, _configIssues.Select(i => i.ToString()));
        MessageBox.Show(text, "Config issues", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void RefreshConfigIssues()
    {
        _configIssues = ConfigValidator.Validate(_config);
        if (_configIssues.Count > 0)
        {
            Logger.Info($"Config validator found {_configIssues.Count} issue(s):");
            foreach (var issue in _configIssues) Logger.Info($"  {issue}");
        }
    }

    private bool TrySaveValidated(Config updated, string area)
    {
        var issues = ConfigValidator.Validate(updated);
        if (issues.Any(i => i.Severity == "ERROR"))
        {
            MessageBox.Show(
                string.Join(Environment.NewLine, issues.Select(i => i.ToString())),
                $"BgToggle — cannot save {area}", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        ConfigStore.Save(updated);
        _configIssues = issues;
        return true;
    }

    private const string HelperHelpUrl = "https://github.com/emanuellonnberg/bgtoggle-windows#helper-service";

    /// <summary>
    /// "(admin)" only matters when nothing can act with admin rights for the
    /// user; with the helper running it is noise.
    /// </summary>
    internal static string AppLabel(string displayName, bool requiresAdmin, HelperStatus? helperStatus) =>
        requiresAdmin && helperStatus != HelperStatus.Running ? $"{displayName}  (admin)" : displayName;

    private static string HelperStatusText() => ProcessManager.Helper?.Status switch
    {
        HelperStatus.Running => "Helper: running",
        HelperStatus.Incompatible => "Helper: incompatible version (reinstall)",
        HelperStatus.Refused => "Helper: only works with the installed BgToggle",
        _ => "Helper: not installed"
    };

    private static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Error($"OpenUrl({url}) failed", ex); }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Logger.Error($"OpenFolder({path}) failed", ex); }
    }

    private static void OpenConfigInEditor()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ConfigStore.ConfigPath) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No .json file association on this machine.
            System.Diagnostics.Process.Start("notepad.exe", $"\"{ConfigStore.ConfigPath}\"");
        }
    }

    private void Reload()
    {
        Config loaded;
        try
        {
            loaded = ConfigStore.Load();
        }
        catch (ConfigLoadException ex)
        {
            Logger.Error("Reload failed; keeping current config", ex);
            MessageBox.Show($"{ex.Message}\n\nFix the file and reload again. The current config stays active.",
                "BgToggle — config error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _config = loaded;
        RefreshConfigIssues();
        _triggerCoordinator.Reset();
        var recipes = RecipeStore.Load(forceReload: true);
        _recipeIssues = RecipeValidator.Validate(recipes);
        RegisterHotkeys();
        // Re-prime so triggers added or re-enabled in the file don't fire on
        // the next poll for apps that are simply already running (or not).
        _triggers?.Prime();
        RebuildMenu();
    }

    protected override void ExitThreadCore()
    {
        _controlServer?.Dispose();
        _controlDispatcher.Dispose();
        _icon.Visible = false;
        var ico = _icon.Icon;
        _icon.Dispose();
        ico?.Dispose();
        _hotkeys.Dispose();
        _updateTimer.Dispose();
        _triggers?.Dispose();
        base.ExitThreadCore();
    }
}
