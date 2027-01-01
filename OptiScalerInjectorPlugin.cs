using OptiScalerInjector.Services;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Controls.Primitives;

namespace OptiScalerInjector
{
    public class OptiScalerInjectorPlugin : GenericPlugin
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly OptiScalerInjectorSettings settings;

        // Cache resolved inject folders so repeated button clicks do not re-walk large installs.
        private readonly ConcurrentDictionary<Guid, string> targetFolderCache =
            new ConcurrentDictionary<Guid, string>();

        // Auto-inject can be triggered by both Playnite install events and database
        // changes (manual game/EXE additions). Keep one pending job per game and
        // remember the last path signature so metadata refreshes do not reinject.
        private readonly ConcurrentDictionary<Guid, byte> autoInjectPending =
            new ConcurrentDictionary<Guid, byte>();
        private readonly ConcurrentDictionary<Guid, string> autoInjectSignatures =
            new ConcurrentDictionary<Guid, string>();

        // Generate your own GUID for a real release: Tools > Create GUID in Visual Studio,
        // or `[guid]::NewGuid()` in PowerShell.
        public override Guid Id { get; } = Guid.Parse("6f2a9d3e-6c2b-4a2e-9f7b-3a2e6c2b4a2e");

        public OptiScalerInjectorPlugin(IPlayniteAPI api) : base(api)
        {
            ReshadeManagerLink.Initialize(api.Paths.ExtensionsDataPath);
            settings = new OptiScalerInjectorSettings(this);
            Properties = new GenericPluginProperties
            {
                HasSettings = true
            };
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            yield return new MainMenuItem
            {
                Description = "Open global settings",
                MenuSection = "OptiScaler Manager",
                Action = _ => OpenGlobalSettingsWindow()
            };
        }

        public override ISettings GetSettings(bool firstRunSettings) => settings;

        // Used by GameSettingsViewModel so the per-game settings window can read
        // things like the available proxy DLL list and set per-game overrides
        // without duplicating logic that already lives on OptiScalerInjectorSettings.
        internal OptiScalerInjectorSettings Settings => settings;

        internal MessageBoxResult ShowPopupMessage(
            string message,
            string title,
            MessageBoxButton buttons = MessageBoxButton.OK)
        {
            // Choice dialogs are safety/consent prompts and remain visible even when
            // optional result popups are disabled.
            if (buttons == MessageBoxButton.OK && !settings.ShowPopups)
                return MessageBoxResult.OK;
            return PlayniteApi.Dialogs.ShowMessage(message, title, buttons);
        }

        internal void ShowPopupErrorMessage(string message, string title)
        {
            if (!settings.ShowPopups)
            {
                logger.Warn("OptiScaler Manager popup suppressed (" + title + "): " + message);
                return;
            }
            PlayniteApi.Dialogs.ShowErrorMessage(message, title);
        }

        public override UserControl GetSettingsView(bool firstRunSettings) =>
            new OptiScalerInjectorSettingsView();

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            base.OnApplicationStarted(args);
            PluginUpdate.Start(GetPluginUserDataPath(), PlayniteApi);
            if (!settings.ShowPopups) ClearPopupNotifications();
            PlayniteApi.Database.Games.ItemCollectionChanged += Games_ItemCollectionChanged;
            PlayniteApi.Database.Games.ItemUpdated += Games_ItemUpdated;
            try { InputManager.Current.PreProcessInput += OnPreProcessInput; } catch (Exception ex) { logger.Warn("OptiScalerInjector: shortcut registration failed: " + ex.Message); }
            logger.Info("OptiScalerInjector: auto-inject database hooks registered.");
            InjectInstalledGames();

            if (settings.AutoUpdateOnLaunch && settings.PendingAutomaticGameUpdates.Count > 0)
                Application.Current?.Dispatcher?.BeginInvoke(new Action(() => FlushPendingAutomaticGameUpdates()));

            if (settings.AutoUpdateOnLaunch || ManagedUpdateChecker.IsDue(settings))
            {
                // Never hand the live WPF-bound settings object to a worker thread.
                // A serialized clone is plain data and is safe for the network check.
                var updateSettingsSnapshot = Serialization.GetClone(settings);
                _ = Task.Run(() =>
                {
                    try
                    {
                        var report = ManagedUpdateChecker.Check(updateSettingsSnapshot);
                        Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                        {
                            settings.LastUpdateCheckUtcIso = DateTime.UtcNow.ToString("o");
                            settings.RecordUpdateAvailability(report);
                            settings.Persist();
                            ShowUpdateNotifications(report);
                            var hasNonHelixUpdates = report != null &&
                                (report.OptiStableHasUpdate || report.OptiNightlyHasUpdate || report.CybomanHasUpdate);
                            if (settings.AutoUpdateOnLaunch && hasNonHelixUpdates)
                                RunAutoUpdate(report);
                            else
                            {
                                if (settings.AutoUpdateOnLaunch && report?.HasIncompleteChecks == true)
                                    Notify("optiscaler-injector-autoupdate-incomplete", "Some installed components could not be checked automatically:\n" + report.Summary, NotificationType.Error, true);
                            }
                        }));
                    }
                    catch (Exception ex)
                    {
                        logger.Warn("OptiScalerInjector: automatic managed update check failed: " + ex);
                    }
                });
            }
        }

        private bool autoUpdateRunning;

        /// <summary>Update only the tracked installed components flagged by the launch check.</summary>
        private async void RunAutoUpdate(ManagedUpdateReport report)
        {
            if (autoUpdateRunning) return;
            autoUpdateRunning = true;
            try
            {
                var view = new OptiScalerInjectorSettingsView { DataContext = settings };
                var summary = await view.RunUpdateAllAsync(silent: true, report: report, excludeHelixSr: true);
                if (report.HasIncompleteChecks)
                    summary += " Some checks were incomplete: " + report.Summary;
                if (!string.IsNullOrWhiteSpace(summary))
                    Notify(
                        "optiscaler-injector-autoupdate",
                        (view.LastUpdateAllHadFailures ? "OptiScaler Manager updated on launch, with errors. " : "OptiScaler Manager updated on launch. ") + summary,
                        (view.LastUpdateAllHadFailures || report.HasIncompleteChecks) ? NotificationType.Error : NotificationType.Info,
                        true);
            }
            catch (Exception ex)
            {
                logger.Warn("OptiScalerInjector: automatic update on launch failed: " + ex);
                Notify("optiscaler-injector-autoupdate-failed", "OptiScaler Manager could not update automatically: " + ex.Message, NotificationType.Error, true);
            }
            finally
            {
                autoUpdateRunning = false;
            }
        }

        public override void OnGameStopped(OnGameStoppedEventArgs args)
        {
            base.OnGameStopped(args);
            if (!settings.AutoUpdateOnLaunch || settings.PendingAutomaticGameUpdates.Count == 0) return;
            // Playnite can still mark the game as running while the event is firing.
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500).ConfigureAwait(false);
                Application.Current?.Dispatcher?.BeginInvoke(new Action(() => FlushPendingAutomaticGameUpdates()));
            });
        }

        // Queue only existing injections using the updated source(s). Never migrate to another
        // folder, or silently install into a game that did not already have OptiScaler.
        internal string QueueAutomaticGameRefresh(IEnumerable<string> channels, bool helix, bool fsr402, bool fsr411, IEnumerable<string> cybomanVariants)
        {
            var builds = new HashSet<string>(channels ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var variants = new HashSet<string>(cybomanVariants ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var queued = 0;
            foreach (var game in PlayniteApi.Database.Games.ToList())
            {
                if (game == null) continue;
                try
                {
                    var target = ResolveTargetFolder(game);
                    if (string.IsNullOrWhiteSpace(target) || !File.Exists(Path.Combine(target, "OptiScaler.ini"))) continue;
                    var mode = settings.GetFsr4ModeForGame(game.Id);
                    var channel = settings.GetOptiScalerChannelForGame(game.Id);
                    var activeVariant = Fsr4ShaderOverrideToggler.GetState(target) ? Fsr4ShaderOverrideToggler.NormalizeVariant(Fsr4ShaderOverrideToggler.GetVariant(target)) : null;
                    var affected = builds.Contains(channel ?? string.Empty) ||
                        (helix && (settings.GetHelixSrForGame(game.Id) || string.Equals(channel, "helixsr", StringComparison.OrdinalIgnoreCase))) ||
                        (fsr402 && (string.Equals(mode, "FSR 4.0.2d", StringComparison.OrdinalIgnoreCase) || Fsr4Int8Toggler.GetModelState(target) == Fsr4ModelState.Fsr402Int8Forced)) ||
                        (fsr411 && (string.Equals(mode, "FSR 4.1.1b", StringComparison.OrdinalIgnoreCase) || Fsr4XyzToggler.GetState(target))) ||
                        (activeVariant != null && variants.Contains(activeVariant));
                    if (!affected || settings.PendingAutomaticGameUpdates.Contains(game.Id)) continue;
                    settings.PendingAutomaticGameUpdates.Add(game.Id);
                    queued++;
                }
                catch (Exception ex) { logger.Warn("OptiScalerInjector: could not queue game refresh for " + game.Name + ": " + ex.Message); }
            }
            settings.Persist(); // Save the queue before touching game files.
            var result = FlushPendingAutomaticGameUpdates();
            return queued + " previously injected game(s) queued. " + result;
        }

        private string FlushPendingAutomaticGameUpdates()
        {
            if (!settings.AutoUpdateOnLaunch || settings.PendingAutomaticGameUpdates.Count == 0) return "";
            var refreshed = 0;
            var failed = 0;
            // A running or launching entry can share its target folder with another library entry.
            // Defer the entire queue until Playnite reports no games running or launching.
            foreach (var id in settings.PendingAutomaticGameUpdates.ToList())
            {
                if (PlayniteApi.Database.Games.Any(g => g != null && (g.IsRunning || g.IsLaunching))) break;
                var game = PlayniteApi.Database.Games.FirstOrDefault(g => g != null && g.Id == id);
                if (game == null) { failed++; continue; }
                try
                {
                    var target = ResolveTargetFolder(game);
                    if (string.IsNullOrWhiteSpace(target)) { failed++; continue; }
                    // If the user removed OptiScaler while waiting, don't reinstall it.
                    if (!File.Exists(Path.Combine(target, "OptiScaler.ini")))
                    {
                        settings.PendingAutomaticGameUpdates.Remove(id);
                        settings.Persist();
                        continue;
                    }
                    bool success = false;
                    UpdateInstalledGames(gameIdFilter: id, onComplete: ok => success = ok);
                    if (success) { settings.PendingAutomaticGameUpdates.Remove(id); settings.Persist(); refreshed++; }
                    else failed++;
                }
                catch (Exception ex) { failed++; logger.Warn("OptiScalerInjector: automatic game refresh failed for " + game.Name + ": " + ex.Message); }
            }
            var remaining = settings.PendingAutomaticGameUpdates.Count;
            var message = "Refreshed " + refreshed + " game(s)." +
                (remaining > 0 ? " " + remaining + " game(s) still pending (running, unavailable, or refresh failed); retry after games close or on next launch." : "");
            if (remaining > 0 || refreshed > 0)
                Notify("optiscaler-injector-game-refresh", message, failed > 0 ? NotificationType.Error : NotificationType.Info, true);
            return message;
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args)
        {
            ++gameSettingsGeneration;
            gameSettingsOpen = false;
            try
            {
                PlayniteApi.Database.Games.ItemCollectionChanged -= Games_ItemCollectionChanged;
                PlayniteApi.Database.Games.ItemUpdated -= Games_ItemUpdated;
                InputManager.Current.PreProcessInput -= OnPreProcessInput;
            }
            catch { }
            base.OnApplicationStopped(args);
        }

        /// <summary>
        /// Injects games that were already installed. Runs one game at a time on the UI thread, with a pause
        /// between games. TryAutoInject skips removed, already injected and unsupported games.
        /// </summary>
        private void InjectInstalledGames()
        {
            Application.Current?.Dispatcher?.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await Task.Delay(10000);
                    foreach (var game in PlayniteApi.Database.Games.ToList())
                    {
                        if (!settings.AutoInjectOnInstall) return;
                        if (settings.IsAutoInjectOptedOut(game.Id) || !IsPcGame(game) || !IsGameInstalledOnDisk(game)) continue;
                        try { TryAutoInject(game); }
                        catch (Exception ex) { logger.Warn(ex, "OptiScalerInjector: auto-inject failed for " + game.Name); }
                        await Task.Delay(200);
                    }
                }
                catch (Exception ex) { logger.Warn(ex, "OptiScalerInjector: injecting installed games failed"); }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void Games_ItemCollectionChanged(object sender, ItemCollectionChangedEventArgs<Game> e)
        {
            try
            {
                if (!settings.AutoInjectOnInstall || e?.AddedItems == null)
                    return;

                foreach (var game in e.AddedItems)
                {
                    // This is the path used by manually-added games. OnGameInstalled is
                    // not guaranteed to fire for a game created from an arbitrary EXE.
                    try { ScheduleAutoInject(game, "game added"); }
                    catch (Exception ex) { logger.Warn("OptiScalerInjector: schedule on add failed: " + ex.Message); }
                }
            }
            catch (Exception ex)
            {
                logger.Warn("OptiScalerInjector: ItemCollectionChanged handler failed: " + ex.Message);
            }
        }

        private void Games_ItemUpdated(object sender, ItemUpdatedEventArgs<Game> e)
        {
            try
            {
                if (e?.UpdatedItems == null)
                    return;

                foreach (var update in e.UpdatedItems)
                {
                    try
                    {
                        var game = update?.NewData;
                        if (game == null)
                            continue;

                        // Path edits must invalidate detection even with auto-inject off.
                        targetFolderCache.TryRemove(game.Id, out _);
                        if (!settings.AutoInjectOnInstall) continue;

                        // A manual game can be inserted first and have its play action/path
                        // committed in a follow-up DB update. Only schedule when the path
                        // signature changes, so ordinary metadata edits are ignored.
                        var signature = GetAutoInjectSignature(game);
                        if (string.IsNullOrWhiteSpace(signature))
                            continue;

                        if (autoInjectSignatures.TryGetValue(game.Id, out var previous) &&
                            string.Equals(previous, signature, StringComparison.OrdinalIgnoreCase))
                            continue;

                        targetFolderCache.TryRemove(game.Id, out _);
                        ScheduleAutoInject(game, "game path updated");
                    }
                    catch (Exception ex)
                    {
                        logger.Warn("OptiScalerInjector: ItemUpdated entry failed: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Warn("OptiScalerInjector: ItemUpdated handler failed: " + ex.Message);
            }
        }

        private void ScheduleAutoInject(Game game, string reason)
        {
            if (!settings.AutoInjectOnInstall || game == null)
                return;

            if (settings.IsAutoInjectOptedOut(game.Id))
            {
                logger.Info($"OptiScalerInjector: auto-inject skipped for '{game.Name}' — user removed OptiScaler (opt-out until manual inject).");
                return;
            }

            if (!IsPcGame(game))
            {
                logger.Debug($"OptiScalerInjector: auto-inject skipped for '{game.Name}' (not a PC game).");
                return;
            }

            if (!IsGameInstalledOnDisk(game))
            {
                logger.Debug($"OptiScalerInjector: auto-inject skipped for '{game.Name}' (not installed).");
                return;
            }

            var signature = GetAutoInjectSignature(game);
            if (!string.IsNullOrWhiteSpace(signature))
            {
                if (autoInjectSignatures.TryGetValue(game.Id, out var previous) &&
                    string.Equals(previous, signature, StringComparison.OrdinalIgnoreCase))
                    return;
                autoInjectSignatures[game.Id] = signature;
            }

            if (!autoInjectPending.TryAdd(game.Id, 0))
                return;

            var gameId = game.Id;
            var gameName = game.Name ?? gameId.ToString();
            logger.Info($"OptiScalerInjector: scheduling auto-inject for '{gameName}' ({reason}).");

            _ = Task.Run(async () =>
            {
                try
                {
                    await DelayedAutoInjectAsync(gameId, gameName).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.Error(ex, $"OptiScalerInjector: auto-inject failed for '{gameName}'.");
                }
                finally
                {
                    autoInjectPending.TryRemove(gameId, out _);
                }
            });
        }

        /// <summary>
        /// Auto-inject only targets native Windows PC games. Emulated games (emulator play
        /// action, or a console/other non-Windows platform) are skipped. Games with no
        /// platform set are treated as PC, since manually added EXEs usually have none.
        /// Manual "Inject OptiScaler" from the game menu is not affected.
        /// </summary>
        private static bool IsPcGame(Game game)
        {
            if (game == null)
                return false;

            try
            {
                if (game.GameActions != null &&
                    game.GameActions.Any(a => a.Type == GameActionType.Emulator))
                    return false;

                if (game.Platforms == null || game.Platforms.Count == 0)
                    return true;

                return game.Platforms.Any(p =>
                    string.Equals(p?.SpecificationId, "pc_windows", StringComparison.OrdinalIgnoreCase) ||
                    (p?.Name != null && p.Name.StartsWith("PC (Windows)", StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(p?.Name, "Windows", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// Auto-inject only touches games that are really installed: Playnite marks them installed and the
        /// install folder exists, or (for manually added EXEs, which are not always marked installed) the
        /// play action points at an executable that exists on disk. Library entries that are not installed
        /// never qualify.
        /// </summary>
        private bool IsGameInstalledOnDisk(Game game)
        {
            if (game == null) return false;
            try
            {
                if (game.IsInstalled &&
                    !string.IsNullOrWhiteSpace(game.InstallDirectory) &&
                    Directory.Exists(game.InstallDirectory))
                    return true;

                var playAction = game.GameActions?.FirstOrDefault(a => a.IsPlayAction && a.Type == GameActionType.File);
                if (playAction == null) return false;

                var expanded = PlayniteApi.ExpandGameVariables(game, playAction);
                var path = expanded?.Path ?? playAction.Path;
                if (string.IsNullOrWhiteSpace(path)) return false;
                if (!Path.IsPathRooted(path))
                {
                    var baseDir = !string.IsNullOrWhiteSpace(expanded?.WorkingDir ?? playAction.WorkingDir)
                        ? (expanded?.WorkingDir ?? playAction.WorkingDir)
                        : game.InstallDirectory;
                    if (string.IsNullOrWhiteSpace(baseDir)) return false;
                    path = Path.Combine(baseDir, path);
                }
                return File.Exists(path);
            }
            catch { return false; }
        }

        private string GetAutoInjectSignature(Game game)
        {
            if (game == null)
                return null;

            string actionPath = null;
            string actionWorkingDir = null;
            try
            {
                var playAction = game.GameActions?.FirstOrDefault(a => a.IsPlayAction && a.Type == GameActionType.File);
                if (playAction != null)
                {
                    var expanded = PlayniteApi.ExpandGameVariables(game, playAction);
                    actionPath = expanded?.Path ?? playAction.Path;
                    actionWorkingDir = expanded?.WorkingDir ?? playAction.WorkingDir;
                }
            }
            catch { }

            if (string.IsNullOrWhiteSpace(game.InstallDirectory) && string.IsNullOrWhiteSpace(actionPath))
                return null;

            return string.Join("|", new[]
            {
                game.InstallDirectory ?? string.Empty,
                actionWorkingDir ?? string.Empty,
                actionPath ?? string.Empty
            });
        }

        public override void OnGameInstalled(OnGameInstalledEventArgs args)
        {
            if (!settings.AutoInjectOnInstall)
            {
                logger.Debug("OptiScalerInjector: auto-inject skipped (disabled in settings).");
                return;
            }

            if (args?.Game != null)
                ScheduleAutoInject(args.Game, "game installed");
        }

        /// <summary>
        /// Retries resolving the install folder then runs <see cref="TryAutoInject"/>.
        /// </summary>
        private async Task DelayedAutoInjectAsync(Guid gameId, string gameName)
        {
            // Delays (ms): immediate-ish, then give library plugins time to finalize paths
            int[] delaysMs = { 1500, 4000, 8000, 15000 };

            for (int i = 0; i < delaysMs.Length; i++)
            {
                await Task.Delay(delaysMs[i]).ConfigureAwait(false);

                // Playnite's database and Game objects are not safe off the UI thread.
                // Loading the game + ResolveTargetFolder + inject must all run on the dispatcher
                // or Playnite can hard-crash after settings changes / library updates.
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null)
                {
                    logger.Warn("OptiScalerInjector: no WPF dispatcher yet; retrying auto-inject.");
                    continue;
                }

                Game game = null;
                string folder = null;
                try
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            game = PlayniteApi.Database.Games.Get(gameId);
                            if (game != null)
                                folder = ResolveTargetFolder(game);
                        }
                        catch (Exception ex)
                        {
                            logger.Warn($"OptiScalerInjector: could not load/resolve game {gameId}: {ex.Message}");
                        }
                    }).Task.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.Warn($"OptiScalerInjector: dispatcher invoke failed for auto-inject: {ex.Message}");
                    continue;
                }

                if (game == null)
                {
                    logger.Warn($"OptiScalerInjector: game {gameId} not in database yet (attempt {i + 1}).");
                    continue;
                }

                if (folder == null)
                {
                    logger.Info(
                        $"OptiScalerInjector: install folder not ready for '{game.Name}' " +
                        $"(InstallDirectory='{game.InstallDirectory}') attempt {i + 1}/{delaysMs.Length}.");
                    continue;
                }

                var gameRef = game;
                try
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            TryAutoInject(gameRef);
                        }
                        catch (Exception ex)
                        {
                            logger.Error(ex, $"OptiScalerInjector: auto-inject failed for '{gameRef.Name}'.");
                        }
                    }).Task.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.Error(ex, $"OptiScalerInjector: auto-inject dispatcher failed for '{gameName}'.");
                }
                return;
            }

            logger.Warn(
                $"OptiScalerInjector: gave up auto-inject for '{gameName}' — " +
                "install folder never became available. Inject manually from the game menu.");
            try
            {
                Notify(
                    "optiscaler_autoinject_failed_" + gameId,
                    $"OptiScaler Manager: could not auto-inject '{gameName}' (install path not ready). Use Inject OptiScaler from the game menu.",
                    NotificationType.Error,
                    settings.NotifyAutoInjectProblems);
            }
            catch { /* notifications optional */ }
        }

        // Top bar icon button — quick access to a per-game settings window for
        // whatever game is currently selected in the library, instead of having
        // to dig through the right-click menu for each action separately.
        // Note: Playnite lays out top-panel items in extension load order; there is
        // no API to force a position relative to built-in buttons (e.g. Metadata).
        // Users can reorder extensions / top panel items in Playnite settings.
        public override IEnumerable<TopPanelItem> GetTopPanelItems()
        {
            if (settings == null || !settings.ShowTopPanelButton)
                yield break;

            yield return new TopPanelItem
            {
                Icon = BuildTopPanelIcon(),
                Title = "OptiScaler Manager — per-game settings",
                Activated = OpenGameSettings
            };
        }

        /// <summary>
        /// Circular OPTI badge for the top bar (clipped ellipse, ~26px).
        /// </summary>
        private static FrameworkElement BuildTopPanelIcon()
        {
            const double size = 26;

            var bmp = LoadOptiIconBitmap();
            if (bmp != null)
            {
                // Ellipse + ImageBrush = guaranteed circle even if source is square
                var ellipse = new System.Windows.Shapes.Ellipse
                {
                    Width = size,
                    Height = size,
                    SnapsToDevicePixels = true,
                    UseLayoutRounding = true
                };
                ellipse.Fill = new ImageBrush(bmp)
                {
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center
                };
                return ellipse;
            }

            // Drawn circular fallback
            var badge = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2.0),
                Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x28, 0x2C)),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                ClipToBounds = true
            };
            badge.Child = new TextBlock
            {
                Text = "OPTI",
                FontSize = 7,
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Segoe UI"),
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 0)
            };
            return badge;
        }

        private static BitmapImage LoadOptiIconBitmap()
        {
            try
            {
                var dir = Path.GetDirectoryName(typeof(OptiScalerInjectorPlugin).Assembly.Location) ?? "";
                foreach (var rel in new[]
                {
                    Path.Combine("Resources", "optiscaler_icon.png"),
                    Path.Combine("Resources", "optiscaler_icon_circle.png"),
                    "optiscaler_icon.png",
                    "icon.png",
                })
                {
                    var path = Path.Combine(dir, rel);
                    if (!File.Exists(path)) continue;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { }

            try
            {
                var b64 =
                "iVBORw0KGgoAAAANSUhEUgAAAIAAAACACAYAAADDPmHLAABFl0lEQVR4nO29+bMkN3Ln+XEAEZGZ76h6xauKzWaz2ZeOHmlkOzY/"
                + "rO3+77tmu3OsmUYatVq9fUq8yTrfmUcEAN8fHIiMfJVV9epgsyUtzJLFjBeJQAAO96+fkI/mc/7/9u+3he96AH+Epq/5e3kjo/gT"
                + "bf+WCOB1F/pl+/03QRj/2gng21r0l332v1piGAlg+gbPm1W5wT03ve9l7in3PfPWV+jr2xyXXP+f72hcL7xvywFk8lN9zk/rfc+5"
                + "R95gX+UefYN9vclxPeu+ekHe1Lheek5veN+fsgj4Ltn7m2p/8mIijGzledQyac+7T7Y33Wj1ntGXTvt6k+P6jvvacoVX6OtF97zq"
                + "uP6UOMC/hR1/k/YUIXyXLewbzXityAmFUZ48BUREnqI+2XPfC/rS6309V34x6Yvdvra3VNkL+/jRREg/s6/duan3PeN5k2dO3/Hp"
                + "WyZvqCrX+3pqvib9PGtOp/e9bF/fNQd45io/nzCfvrgPIdfZ1Wv3TNvz+treM53oZ493b/97xvX0E787bvBdEcDOfMjkwt6Jkp1/"
                + "dv+V3UlWbJGm98i13z9zQJP7bEGf/oVI3eGQsU9dfFef95zn1GfJ05deNMRvpYVn7hxewFbGC/rUtef1xe5c7963p6/rTXb+f5dc"
                + "9n+ry1jvfh6bZ88d+5+fC2eZEq6qPkUAlSivz8POtcntMk7Fi+f+eeJh3337+vpjcwB1kwHk8v87u3V6c53gkTVr+Z2OE6gTGe6w"
                + "F5Ly2wRk8jXpbb/ZPiePz54uprBdTIUdcpLy9wbwAr4QV6Q+89n63w22+LOkybfStiBwH6DYBx5eApzo9j4VkacWuO54VcUBTqX8"
                + "VlFVUlnErQzPNtGKLasYMdR75giNKK0IEdggbLSOoRCNyEh4ADLZHVtgCw7FlR2t9gJkHIIR2VyUA+DQQSsQES4QLlE2CrksoxfB"
                + "T0lvBCYTwnp67rXMoTxv7p8H+Ha46XPW8VvlAGXydnh/KoNzgK8TnLUMRsoOFpLCoEoqhDBdxLrTVIRUvqtCQBFRgoCKQ3EMqgya"
                + "J5Omo+wG8Ogou8dxFwIQ1S1xF8Kpsj4ILES5pTAD+tLnGlirEQQ4EF+4SQLNu31O5olr1yZfv1Vu8O0RQOGjUz0nqtIraM7MgQNV"
                + "AkrKtijBCQ2CF5uyvjDTrJlBdcvMR+BXGXIVKbnIYcE7h5cGwZFzIuWIaMJpHrkGGMcRwAl4tmKoiqhcniE4HIJHaFFaxESAGqE4"
                + "lICN34lHJaA+kFwAFM0D5AE04lRxAs4JDsGxK2b2zuS31EYQONVvrl+7zrafurb/d1OhW1i60quiKTND6VDmqkYYtlQ0hQjq4g7A"
                + "GiWhZLHrrshdESGJseVYkH9SJYqg4hEXcHgQj4ogWZCcMGYOZndQHEIQaETwZcgRGBRj+2KLH7Ad0wKeTJLMUjMbTWSUCDg83gnO"
                + "OZJryK6xdwdUEyTBkfBi7ylOyKojRH3G3JftdOO5v/E6fiscQGyT2g6qD1dwqvhsQiEoNEBTwJYqiGa82tKrbEXGAAwoiuILcfiJ"
                + "0WgEXSIMBNaFXfc5m3iom0gC4j1ejBWrJlQzWRMZR5LKAyCJJzuHFgKqrN+VJ/aauSCx1gGvgGaiahmnIOKQnABHAlIhtYzgshFp"
                + "wnagp4LJXQ70xxAHz/cG7vNkvfiaurJ4WaFXhbxdbF9u77B7BoSsRjGVSyQSEWGpwhUG5gbcyPtdkaom5xmnJuPonSMVDLHJ0WSz"
                + "COARH6BwDEck54EcbeFyWTwnAmILr65BCGTnyBTcgQHPjWacDjRFjDnNJDIDStRkLD+CuoiKjb3uw1Q285AFJ8Z9WqAT0yzqnCpb"
                + "kFqu7XCC567ZDdfxTXMABZObCWGjmcHYAFJecgEEMTaesu3uyITay84cRFiLZyWewTWFTWayTuQ3DhVHNiRZFsj2UBZHdAb5BAXN"
                + "5Gyjc+KMEFyDC4LmSM66o3E4sf69uPI+hlNEnOEOB6IerxByxjktRGNjAgeaIZlgqISnAlqINKtD1JGkTl1GyaMq63iKC9Qb3xgn"
                + "2BLAi3b5vvsm16TQeMbRq2OjQp8hqy2AU9uJrQhzgaSwFFiq0KNmWKmSsAC1iCf6BpXWcEQeyDkykEk4nAvggk1dzuQc0ZwR53G+"
                + "I4TOdlIaiMOamDbElHHO4UNHCHNcG1AyadgQ4xpNcXxNUUULsMwjZTicb/GhxYm906AZUY9zDhdanPhiiBjQuDJuIA4pIkbF2xxr"
                + "IWAcvSpJExHoyLQuE8p8jNbGXWOaPHd9RG60jm+KA2iVtAnYqLBSR1Rw6vDYLo9IYcc6qkyXKBtMRuYyQUJGNNniSUB8h8ehOaCp"
                + "J+tAQnAScK4t92UUIecBJx4XZnTzW4TQoZqI/SWb9QWxXwHgw4ymPSK0cxQl+itYC4l1eSVBivqoKKqZOmXBQ+MbvA9kIOaE5oj3"
                + "AR9a1DWFiNfkNJC1Kp7GmVQ8IoZjbJ97U2fV7Bcq4DTjn7/P3wgneG0CMFFlxJiKmtcjRDXQ48QX8wkMIiwxdW0AlsAGZVMYdZaA"
                + "SIPThOTe9IACCsU1qPOo8+Tk0Zww5UuQKeJ3Dc4FfJjTtIfMFrdp2jmaBjarU/r1OSkNhf13ONeQNaGq+BRBjHVrNnujZt2qM0UL"
                + "EXG4stigSE6kuDFOkTOuWBlUPNk1ZKdF8dwar0ejmFQ274pdQxjw9GLaii8i7Bkr/dpE8LogUCtiTQi92u5Panq1UbmpUIJxgEuU"
                + "pZp20Es2i1l5DycBcZ1NkzjQhOYMOdoCuwDOelMGw4QKooK4AK7BC6azi0dUaJoFB8d3aZoZcVgxrE8Z+hUxRXKOpBSJsSfnRGgz"
                + "4htyjOTcmziQNI5HxHR87wLOecR5fOjIuYiJ2JNTsu9FDGQXyL6ogGrMXIp4cVX2Sy59G3ZIBWQqAy2RljRaEDMTUbANl7sZMHzD"
                + "IFC3nSpJhT4LQ6HyamEzK5sRQMZA39YUa38xla5o5OJt8UUgD6hmM6AkV8btcM4XP8HETOPK08QhmtC4Jq8vyP0tHEI7u0U3PyHN"
                + "jxn6K/rNJUO/ZOhXtpgY+ncxMLCGWOV+0TzEFSI1WV93sDghhIDTGdkbZ8qaSaqm3eBQF1B1xRKYDOgWsTKasYQyS46kkNX2vbdp"
                + "wu3M2961eCVOEG4E+J4TaJjLi0aFAUcyRowv4C9PXsDVycQAiqriREcWaEDQyAcpBhzdoDkhukI0Ia5BnAcfinigyCEzt6omNPYw"
                + "rBn6JZvgWXeH+DCjnR/jwrwYmsxi6HwgxAHnG3COHkgpkpNHJGBKvo1XtACrQnyoGpfzgcYFxDmyJuKwoR/WxKEvtgsKUTtQR86x"
                + "cANGEzdZQAxnJDWtxaEksT+5fWv0ssB9j7/nVTnA+JSEZ8CZPl9oOKA0xXBTtMBiE7bFd+LHbkSkmEdsUVKVuBKKRSkaJ0jJDCs+"
                + "45sOcS1S5DUomiIZk+USNxDXRIX1uRB8iwos8vdoZsemIbQZJ4GQNgyxBxw5Z+KwocrqrQHJTa5ByhmXFO+F4APOdXjnwQk5DYi4"
                + "wrnKmDUV54vZIM3IZUYoyGyNGZUzaFFrzbrYF0F73WexZ01emguElzMqCCqi5ijJZBzRdWxoTeXLPYFIixLECKI6c/LIsL2BNpGi"
                + "PpqWbcTAKCoqW6zvpJrRDCLJVDRnVnRVRdNgH42jumQsW0nDktX5l4assV3dLW7TdMdoGIjDErgiNRE/rAtRKTknckrFXlDAWy6L"
                + "pIpPGfD47pC26RBRhmFNiubBEBfwvqEYH+x9CgfxzhuL11QlKFRFWszMpWKAclNEAQKd0+In0YKd2PH+UXfUM9ZR93CMm3GAHf2z"
                + "ss+M4kmuo3eHDDnjYsLnoaybK3q9ydKkWrCsKxygWOQkFfNv9bUB5DIxBYCx1WlFBFdAGKpoSuTck2OPlp0m4nGhNWKKPcP6DADn"
                + "O1wzJzQzXDjCBY+khLIyTKGgOZOzcZJRl9ZKgMXZpBBjKi7fgAszsg7ElOgHA4JQDE0uFxuGma8cAi4gZJIKej2yZNwIjiyeXo2G"
                + "vMs0Ty3Y3g3/UpzgFUXAlkGqC6jrzGAiDZlNcdfa3o5agiR0hKsm46CaxfBajbvVfWhgSbUaXwvkEjHk7U3VS3FDimtyXBtOKPdW"
                + "MEUZZUyRvL5ALr7BNQucbw1gNS0xZYaYiHEgxrX1l42N+zBHXEBTJMW+7CAbS0qJvl8TNkvM9J1JaSh2g+ks7dr0pFhBEYequaw1"
                + "R9AEGkFNzTTM4InFwhLrpnhjNkBr+0Hg/mvGqAqCzSqoVG5gKo2KY8CTyIhu3amZCtIM9IHp8BlfLGGmyvmiC4hGk486ja0p7LNp"
                + "aWYLvDRs0lAWZ8C5QiDj2NO4ACrmkdusL+DsSxBHSj2+OyJlpd+s6Ddrhn5V9Pls4LA5QnxD6lfknBDNozqYc6Rfn4P2pL4zP4Ni"
                + "C4gUcFxYtZrow1XNoRCCVrWPIg5i0RA85j1xI/7Ikz4pKrY9b6+qV3bCNda/R8y/shpo4M5UNNEVqJCzjlEzbrJoUvX1SgCy3c0Z"
                + "R1aP5kjShEtFUdRiiGHLgh2eEDpm81sEb+6kYXNBikZEbnTiOHJVLYOplqqZlCKb1WPQxNBf0cxuI2FOUjMFp1QID4dzDT7M8KEz"
                + "UZJ6YhkRmgwj5ISmJalv8E0xLfsKcAVVIavNhhQQV3ewUDiBM4eWxTLEkRuIqAHhul51zse5fTPtZiBQVRll4vblVDM5rjEm5chZ"
                + "i1HGjcEOFOaemXIL88ypNKgLZHVo7ElxSU4Jzf02dGoCApGADx3d/BZdd4hzjjgsyTkSUwFf4lHfkqWEWhR1khzJaYMOK/Kwpt+c"
                + "0cxOaOd3kGZedHJFJOBcNhWwaAA+dIR2AaLEaOZdzQNoJiY18JsjKHg6U18zWASkUC1WWjZlDY4zxUDAeUiuWBITohG0L7NWNJAS"
                + "+5DJxRCkBZ7I/jWDMe/gdQ1BexRLo2fVEulinm2EUGScDduLBVMYWHRjR855nA843yG+RWnIcWDohUgmpxL2qRgnKGJHxOF9S9Ms"
                + "6ObHCNBvLklxA6sLYs4gDbiuOIns+XWaRCOknhTXxLg0uZ4jYXZsWKaYgkUs5MPoPhc8MENJ5nCSvoBgwyk5GcdJyZeFaYoHp4Sf"
                + "SokPmMyflMlwBbSKN5U252iesjwUO0MACUVk5kISzzQN71u75976iiKg6MZSwqE0E0RxDqrbE9UxKsd2lSsLIgbivCF1H2Y436E5"
                + "08SWYd0Q+yUpDWZarei+eOFcsL7EeUIzo+0O6dpDGAZ8HAxhuwZ1zQg6ycmMSIVTqXhUIyn19JszYu7BNcXy7kCaIjaUlOIYI+B9"
                + "hzapALaBFGMx8drOjWkgq+K0twCY4rEU523DFbUX6v9vpzOLQ1wLYW4qs2aLlZSCH6iqNBUuv9rSXWthh/WPA5qw/sm1rZJmXq3s"
                + "JhYlceAN1CjOAAueMYBPSlSdKxa2YvI1x4rDhYBvHN57UjNniGviZkV0S1yKiEBoZzgXyLEn9mtyijhxtL7FhdY2jtSYHYsdUE1o"
                + "3kAqHn0JuMaX+GJlKEBSEdS1iJ/jg3noyGaP1xFcenyYG3EXDEBOo/aSckbVjFZOUxFZc5x0BdlLYelb24BoRrJxAucCwpxBKYGy"
                + "cZwnxcztCQsgGd0A13X9p9dRuS4KdgjgFZoWIhiQMQSqTJnZ6X1rgy3qEwguBMS35mLNGZKQcyClCGmDlmgdhyBhhvgG7zpCMyOn"
                + "HgF8M0MQYr80S1k28ObVfOciSiaTtCcnYcglVk+T7Rzx5kxyDqcVzA2knIxYsuK07HZnC24++0LAxVkjvsU3C9OGkjmtDBfpCIzJ"
                + "AyKDzZZLQGtm7Mo9zThQtB4TM2Z6tiDylDPCelS4la1/YJQfb6A9DwTqSFXKNpy5/CcqDCr0tSPN+BTxvsU3M5IL9Jslw3BFjgOk"
                + "ACGiIqM+K86VyB0PzuN8M7ppfWhw3QFNOyu2cy3y3AggxTUpZXRY4+OGVgcCkayQ0mAahWZzSztvNgpnaudoV1ebAnvP4tHLA8Q1"
                + "eMXR4iSYuislpL3MlQszc2JFZ44n3RqybNFMnidNID1O5xDmxual6IO5eEuKJbB6Gx2KDyVesTjEkpEjuc5fBYFyLXRsP5gv0vBV"
                + "LYHXmmnyFCOPTaixvozkSBMCTXuAAKm/IPcrcnGH2g6wfkaTL2YCrcDQt3N8u8CFmQHGpimTVJFvMv0/GajzeUDygMvDaKfQnAia"
                + "URyBhuy92R1GmwSVCm0yNBvL10RKm3EZcbkA2W1cgExcwSImDqvnUmsgC2LRUDkiEkF0EuBhjicKtjCzrhsNQGZGbsk54jSS1Qg7"
                + "l/C0N9mebwgav9f/6Lhk1eJlIdOKS2bIkFQouJ2h4ohxZfJy6M0cWlCvdWceNXt0Log6oqk31h7mhHaOC2ZoEecQb6HUqIWDkKQs"
                + "aSapsfLINozKkQk6GLJGidLYLirvktHCDGxXqmbzc1STtqayMNu50ZLggUjhWoKkgZw35JjLrjQ12IxcCYoYM4dWB74FV7QNKT6A"
                + "Sox4A7x5wCXDU4qW+9hNtihNb7SON8cANxYyTqT4/jOiAxo3aNwgqjTdAZ2+jSL0V6fkfoUC3pWXLQh6K9Jyifsb0KEn+Q059oR2"
                + "gWs6XGiMhbpQ1CcL6MQ5czpliyXM4kYwiGacxsINAKdE8cVCSZlc2GbxSFE9C/slmd2i+gUAUiJrREYtx7gXJFQGqgUyF6KqQamS"
                + "+sIFCwgsYFjFOFPlcrZWbvR5uEJ0SmaMm3x5RrBXJXypKmHPema1ctmmjsTNJW5zhT+cMzt4GxFPHnr6fllCpmp65mgWs9/W+CLV"
                + "EqZlrllUkTTgQouW6BjxwSajyMDqQoW6Q3bfw2GOKhTL2imxecZS6+KD8Y5YLHNVFVMLOKkGHcWSTGqg57hzZcQpE4FRuEbpvbqJ"
                + "iQUc+mINHJ0lxjtEivpsRKC5RBRlwOnTC7adyheu4/S+fSBQn7pWKbNqdBSbXjHRmmw2lKwKsb9CV2fMZrdpFscwh2F2RlyfG4fI"
                + "GZVU0GUloarzBptwiolUsxl6ckSiuXzJCW0KmIrRws7VDK4iJhqqIVnL5AsWaCmYrp7EwstwAUYXtYJKAb3FX68mJka/bTYdaNTF"
                + "i4tXXEC8szko+QpbTmDWPhOZxe2lavhgNOzKOMeOUDQFV0LhPDmLiRKTKdSVqM95AQis37ek8jogcKdpdfmUsCkVYoykzQq3WeNn"
                + "mRBmdIsT0rCkvzol5YFMNpduDQ5Rk9glUG6cEGPFZszBlWXVTI49ThwuJ0jJWKkLhNFUUrqtO5xkwZo54x14HLHgEZVm1ATqoyUL"
                + "So3jg51tVsabNRtGqHPqLUilgkTGkC9z7ZqctphGhwWTOqoLe8sFsmwDZBjHX1veHcdrthEE7jEgTABFYWPlzq37umbQ5mLrKSZR"
                + "PJrAbVb41SVNN6OZHzPLA5qVfPXYQJYrO2ZiHat9q9hmq3BNiijIKTL0mTxsCFIygrNaMoZryTrgNI67fzpvVUMQMiKGRdQHVCyB"
                + "06xzRZg5Z7+pe2waH4AbR1UXVFyx84sgPuC0WCJzKt7QmtIuxTVUM4arHrWNOjIrqo4iyOwLNa6yalFVbjIB6S9Yx8l81PveQF6A"
                + "FkNInaAA0qESGPo1cvUY1WPa2RHd4g556In9ktyn0fkxDke3Ro+t/KwvJwUOKDmaVa+QWtn9po6lysKnr1kIK1HDrkseoPN4H0rQ"
                + "ZpH32XaYgMla1WIR3BphbSx15n1R6YrFTnL5/wZxJpq85hJgWnMLXAU9qNS/bZVTwxmp4CCLnM44i7aU6+UnXq+NGEBG22IVFdcY"
                + "TTEEVSov5jGTPaOaEkBaXDNHfAc5kdaXJOehXRCaOd3BCWlYIcIo2ylmUJPXZb+L23rLDOWxZX/TajwlUUyr18yjYoDQbSMMSeKI"
                + "OAZxDC6QfIvzjWX4+GAaRDKukasTp7hyc1FxbfLLGpXdLMW87bz5KLI4G6+3PoJ4XDbcMtr4hdGbqmIizpUYgTHdvcxp0hpY6wqG"
                + "wOZBK2bars9kHcc+putYi0/YbTfBADsg8Kk/1m6pkThZAupa+yAWqDmU8KjQ0c6OEN8S5reIaSDGSE7rMmhXJn9qbZAdvXa6qy1A"
                + "AiKK02Era2HMRHYFoGZgUMcGR48nqmGVoAWCVTOvC6PcH20DUNixyaTKCWwBXAlHL5wpm78uZdvVrghHryXTR5MZ0Ip3T0XMGqjm"
                + "ePIl71DLXpSiMoqU0HK0AMySUXlTfXCfjaC0NyMCwNQh16KuIyZIuScOGzRF/DCwSZlusbZULG3IMiNmR68DohmX44iYK3ATHN43"
                + "BF/duractlsTMUec9iUYfddRan49CxK1yGWP2ffsCklJEVJytC14743reNAkpBxJMZFSQlNVwcwLCKZ5VC1CvKcWmsjkrcqmMGgm"
                + "5kijG8zZrUQakMakRzYxqNmW1QJFBO8glLiKJI7oGixD2TIjt3P/eoBwCgInW20XUJhDbwoCC/jTyogFXAO+Q11LTiWwwRVLmUBO"
                + "S2IvOO8IYUY7OySlFawSmtZbc7U4NFs0cfXHq5adXR4oTk32O7FIX6XE7FPYYpmUbNUHkgQUM6iMuNxZP46S/uV0ROPeV35SqpU4"
                + "h6qHLDUwuMQJCOLAucoFjQOoVA5SxqIeyY3VQKpAUywgNkg2x5MIUYyziSqNmFjLGhhcw6rUKzDLpRtV86pq7mXW1wH+RNWvMOk1"
                + "OEBF/qZKZXXECOqVEAKLRcds0TGbWci05gQu0M0OabojVG8x9IcM6zvE4RLU4vpEAikr63XPcrlhteoZ+gFECcHTzmYcLWbMu46m"
                + "bfBOkWweOJOvVWdQKEGXUcIYUydSyrMUvBK1Zd3DarWm700czWYdRwdzurYheAvySCmRk+1+0WggVExdH1O8qjm7popVYhMhaC7W"
                + "UiX1A8Pyirxc0TnhaHHA/OgIupY+K8MQiZuezWrDetOzTgNZIEugkTcdElbalJFcrxK220oSlxbrX5GfKUFMmRCE41tHvPvuHd55"
                + "5w7Ht44s4mmwsOkQZjTtAgmNebmGJcPmAs09IRgYjClzfn7Fg/uP+PLLb3j04DFR15AaDpsj3rv7Lu/fvcvt28c0jUezGYuGYcDS"
                + "uW2cJmdrjIIZlRyK95ZeBi2bAe4/POezz7/i/sMLVJXjoxnvvXfCvffe5fjoEIC+3xBjslC3gsRd4UbGvUy0aErmXk5pDOCsqWdO"
                + "BJczw8U5p59+wuWXXzD3ge997z3uffwxs5PbrJJyfrnk4cPH3P/qax7d/4Z0sURlAzqnCUZM9R0n2H13HUcT93Ydd7hD4SCvzAFU"
                + "in+l9CYobes4Pp7zvfff4cMffMD777/H8a1jQnBozgzDQE3Hco1l5moJ0NTc40siXEyJs9MLjo+/xjlPionHZ2tSNi5xcvsW3//w"
                + "+9x97x26rgEycRisf1eNKqN1gtGoohkEvK+5+p7VKnJ49A3DZsV6dcFqs6ZthDu3D/n4ow+4d+9dRGC5XNIPiaZpSlxApmb2bMPX"
                + "S8JMiTWouX9WmcSPhqvVg2/4/Oqcb+5/w8x77r51h5/++EfcvnuXdUw8eHLGJ92X9Ks1F48eIGmDR2gk0BAmavJ20V9WMZSiXt+Y"
                + "AKrSRUGi2Xl6tVh4j3LUznn3nSO+98E9fvDRh9z74H1OTk7oZp0VTnBCTjXUG0vc8GaBy+nAAi01GpJWZT5b0M06Zt2Mrmv57e8j"
                + "Dx8+JMYNzgmLxYLDwwO6rgXRoqopTdsSQgPiSo7dZOyylb+mvTo2fY/zmGEpKA8ePCB4h3dwdDjn3XfvIALn5w3DEGkae59cEkhS"
                + "joXl20O8ULgESFXXfAmLE8GngcthzePZ3MzC4vBty+LwkFvHx8yHgdQPnM47FsHjZSStEhbnycmNBrMXQsDp7p9wdinu6JEAngse"
                + "9pCDkxLYmMysu5gdcu/uCR9/dJfvff9dDm8d4r3QbzYoELwvDhUDdqQMrrcIHVWr/NH3xDyYWHHCycktZl2H88L5xRNOT08Zhg3r"
                + "1YrNesV6tR4NSTmXuGMVcjZQVWUxQglHs0gcVUgpWy6BKsdHB3z4/Xs0ARqvnJ2e06/XrNfLERf0/dpETDbTbdJMSpmcs5W5yyDO"
                + "0uFDcARv+1KzWSqdRLwoOfVshoF1TqzUaiFe9JHz9Zr5ckkaBtJqid+saIaekI1oIy34GXiP0w0ul804bs+t8jxdw+vrWBdfvAPn"
                + "RgK4EQepNzmUuWYkJwYSDjhuGo4PZswPOpxX1qtLYoJNNENHCJ4wIYBp4qU4q+UXh4FUCSA4Zt2Mpm1YHMxZLBY0TUPOidVyyfnZ"
                + "GfOuo+0aqyM4DMQSIyglNn8s7iBFW3CWkpaSyfCmaei6luAdbROMqywWLC+vGPo1T5484v43M5x3XF0uGeKAd6byZVXLgyicxPa7"
                + "5SQaB3FFFGSLeRTwYmD1/PSUJ8s1V9nqAZ2vVjx6coa0LToMbJ6cEi/OCesVXYp4PIN0rP2MQYQ5nhmGctKedRoJoOr9dec7y8UQ"
                + "7xHvFHFy3RK4s9A7wBBG23rIyiJHbmXzfXs8d2Zzbi0OaWdzMtCvlqw2PZergfV6Y2ohthvqoyxyWkYHkGrGOei6ltl8jhPHfB4I"
                + "ITCbd8xmM+JgaD/V0isipKQsVytOz05ZLq8Yht5yFMZdbyZbEU9NKA1N4OjwgJOTE46ODmmahhBaum6GD571+oqvv/qcFJf44Nls"
                + "zHAllLD24OnaGe1sRtvMCCFASvSbJefrDZtNT99HRBQfHE4yIubmvnpyyv2zc65i4rAzC+igmU0yzhhVCZpYkDhEmaOc4lkTSJT6"
                + "gsVMNRqGn7WOxVLrREwUhVDmhF0RcJOWC1k0ZOaaOdBEABbe8/bxMR/cu8e7H/2QdjZjvVzy4MEjHp1e8M39+5xenBGHiKijCY2F"
                + "iWdTr6ozKATh6OiQu3ff5d333uPu3bvM53O6ruXLL7/g6OiA1WrNweGCO2/d4d77dzk4OGTT93z99Vc8fPSQ+998zZPTJ8Qh0zQd"
                + "IZhVMmcz7VpYuuf4+Ih513J4eMD7799jvpjz1lt3iGngwaP7PLj/gNXqjEePvsaHhpQhRcvr9z5wfHzMu+/d5c5bd3jn7XdYLObE"
                + "GPn662948OAhn332JZv1EhElNDUI1IphbZZXnD95QhoGbt26za233+bd99/n5L33yMPAZj6n2axZP3zIncZzSuaUgWXOlkX1MotG"
                + "oX9XglYKd8zZgnP3ewOnFMQWRJnmYaylAeZYydc7QfjhWyf8xZ//OT/63/83XNexXi751S9/xfn5Bb+/OOPzzz/jct0j2jDvDmlD"
                + "i+bI0FsyJmTatuGDD97nJz/5Cf/hP/ycP/uzn9E0gdMnZzx8+JDf/e73OOe4e/dd/uwvfsZf/sVfcnx8zGaz4Xe//T3r1ZL7X39F"
                + "vxkY+ljSuxxkIcVc0r2F2cxzcLDg/e+9z89//mf87Gc/ZbGY0/c9KfX8v7/6Rx48uI/IgA+eEGZkAnnYoDrQtS3f+/6HfP/DH/DD"
                + "jz7iL/78zzk5uUXOmb/7u//J7//wKZ9+9jnrq0cgShsaK0OngBNSHBhWl3QxMrt1mw9/+lP++j//Z9753vvEYeDJF1/wYD4jn59z"
                + "+cVnPH74mDNdMaQNSVt88SdULyN1XaZrNvUAOgfj4jtSTpYGl9Orq4G1siXYSx3fOubjH/6A//g3/xFCIMbIsFzxh1/+Ere8ZPXw"
                + "ARerNdAR2562nRNTZL1ZEvMGJdK2LbdPTjg4POJnP/spf/M3fw3A5cUVf/u3/4ODgwUxDrzz7jv86Ec/4i9//hfcOTmh73uODg/J"
                + "2fIH3nr7bYYhsVgc0nULNAvDEEkpgcB8PuODD97nr//6L/lP/+k/8pOf/Miec3nB3/3d/6AfNpydPQYSzntCsyBmT+6vgIF51/Hu"
                + "3XscHh7x4Ycf8ld/9XPu3LkNwNn5Bd3sv3B2fs7y/AEATZiRUnFvu1L7SDdAoD26xfsf/ZA//+u/5p17d0k589Xt2/h+4PSTT5nP"
                + "5xyReJsVbbpirVrilZ6P/2t6uziHhFok04BxihZQm1+FABSzRJXcVa6wUOWzEHCLBQTrMoTA8azjMEWO1kuOV1dY1P5A2yuu70sJ"
                + "2BVWa3ug7weWqzUgHB4ejs88PDpgNp8RmkDTNCwWC46Pjjg6PKRtG9q24cc//pi2bfjoow85PTslJaVpWkJoQS2dO2ezA4QQuHPn"
                + "hB/84Pt88MG98Tmnp2c8ePCAJ6enVC9jVm+m6FyL1lLAptB1Mw4PD7l163js4/jWMbNZtzNnKWlJEi2Yp5yaMBCQdsbs8Ijjk9uA"
                + "xSgc3LpFd3wLtzhEm44AvAWc5BVLdXxD4sKUTAIwiaiYUgAqVjvJN1ZWJ+VMjEPZ/UXs1vuvA77ptcr+68djJdID8Ah4ovBlzpyn"
                + "a5h06DnQzDve8WHbcNFvSnz7QHQD59m8X5e1or5rCMEjqgzDMHYTo1nXxtx7hRgjm/Wag4MFAAeHB/z4xz/i4x/9kFrTrxaQmr5T"
                + "9WV472nbdrz6+edf8H//X/+dX/zin3j86LRcbVjMjwltRxgGVpcrIBbAGHDeCGOz2bBY2CnsOWdCCMxnM5bnAjQ03YJtMKcnDckq"
                + "kUnDgKNPmb4f6GYzm7Yh0iflSh2nBC7xtCROSMwlckbmjFJr+Nra1corBrAVcQ4fzN4yxGTgOW8DeF6KA1QCcFit3xYDhpcpcQls"
                + "aqpz2W0OODo44J3bt7g8PmRxriQyXjyp8SzU00SlU2HjAt3igHfu3OJgMSOlyDAMlgcolNxCIaZM30c26w3r9Zq+700vz5mhj9vg"
                + "lzJQmw8diVjKIq3Smk3/hKvLKx49eswvfvEr/ut/+W/80y9/w3o1MJvdQjUwmx/SdB1NHCypdFjZhAIpDvS9jaNpGkDZbHpAaZtS"
                + "xJKW0HQlFhAQx6ADMVlwSp8Sq03PcrViPjcCWG96LvvI4whf5cBXtBwx0IgvhTafXpdnNcvU9sX4lUcTtXfmyt5vCLp2TSbfc1Ep"
                + "ZgqH2GcdEy7nnfs1Z2aHh7z1wQe89/HHLNdrZo8eQY603QzXzliqcGez4TQleu85eOsOP/nxD7n3/ns0TVs0GB1dtTFCP2T6GEnF"
                + "rKuqxJh4+PgJX3z2JV9/fZ+Ls0s0K92sxXsDPZosZLx68FLKrDdrTp+c8sUXX/Kb3/ye3/32Dzx69AQvDe3iNikrIt6KSQWrGDIM"
                + "mZwDMarZLaJZAmsRqBRjkbHbQyoo72HfSoZxsRJGVYaciTGNADumxDorpxm+yp5PaDkEouuYSUMvESHiFJDqPt81BD2LKK5ff2k1"
                + "sHKAuXMcAcfAVU7k5ZKriwuu1msOZzNa7zm5e4/v//znRHEcvPceF0+e4HKim81omoakymXfcxETMQQWJ3f48OOP+clf/Iy33rpD"
                + "29pOW63WXF4uubxY0m8GRDzz+ZyDgwVt27Be95w9OeeX//Qr/vv/87d8+ulnaMrcmh/Rti2bIRKTEY04KcmfMMSBy4tz7n/zkG++"
                + "uc/F+RXiPIcHB4SmgRy3xi8XLJM5KL7tLOehm9O2LW1rogugbRtzIVcrJDXIulhAKQmrhSsF5+najvlsbrYEIDQthJYhBC6d8AS4"
                + "QAjScksaBkquZOFpz1ULi8m6Wle994aFKOKq3ncjDFCo2IswF+HYeY5z4iFw+fgxn3/yCZ9/+ik/+slPaEQ4uXePMJ9x/O67/Oh/"
                + "+RuG1RowGem9mYCHlBiykp0jzGYc3z7h5O23ODk5Gcfz5Vff8NlnX/HwwSPECV3XcevWMUdHR+a/d0Lsex7cv88//eqX/OpXv0Q1"
                + "83a4Q9fOuRx6NiUki2KrF8mknOg3a5ZXJkpAaFpHzBGiWDqbCDklnBeQgG8WdItbHN9+j+OTtzk4PNrBEtWNvA3xLJVKSu6hCOaP"
                + "wNG4wEE749bhIbduHY19tF1LN+vouobGKzCQiQwIsRSPrcGq1x1B0zOQtqh/sHR8cYSmIQ6DEeiUAG7SphigFeHAOY5zYg5cPnjA"
                + "b3/5S965d4+26/j4Bz9AnHB85w6LoyOc91sikwl5jUIbC/8WO+4F7Pv9Bw/52//xC37zm9/z+PEpJye3Cb6xEmylj74f6Dc9q6sV"
                + "Z0+e8OTRN0CmIdK2C06HnmUVUVLhWDFAaUbEmxOpsbi+mAfixuJzvLfiFjlb4QqRQNMsmM2Pmc2PcN4KTdXmnB9xi06WxtzBroSe"
                + "OSIdM98x9w1NuX+c55iY5cwxiRMZOGYw7KSmRWzdvNvpvM4FRhdwzqTB8hbFeeMyqsQY0fQadgCync514hx3gC+fPOHXf//3ZiMf"
                + "Bvq/+ivu3LnD4vAAHxpCNxvLxojqeBLIttCUyeUhRmI/cHF5xYMHj/jNb/+Z/+P//C/85te/ZRg2eN+w2UQePT7l6/uPCcFzfn7F"
                + "/ccXXFxtoIeZGrG11NjAmpevxU9uwVXVtum90ARHCBabF0uIFqV6WYoCksxRo5409PSbnuXVmrOzKx4/Picn8w+cnl2x2gzkiTQ2"
                + "+483l64LqFecUw58C0Pi7MkZn3/xJe1ijqTE5f376OMHLC7OuDVsTMyWnR91t6Des9r495zJ0baubwz4eW8uZRH3goMjr10TsMiU"
                + "rFbRQ5U7zvEO8GC55PNf/5onjx6xPjvj4tNP+eGHH3L75IS2bZEie3wJ3eqBK7H08lRAlIgnZmXoI4+enPHP//Ipv/jHX/P3f/+P"
                + "fPnZF0DAhZYHD0/5h1/8msvlhlnbcbVc88k/f8rlg1NONPBROEHSwHwxJzYzJGZahTj67yNJo7mfy3TmHIl9CQkXC3ezZNVMLBwr"
                + "DRtShvVlw6P7X/PJv3zCraMFQ9/zzttvEbPyq3/6HQ8ePiFlBQKUYJAgDY0EOhfwKHMvzHzD6vKK3/72t8z/2wFHb53g+oH84CFX"
                + "f/gD6YvPOLy84kQcqLmTaw3iqWq+b812CkimXIxQqRxWZRnT6l4nIKTIj7kIJ6oc5MywWvHlZ59BSsTHj/nqe9/j5OiIufcEDK0P"
                + "CisnXAAXImyAmEsNUV/KtCQ4u7ji8y++5vd/+IyvvroPucc3B0R1fPLZV/Bf/5bf/f4TZm1D6geWjx6z+vRz3h8G7i7m5BQYZoFL"
                + "bwEgnWLn+QkkDUQVK2JRizvHXMCRbJOTDPiQopW9k9wjWRnW5zz45nN+/SthefWYf/7n33D75DYpwSeffj6C0MbPCb6lkYZGGjpp"
                + "mDlPi5ItZIGz0yf84h/+J1+fP+Dozm3cMDA7v6C7/w3rTz/n4PKC90WY4VmSGdJgGtBLLRaFE1gksXiLjxTnkB8uFsCYTzneD1uq"
                + "8hizvBBj1h/lzP8aE3+lmYXA5wq/iJF/Au5jyPbd4yPeOjzkqGm55YQ5Sp8zp8A3CE8ELikHJBQc4CWQ1Spr90Pi6mrNxeWGFCPS"
                + "NLSzA9rZjK4JdG2gawKtg1mO3Oo33F2veH9YcVhA30MH91V4pMI5cIXSo3aWIBajn8rzc3Ud6776O1I4gkX6ivOErmU275gvZnSz"
                + "lq5rSepYXg1srlbE1Qai4l2Ldw3eBVoccwetGgcdiPQhErtEnjmabgY5czxE3tmsePtqyXy9Jkc4k5aHfsYTp1xKTyy1WXwNXb+2"
                + "ZteBoVbwVjyZzlTrsRDdS0UVCebBDQqd2gmaJyHwNsJaYZUiF6enxNNTLoAzTB5fAV8DXwKn8LT5ErOcVQMnNIRmxuzgAB9axDmG"
                + "zZqr8w15s8aOphg4IfERykcI92aOt4OdSxD7xEWCllpmSUruL2MNgSy7E1gthdPJrH+sKelZI6vlmourYc+0tRyGA466A2bNHI+B"
                + "VTt2Tmk106Kos5NGVqslj548Yan92EMH3AV+CPxAhNu+oZOEaE/MysZlBqnI6QaLV0PWs+UyWn6lCm6CAV7UDANYfJLFBhgK7VQ5"
                + "FuE2cIQd35qwZezKvxE4Bx4CD4AnzxzwlAAExIP3pTB0xuWEi4NVA8c+gZ4Z2YgQeDcH3lXPmSpPNPNQKwFM6hZOwqxqLFdNQBpf"
                + "sA7nqenV4mNP7HuLBmWmjhmBuQTboWp5gEFhhhLEspd9qRiedHcVNpiJfQEc4ZhjntdbOnAlcIFxz8zuUXMvXMAi0jSbV0b0GRjg"
                + "mZ3p1pzqgE7goMTaHynMc2amoM5xIMItlBZY4riSwBMcK6BVK7vaYANQHNl1pLAg+YWxKbHTQhIFJMZIkESnma6FSIfTwKF2vJ0j"
                + "bzNw4pRbTjgsFrYFQucsA0ioVbq2lQm2+2fnFSeXyh1FUxmteSI0vqMVwTmPF4cXTyOOhkDnOxrX2IliNStZlRZlVjhBr6V0nfc0"
                + "s0NinuFzpNFka6XKuQj3xebwbZQgmbnUgzV3QeBN1nAMBIFiB3gFS2ClukPgRIQTbCfNymLPMJR56ByzUrJ1LYFzabjEMWAE0Gqi"
                + "0UwQsWqhbmYE4DqTLxpLuZjix1crvdZIJnix0znE0amnzZ5ZFjoirdo4qq+iGd1Bk13/3CZ7rGJlqquLVUrGUgg0vqVxnsYFGnFG"
                + "bNmOq7EkkFIrRDONCDOxjOaI4ZA1EH2DD4GWyFwNlG6ysszKQ820mgkCB07YH6r/Cq2IubDD7Z53P6WeDrY+cxGOMba/BhYIRyIc"
                + "aWaVrH7epXiuxPNQMo8lsSrasStlW7JmBnFWGs1B0kguMfa1QEOuDxcBNVneJovGXQMrVa40sc6J5BTnrWZpq9Ci5YBq28E1U3D0"
                + "zD3zzSuf25py6y/qkTUiVhlVVSwTKmVSIY6Sx0tBjuNTfNkkDWrH4arSa6ZPVnHUsp0TqPlceoQLgUfi6ERITlhRS23raJSrI77J"
                + "Ol5vL60G1mmphz22TriN8L7CqWZ6hftZuVQ4FeWJCI+dsNRtRj3UStp1ZxlSzWN4WAmnrvu1iJlBHHOUhUZTa4A1wkqVtVrZOisa"
                + "XY2tW1NpnnxejHavM1cZ08bq4VXO2cHUtb7RtvJAFTVTM20xgNWRqFUwW5A5VDuGdq12QDZ1cYuvYK3CqXPMiuA1EFvPHnj9NgWB"
                + "LwSTlVp6hQcIXwK3gUMnfF/txLBNtgMhH6vwGM9DAld4IqWQpE0n2wTQbVEESiZs3fFG4ToSXM0IXqjSahpLzQNEkVLNu9YpZswl"
                + "VK0FoSoXK7n4IkzLrdQAytGIWxe91AKyYlEBX4JLy5klRTuws8WpWoVup7KOBzKbHEk6EDTzdmHtjRMeqWeZhUHBaSqcy8TEUuFc"
                + "HY0KTpQ0zpqNfbuxbtzG22/EAeqr1OCDFfAvCrfKuv1ADbG+JfCWExp1XGbHI/GcixsHHEYJvEXedeK3B8LWlzK4Vm0QpawSsVw7"
                + "NOiIw451HYAVUjJsn97900MrdoHe/vkxkvDjwtfFd6WSWHX22CuUAhHbUllsuVjNd45kIsvc43XgEOU2cICjc7a4jxCu8ljxALAk"
                + "mUFhqUqXleAoR82+PLvf125EANX2XBMT1wp/ULjK8HWGnzrlYwcLzN8+iOOJeM7EM4gthieXpKZxf000k7LHi/fNagUF22UiY0EF"
                + "gF6EHsu5f5vEArMzDKqcI2zUdr6fjN1O77agzFrDz3b/hOmNstpNdn4tHrXlApQCLyPAEwdjRW9fuqnHZJTS7zmRsYKPQ7ZK40EM"
                + "N91yykxgjoG8BzguccRcco01EVVZKQRVWrX5E/l2CGCvGLjOATbAmSpfZ+VfgN9n+EsPP3DCFWI733kGjMUGlKA67ppcniRlqrae"
                + "s23SIxlEtqcP1oH1wDnCiQjvoLytmQcKpyqsRQoWqLLeysVYIYktBtgufn3lrazGFXbvQskjKPJ/FFwFRYy6pDdOoZZFbIWhIk4H"
                + "nFrNYM2DAVxN9CUucSmOucBCM7cxDjoXR+uEB3iuxLGpWVSaiJpZFiLeZgi/Us3wHbp55VKx9ejXc4ULtYCFzxAUz+d41uIICF5M"
                + "369sExitcsbsa629ER6W1SjnBJSTtFwppjgInOG5ItCRuEumLb26yZgUxpO1EpRzjJ4HcmTLysfaf456BEwxIY1TrmM5OLNaiiqO"
                + "SMgDQQe8RkQHyNXxlHZOPt+UsS4wI88CuI2yKcKrQ1g6Z2JN7Ri6RGaQsaj9G2k3IoCpSbSqHjMR1CkxwxXC73B8mk1WxrJYi8oi"
                + "J31sJ7AaZ2zSbTInWbfZ4tZrQQQvmSyehOeSwDmZAc+ihEhksZ0xAKcIosKgWwA5IMSy83XK56TgbqkEIAWWbLWQLVyt469VvazG"
                + "YC3/0uQ1IZfaxcXYZWpnqQtUl02EiLBCuFBG+wkoM02coMzILAlcOseSwAbKSexD4aHx+uq8UnvpgBCoBGAnggxiqtgZVowZPC3C"
                + "oTAef56KzNVxB9XvRgDbapuWd6eayc6PRKBaj4m26t9rTO4/ycpKM8eS+ZCIx7HAsVFLXe+pu9+Q89O7f7u8446X+q4VmJZCUKMh"
                + "eUsQDsXnSNCI156QN4TcWz1gTKPQ0eQohejtAQkD04FtcK2q4hRm5V2CgCcQxLHEl6B0sVjAN9T2EcAL1UF7GUOjUcSMnSXf3g53"
                + "3pZnrKfe1DIzW4t7KfM6BoRUqOkR14DYydzkCDmWEzjzeKT7pWa+0cwDzRxp5j3JHKijUU9EWCqsqUfTb/V0lQnxUcq/VPS+k1dn"
                + "7K4Gdkj5rxRLXquRoOBzwuUeV1n+mPhK4S5lvkZdrVQIVHNNt4VQO6Z72YgraGJe4IaXzFpKEVu9iS1j2yb3PsUuXhkDRGRkq4qj"
                + "FWOjXoyia2w6lQC207Lz78hqFUSy6eVeLKRaPOotOFOSASqX7WDmjXrua8NnqhwROZLMTIyVLjFRcIF5HS8xzSGPO3C741Wq6raP"
                + "mRZoqhYU4sqKNljtv1YToRwOUdW9vENIstNXrdpRa6tWcJowYhCELOWa2tz4nOkkjqJpQxoP6ZhUFnzl9iwCuBEXQKoBpejF19Bp"
                + "HWCR7FTOsaWAHVIo/zux1xUkjvPltx5K8cUInEnmMxKNDpZqpZG7xcO2UeURwtfAQ4RlIdBZkfVZPGlS5BmdALw9k5BL7JCq4jXT"
                + "FH+G5DiWo1MZdQR29/PuZE6KzY22jWoo051PIUy14/acbuuovS76r+2VOEBdaF8Gb3LemisDrwvvZEoEFXCVCanBFxOUqVpq/+ah"
                + "VB5r7WQxZyVdQ5HCThzqHOcon+SBTVrR5xVRNyzywAWJM+AM4dJ5enGlakcpIVN2vujT87Ldv1tHUi6xhGO173IiCSiNFIQgjChn"
                + "rP5d+ps+pv49K0QxEdBTOGfhmLnYQ7RwrkQuYaxbXir71/Sl2qsRABS497Q+umVxW8/h9V9XH9lo9JH6S+xXWj45blUz7wjO02CO"
                + "HvP2WZbyBsdD8bQScBo5IXFZCGvuPHPXsJFAwuwXjZHhWOjKTA9ybZTTpkW22yei42k+CVPZmvFdp4Wqdz/X+60w085e2s7V9Pf1"
                + "29ag9XLy/0XteQTwlBgYcQzFujdh+VvjK6O6WA0x1/vQwo5H+XtNZkplqRW0kfGa6cRMwMc5WW2CWKuHK04Tlxr5g2aOshHIQoQP"
                + "vAff8YVruK9AzgzZ9PSZJvM1SDnWHcMz2xihslcnJl0DhsJQVN1Ywss6DNDVZM3xfXU38mmXzRvr32BgNeDsHCK2ZLR1aumEA7y0"
                + "8ifP+vLKHMBMPlXDEfQp2n6a+rd/5RoH2AKzbb3cCf8UsYweB03O5jfPG7rcIymOJ2kOwLlmVqoci3Jb4CNR3nPK+w5+q55PxTGI"
                + "FYwYKMVcdTv6qbJY36KmcY1Qscj6HiGR7LQSbKHN3btngXSLL0YxIWbZsyxpKxS5yzErSW7nrRLT6zN/ay8igGdyASe7rg9FxqyU"
                + "bcXvqc9qi/q35eGrHJNxobd2gSINnQ3DOUd2ysYJV2LKZVLoSHR5wOctOIo4LsSige7lyM/zhiyZ30nLPxD4g2/5yrcsVSEP+DzQ"
                + "aMIXALpTr1hGct2ZFh05hxl1qDIdI4Ia1Tg95XMrGsv8lOcMGAaIVYPaswp1HutRFbti4oVr+Mz2SvUBpgzbS5Wluwh699sOQ8Xi"
                + "6TKSiwQWDwUsbq0cFRuYQyiII6BkUZY+MEjDRpQF5oSa6YBXq1iyIbNU4XEWPkR5n8T3deDPfOJDN+NvXeAX0vApjovcIKm3T+5H"
                + "LcTes0QBPzWb2105JoWylemxqIr1I5M5u84Vq03PapAapthiK7O1lOrEVK3qdXf/lGhuQgB7VcJKCB6lK0acpFJO5NoNVpi+7BYd"
                + "K9VditTMWAfZjSdoZbGTwJ045k44FHOHDgKD86yajug86xCYxYFZGpjnSMyZVc7EnHmAhbN3ovzYCbcV3lW4J5l/pOET53isHZdq"
                + "bmvNloE3qnbjFOyDZlMRiNU3LnekyccMxuxdvHpv1QRmbAG2YPhgXf7VZ/TxnPbCW2/KAUYi2FKD9d2gzEmIwhpfIlzrPnkaC+wQ"
                + "gRrhqKTtY6TigxIDIDISwHtOWHjHynkufGAlniEEet+yColZ6uljjw4beu3ZaOIzhX/MwqEIP8+JH8qGu3nge7ri+8z4B5nxK2n5"
                + "vWs4xdTaoELIPVmrXr8txrzdCpWf2ftaWXcDvRUPWGn4XW7ggCkyrvNhOMCAnqm59oSN6JjPoChunNsbrdnO/+z7zStnBm0Nt0qH"
                + "WcD6su+nauD0/v2DVsbTvipnAJDq8iilUJxw7IST7Bl8YKENFy5wKYGVCNl5Ig3r0kVCSGngK1X+EVhgKWx3NXFLI4EerxHnEoNk"
                + "HtFyKp7oGoJa/AJa0rz3QtnrrfK8PL533vO5XtGj3hcnn2nuXyRjFZS2avcfSw283vaKAocFgRibq4ES21unUzcy1JEkd9W/+lUm"
                + "v9pG85ijZJ4yhzkyTwNH4rgQzxWejQhJiinV2zH2OM9VSnyeE28r/FThQwRXDDpHecOHmnhA5HduzmfSldM5Q7G8RsunqwUdxqHK"
                + "hB9u32vXA1LNvqbj1/cI1AJb26P2ariaaRNqh1kxPQDzpZf8xlLiDRwYYc2JGVhaLISpsvtKzXt30VNMavqnEWaRgUEKG1Sl00yb"
                + "IzNgpsIBjrU41i6wDp61eBpnTqGowrkqn6P8rsj/C5ylh2likdfcJnEMtM5DKS2v4rcjk1oYehfiTtv0ilz71zSTbVxCYJv+wmSe"
                + "VM0nUB2+GwwYvgng96z2UgdH8gy10DoyZ4xdtGggO+68ui22ZdWnOe5PP7G8sFRVZ+s0qflAcxSvxhIbVeZqBy80qgTNtM6UpR4L"
                + "Wb8Ux30yv8uZE2BN5gCl0VIwisxcEwtNnCPj8bNgGcviFM0Cxc+w9RFOzbG7BK7lHXb1/6fxUOUAnqoWGh5YY6l0Q+lzqnI/r8lk"
                + "KW/CN16FAwgT5r21WCmzcqqnHf7kJi9a/k+NELJe20n7jkPXbQZP1ZU3WCRNL44gFjc/KMSS/Og10yZFUjl+RsSOlQeWKJ/nzElZ"
                + "8HsCRwibElo6UzjQTKeJVVkEj8U0IFZe1eISB6YeradgbpUObB3c9tkSQo1wTpO/B4p7Hdv1V2IEwOSeG67NS7VXFQHPwAPQkJkV"
                + "VJ+qM0PrablVlZlGB7Ovq51LddI2RSc28evIKvRSVCQ1Z8mQc6k6CCsxLcKXJ59r5susHDglSD3c2fwJC5QDEg0WqRPLk7cTVCN/"
                + "qxGrioRniLZnbL/6p6opVNQQBXqBtRh91TgGA9o3aq8kJZ5bJexl2tQ/3Ymd5xfF06szk6lWbqFPOT32CaDdaIKiK6syFJ27Jt30"
                + "WMj0IFsiWQNrNcyQVMtOhpiVU5Sv1aqcdShHKAsyx5o41ERbYgKr66eej1QdWCKG40WKZV7TZPJ230Mn7H+6i3fUMgWcgdfeCVdi"
                + "IDmzZfsvtw4v114HBD5F5/UQVY/iJU0o19I7DAm7EpjBtp7tTquawpYErG/b6UuUq5yIwJVasMdl4QIDxhHWWLhVLqD0oFgI27Kz"
                + "H2EgrBa7bFAOyRyS6bCAy20I2fUdLsVyyWQFn63kTm33009dXOewo2zFAGAvWyNQdRzdoL0yRrxRlbB9CFe3X/VZ93mUViw7Nogw"
                + "qNATGMTiWkVrxVvd6dtYo30rB6uTgZUoTzQimmhzYk3mAmHl3E5ghaldpmbNgAO16FuHcYmHCutsZNmKcCBKq1blZOEs6jaOEJSd"
                + "MY7vJ5NMW2AMBdNdgqnfZIJpROxUsFYgOKu6VgNq6m/2rej1eZbJPzdZs537ysPehBo47oXtAm4LtBo3sCzdUI5oV1w5ZqIy+CkB"
                + "lN8W2V0JwCH0KGcIg1iSSdZsBdSykmpsYumnumcPsQSMWblexcNGLbD1CHgXy7o7JnGkmUBmPR4tXxNTmCxwGa3U+Ee99rdxlhm1"
                + "msnHidAIdA4at5Xxe9DETeb+tdrL1Qd49j074mD6Eo6pHluFQAGIUpd7Sr+FDKSSQ/V+GRmspKUXj5NIk9b43ONKbeDqKbPzwJSF"
                + "WvxAq7ts1WFq3hnwRdluh5I5cYkTLXkGUnN77I3S5K2qi3YaBqcTUpBrW1iY7HLMk9qUjxfzf9Wf3IQIZOefF9733LYXBO5jI9fv"
                + "28NWnuIE9rctA3VkWgYaIjV5atfMMYGFWtmlLXyd8iQN0TW4UvEqDJmQh7HCh5YFabVU44Diu7f+ykG2eGCl8E0Z9fti45tjJVym"
                + "at42IWSrxdR0N19CSZCJ40gmbz5yskJ8Ut+rEI7umszrLFy/dm3u5fq1Pfc8dU33XHtjlsDJc3fGdJ2iXY2soSZaTaXs9udblrkl"
                + "gIoYLILW6uyoLwc2V04hW9NMEspxsbs7rFreBizTOVKcNgJLEg0DsyJMWmoplS0kdORiys1FRBW4Krob9Mo2bqJGT1UCmC78vkV7"
                + "wRy/sfa6IHDftboZ9/ZVv213Ut1XUPPv6u8EStCmac7G3hMub8piJnpnBzXVXWMnaViqetVKrkfRTHF7xQVnYjt0JYmGDXeKtbLE"
                + "I4/ivY5uNztYr/W/nZ264OPf9eld+xJz/xTgewYwfOa16+1Nc4DanuIEte1W53j6r09/2/IQwRxCVX3MlIjZya6vv0hibH/a676J"
                + "EEqyK3V3K4GBA93lHPvbVrxNr+wJNH4VgLf/Ya/ZwfUxvFSl0OvXuHbtOifgGSri9d89a7Dbe6ZiYYu2jdXYvtBr3GPfhF8fZ+UO"
                + "1VO3dUdvkcluH7tr8Kzw7H27cN/3fbv3OhCcAr6X6eum/X9bHGA6Br1+obabgszpN4sU3l41MbHLduXa7180OTXN067Xcg77200n"
                + "+vr7vEZ7ozL/evu2CQCeIw5epV2PPp4+ZPfKPt3i6SbsEsyWe8jknm2vN+Fkb+xlv+XFh2dUCdvH0l8GGO7pazRyvQrb2u1Ln/u7"
                + "fW1fKPW0f2VX7aqi5qbA6jXn5nnz9Sb6eu61N1Vn4KbtW6fofwPtjzpHNwKBb3gHjCLhj7SbXruv1+daN+7rqZ3/qlz4WeO6fu2P"
                + "gQH2tecpB/8e23fGGW9cJu76CN/QylX15g2CxDfX/gh9yb4vyvN3yKuOq/Y77f+PBQJf9LtRLPwpsuZvSdTI8/piz7U3Ma7r/X9X"
                + "ImBf+/ciFv6kgPB3AQJf1JeUaztA8bsc1xviNDL9/rL9vykQeH1cf0oc4Hp7EWf819D+pHb7vnZjDMBLXPsW+toBi/8KMMD45zfF"
                + "td6E0WffO/4pc4B97VtSRl67/cnv9Ge1f20EcL19l2LiX+2iT9ufIgh81b5kzzXg2VHLNxyDPO93L9nXK4utf48g8E21fxM79dtq"
                + "/x/0SgAsm2kz3AAAAABJRU5ErkJggg==";
                var bytes = Convert.FromBase64String(b64);
                using (var ms = new System.IO.MemoryStream(bytes))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.StreamSource = ms;
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { }

            return null;
        }

        private bool gameSettingsOpen;
        private int gameSettingsGeneration;
        private Window openGameSettingsWindow;
        private Window openGlobalSettingsWindow;

        private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
        {
            var keyEvent = e?.StagingItem?.Input as KeyEventArgs;
            if (keyEvent == null) return;

            // Playnite can synthesize controller input as a KeyEventArgs with Key.None (0).
            // WPF's IsDown/IsRepeat accessors validate the key and throw for that sentinel,
            // which would otherwise crash the Fullscreen process from this global input hook.
            var inputKey = keyEvent.Key;
            if (inputKey == Key.None || !Enum.IsDefined(typeof(Key), inputKey)) return;

            // Only KeyDown — KeyUp also matches and would open a second dialog while ShowDialog's nested pump is running.
            if (!keyEvent.IsDown || keyEvent.IsRepeat) return;
            var focused = Keyboard.FocusedElement;
            var focusedElement = focused as FrameworkElement;
            // Shortcut capture must receive the key instead of toggling a window.
            if (focusedElement != null &&
                (focusedElement.Name == "PlayniteMenuHotkeyCapture" ||
                 focusedElement.Name == "GlobalSettingsHotkeyCapture")) return;

            // Don't treat ordinary typing or ComboBox navigation as single-key
            // shortcuts. Modified shortcuts and function keys still work there.
            if (focused is TextBoxBase || focused is PasswordBox || focused is ComboBox)
            {
                var modifiers = Keyboard.Modifiers;
                var key = keyEvent.Key == Key.System ? keyEvent.SystemKey : keyEvent.Key;
                bool modified = (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
                bool functionKey = (int)key >= (int)Key.F1 && (int)key <= (int)Key.F24;
                if (!modified && !functionKey) return;
            }

            var globalHotkey = settings?.GlobalSettingsHotkey;
            if (!string.IsNullOrWhiteSpace(globalHotkey) &&
                !string.Equals(globalHotkey, "None", StringComparison.OrdinalIgnoreCase) &&
                PlayniteHotkey.Matches(globalHotkey, keyEvent))
            {
                keyEvent.Handled = true;
                try
                {
                    // Match the X button: closing without Save cancels staged edits.
                    if (openGlobalSettingsWindow != null && openGlobalSettingsWindow.IsActive)
                        openGlobalSettingsWindow.Close();
                    else
                        OpenGlobalSettingsWindow();
                }
                catch (Exception ex) { logger.Warn("OptiScalerInjector: global settings shortcut failed: " + ex.Message); }
                return;
            }

            var configured = settings?.PlayniteMenuHotkey;
            if (string.IsNullOrWhiteSpace(configured) || string.Equals(configured, "None", StringComparison.OrdinalIgnoreCase)) return;
            if (!PlayniteHotkey.Matches(configured, keyEvent)) return;
            if (openGameSettingsWindow != null && openGameSettingsWindow.IsActive)
            {
                keyEvent.Handled = true;
                try { openGameSettingsWindow.Close(); }
                catch (Exception ex) { logger.Warn("OptiScalerInjector: closing game settings shortcut failed: " + ex.Message); }
                return;
            }
            if (gameSettingsOpen && openGameSettingsWindow == null)
            {
                // A second press while the background scan is pending cancels it.
                keyEvent.Handled = true;
                ++gameSettingsGeneration;
                gameSettingsOpen = false;
                return;
            }
            try
            {
                if (PlayniteApi?.MainView?.SelectedGames?.FirstOrDefault() == null) return;
            }
            catch { return; }
            keyEvent.Handled = true;
            try { OpenGameSettings(); } catch (Exception ex) { logger.Warn("OptiScalerInjector: Playnite shortcut failed: " + ex.Message); }
        }

        private OptiScalerInjectorSettingsView openSettingsView;
        private bool showUpdatesOnOpen;

        /// <summary>Click action of the update notifications: global settings with the Updates section open.</summary>
        private void OpenUpdatesSection()
        {
            Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
            {
                if (openGlobalSettingsWindow?.IsVisible == true && openSettingsView != null)
                {
                    openSettingsView.ShowUpdates();
                    openGlobalSettingsWindow.Activate();
                    return;
                }
                showUpdatesOnOpen = true;
                OpenGlobalSettingsWindow();
            }));
        }

        public void OpenGlobalSettingsWindow()
        {
            if (openGlobalSettingsWindow != null)
            {
                try
                {
                    if (openGlobalSettingsWindow.IsVisible)
                    {
                        openGlobalSettingsWindow.Activate();
                        return;
                    }
                }
                catch { }
                openGlobalSettingsWindow = null;
            }

            settings.BeginEdit();
            var window = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = true
            });
            window.Title = "OptiScaler Manager — Settings";
            window.Width = 760;
            window.Height = 820;
            window.MinWidth = 620;
            window.MinHeight = 520;
            window.ResizeMode = ResizeMode.CanResize;
            AppearancePalette.Apply(window, settings.ThemePreset, settings.GlassEffect);
            window.SetResourceReference(Control.BackgroundProperty, "ReShadeBg");
            window.AllowsTransparency = false;
            var settingsView = new OptiScalerInjectorSettingsView { DataContext = settings };
            openSettingsView = settingsView;
            if (showUpdatesOnOpen) { showUpdatesOnOpen = false; settingsView.ShowUpdates(); }
            System.ComponentModel.PropertyChangedEventHandler updateAppearance = (sender, args) =>
            {
                if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(OptiScalerInjectorSettings.ThemePreset) ||
                    args.PropertyName == nameof(OptiScalerInjectorSettings.GlassEffect))
                    AppearancePalette.Apply(window, settings.ThemePreset, settings.GlassEffect);
            };
            settings.PropertyChanged += updateAppearance;
            var dock = new DockPanel();
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(10)
            };
            var save = new Button { Content = "Save", MinWidth = 90, Margin = new Thickness(4) };
            var cancel = new Button { Content = "Cancel", MinWidth = 90, Margin = new Thickness(4) };
            var settingsButtonStyle = settingsView.TryFindResource("GlobalSettingsButton") as Style;
            if (settingsButtonStyle != null)
            {
                save.Style = settingsButtonStyle;
                save.SetResourceReference(Control.BackgroundProperty, "UiPrimary");
                save.SetResourceReference(Control.ForegroundProperty, "UiPrimaryText");
                cancel.Style = settingsButtonStyle;
            }
            save.Click += (s, e) => { settings.EndEdit(); window.DialogResult = true; window.Close(); };
            cancel.Click += (s, e) => { settings.CancelEdit(); window.DialogResult = false; window.Close(); };
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(settingsView);
            window.Content = dock;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Loaded += (_, __) =>
            {
                try
                {
                    var work = SystemParameters.WorkArea;
                    window.Left = work.Left + Math.Max(0, (work.Width - window.ActualWidth) / 2);
                    window.Top = work.Top + Math.Max(0, (work.Height - window.ActualHeight) / 2);
                }
                catch { }
            };
            openGlobalSettingsWindow = window;
            window.Closed += (s, e) =>
            {
                settings.PropertyChanged -= updateAppearance;
                if (ReferenceEquals(openGlobalSettingsWindow, window)) openGlobalSettingsWindow = null;
            };
            window.ShowDialog();
            if (window.DialogResult != true) settings.CancelEdit();
        }

        private async void OpenGameSettings()
        {
            if (gameSettingsOpen) return;

            var game = PlayniteApi.MainView.SelectedGames?.FirstOrDefault();
            if (game == null)
            {
                ShowPopupMessage(
                    "Select a game in your library first.", "OptiScaler Manager");
                return;
            }

            gameSettingsOpen = true;
            var generation = ++gameSettingsGeneration;
            Window window = null;
            try
            {
                string folder;
                // Resolve off the UI thread without opening a loading window. If the
                // selection changes during the scan, discard that result and retry.
                while (true)
                {
                    var request = CaptureMenuFolderRequest(game);
                    folder = await Task.Run(() => ResolveMenuFolder(request));
                    if (generation != gameSettingsGeneration ||
                        Application.Current?.Dispatcher?.HasShutdownStarted != false) return;
                    var current = CaptureMenuFolderRequest(game);
                    if (request.SameInputs(current)) break;
                }

                var viewModel = new GameSettingsViewModel(this, game, folder);
                var view = new GameSettingsView { DataContext = viewModel };
                AppearancePalette.Apply(view, settings.ThemePreset, settings.GlassEffect);
                window = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
                {
                    ShowMinimizeButton = false,
                    ShowMaximizeButton = false
                });
                window.Title = $"OptiScaler Manager — {game.Name}";
                window.Content = view;
                bool useWindows11Layout = string.Equals(settings.ThemePreset, "Windows 11", StringComparison.OrdinalIgnoreCase);
                window.MinWidth = 500;
                window.MaxWidth = useWindows11Layout ? 680 : 595;
                window.Width = useWindows11Layout ? 680 : 595;
                window.SizeToContent = SizeToContent.Height;
                window.ResizeMode = ResizeMode.NoResize;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Loaded += (_, __) =>
                {
                    try
                    {
                        var work = SystemParameters.WorkArea;
                        window.Left = work.Left + Math.Max(0, (work.Width - window.ActualWidth) / 2);
                        window.Top = work.Top + Math.Max(0, (work.Height - window.ActualHeight) / 2);
                    }
                    catch { }
                };
                AppearancePalette.Apply(window, settings.ThemePreset, settings.GlassEffect);
                window.SetResourceReference(Control.BackgroundProperty, "ReShadeBg");
                window.AllowsTransparency = false;

                void RefitHeight(object sender, RoutedEventArgs e)
                {
                    window.SizeToContent = SizeToContent.Manual;
                    window.SizeToContent = SizeToContent.Height;
                }
                view.AddHandler(Expander.ExpandedEvent, new RoutedEventHandler(RefitHeight));
                view.AddHandler(Expander.CollapsedEvent, new RoutedEventHandler(RefitHeight));
                viewModel.CloseRequested = () => window.Close();
                openGameSettingsWindow = window;
                System.ComponentModel.PropertyChangedEventHandler updateGameAppearance = (sender, args) =>
                {
                    if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(OptiScalerInjectorSettings.ThemePreset) ||
                    args.PropertyName == nameof(OptiScalerInjectorSettings.GlassEffect))
                    {
                        AppearancePalette.Apply(view, settings.ThemePreset, settings.GlassEffect);
                        AppearancePalette.Apply(window, settings.ThemePreset, settings.GlassEffect);
                        bool useWindows11 = string.Equals(settings.ThemePreset, "Windows 11", StringComparison.OrdinalIgnoreCase);
                        window.MaxWidth = useWindows11 ? 680 : 595;
                        window.Width = useWindows11 ? 680 : 595;
                    }
                };
                settings.PropertyChanged += updateGameAppearance;
                try { window.ShowDialog(); }
                finally { settings.PropertyChanged -= updateGameAppearance; }
            }
            catch (Exception ex)
            {
                logger.Warn("OptiScalerInjector: failed to load game settings: " + ex);
                if (generation == gameSettingsGeneration && Application.Current?.Dispatcher?.HasShutdownStarted == false)
                    ShowPopupErrorMessage("Could not open game settings. Check the Playnite log.", "OptiScaler Manager");
            }
            finally
            {
                if (generation == gameSettingsGeneration)
                {
                    if (ReferenceEquals(openGameSettingsWindow, window)) openGameSettingsWindow = null;
                    gameSettingsOpen = false;
                }
            }
        }

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            yield return new GameMenuItem
            {
                Description = "Detect upscaler support",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        DetectForGame(game);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Inject OptiScaler",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        InjectForGame(game, showDialogs: true);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Apply global default upscaler now",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        ApplyGlobalDefaultUpscalerForGame(game, showDialogs: true);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Remove OptiScaler",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        RemoveForGame(game, showDialogs: true);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Set proxy DLL override...",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        SetProxyOverrideForGame(game);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Toggle ReShade on/off",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        ToggleReshadeForGame(game, showDialogs: true);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Toggle force FSR 4.1",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        ToggleFsr41ForGame(game, showDialogs: true);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Toggle FSR 4.0.2d",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        ToggleFsr4Int8ForGame(game, showDialogs: true);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Inject FSR 4.0.2 DLLs only",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        InjectFsr402DllsForGame(game, showDialogs: true);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Toggle force-disable NVIDIA Reflex",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        ToggleForceReflexForGame(game, showDialogs: true);
                    }
                }
            };

            yield return new GameMenuItem
            {
                Description = "Toggle ANR frame generation (Apex Neural Rendering FG)",
                MenuSection = "OptiScaler",
                Action = a =>
                {
                    foreach (var game in args.Games)
                    {
                        ToggleAnrFgForGame(game, showDialogs: true);
                    }
                }
            };
        }

        // ---- Per-game hotkeys (OptiScaler.ini [Menu]) --------------------------------------------

        /// <summary>The menu / FPS / frame-generation keys of a game's OptiScaler.ini as list entries ("auto" when unset).</summary>
        internal string[] GetShortcutKeysForGame(Game game) => GetShortcutKeysForFolder(ResolveTargetFolder(game));

        internal string[] GetShortcutKeysForFolder(string targetFolder)
        {
            var result = new[] { "auto", "auto", "auto" };
            if (targetFolder == null) return result;
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            if (!File.Exists(ini)) return result;

            var keys = new[] { "ShortcutKey", "FpsShortcutKey", "FGShortcutKey" };
            for (var i = 0; i < keys.Length; i++)
            {
                var raw = IniEditor.GetValue(ini, "Menu", keys[i]);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var entry = settings.AvailableShortcutKeys.FirstOrDefault(k =>
                    string.Equals(OptiScalerInjectorSettings.NormalizeShortcutKey(k), raw.Trim(), StringComparison.OrdinalIgnoreCase));
                result[i] = entry ?? raw.Trim();
            }
            return result;
        }

        internal bool SetShortcutKeysForGame(Game game, string menuKey, string fpsKey, string fgKey)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return false;
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            if (!File.Exists(ini)) return false;

            IniEditor.SetValue(ini, "Menu", "ShortcutKey", OptiScalerInjectorSettings.NormalizeShortcutKey(menuKey));
            IniEditor.SetValue(ini, "Menu", "FpsShortcutKey", OptiScalerInjectorSettings.NormalizeShortcutKey(fpsKey));
            IniEditor.SetValue(ini, "Menu", "FpsOverlayShortcutKey", OptiScalerInjectorSettings.NormalizeShortcutKey(fpsKey));
            IniEditor.SetValue(ini, "Menu", "FGShortcutKey", OptiScalerInjectorSettings.NormalizeShortcutKey(fgKey));
            return true;
        }

        public override void OnGameStarting(OnGameStartingEventArgs args)
        {
            try
            {
                var targetFolder = args?.Game == null ? null : ResolveTargetFolder(args.Game);
                if (targetFolder != null) FileInjector.EnsureReshadeLoaded(targetFolder);
            }
            catch (Exception ex) { logger.Warn("OptiScalerInjector: could not set up ReShade before launch: " + ex.Message); }
        }

        internal void ToggleReshadeForGame(Game game, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        $"Could not determine the executable folder for '{game.Name}'. " +
                        "Make sure the game is installed.", "OptiScaler Manager");
                }
                return;
            }

            var result = ReshadeToggler.Toggle(targetFolder);

            if (!showDialogs)
            {
                return;
            }

            if (result.Success)
            {
                ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — ReShade");
            }
            else
            {
                ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — ReShade");
            }
        }

        internal void SetFsr4Int8ForGame(Game game, bool enabled)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return;
            if (HelixSrToggler.UsesFfxForwarding(targetFolder))
            {
                HelixSrToggler.SetFsr4Forwarding(settings.Fsr4Int8DllFolder, targetFolder, enabled, "int8");
                return;
            }
            Fsr4Int8Toggler.SetFsr402Int8(targetFolder, enabled, settings.Fsr4Int8DllFolder);
        }

        internal void SetFsr41ForGame(Game game, bool enabled)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return;
            if (HelixSrToggler.UsesFfxForwarding(targetFolder))
            {
                HelixSrToggler.SetFsr4Forwarding(GetOptiScalerSourceFolder(game), targetFolder, enabled, "fsr41");
                return;
            }
            Fsr4Int8Toggler.SetFsr41(targetFolder, enabled, GetOptiScalerSourceFolder(game));
        }

        /// <summary>"FSR 4" mode: OptiScaler 0.9.5's own FSR 4 INT8, with the model chosen for this game.</summary>
        internal void SetFsr4NativeForGame(Game game, bool enabled)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return;
            if (HelixSrToggler.UsesFfxForwarding(targetFolder))
            {
                HelixSrToggler.SetFsr4Forwarding(GetOptiScalerSourceFolder(game), targetFolder, enabled, "fsr41");
                return;
            }
            Fsr4Int8Toggler.SetNative(targetFolder, enabled, GetOptiScalerSourceFolder(game), settings.GetFsr4NativeModelForGame(game.Id));
        }

        internal void SetFsr41LossyForGame(Game game, bool enabled)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return;
            if (HelixSrToggler.UsesFfxForwarding(targetFolder))
            {
                // HelixSR 1.7+ validates custom FSR DLLs before exposing them. The legacy
                // Lossy FSR 4.1 folder can contain older/custom binaries that happen to have
                // the right filename but are not a 4.1.1 FFX upscaler HelixSR can load.
                // Prefer the managed Cyboman 4.1.1 lossy build when it is installed; it is a
                // real amd_fidelityfx_upscaler_dx12.dll replacement and reports 4.1.1-lossy-cyboman.
                var sourceFolder = settings.Fsr41LossyDllFolder;
                if (!string.IsNullOrWhiteSpace(settings.Fsr4ShaderOverrideFolder))
                {
                    var package = Fsr4ShaderOverrideToggler.NormalizePackage(settings.Fsr4ShaderOverridePackage);
                    var cybomanLossy = Path.Combine(settings.Fsr4ShaderOverrideFolder, package, "lossy");
                    if (File.Exists(Path.Combine(cybomanLossy, "amd_fidelityfx_upscaler_dx12.dll")))
                    {
                        sourceFolder = cybomanLossy;
                    }
                }

                HelixSrToggler.SetFsr4Forwarding(sourceFolder, targetFolder, enabled, "lossy");
                return;
            }
            Fsr4Int8Toggler.SetFsr41Lossy(targetFolder, enabled, settings.Fsr41LossyDllFolder);
        }

        /// <summary>
        /// FSR 4.1.2 INT8 (RDNA2 / Lite) for one game. Works on every OptiScaler build. Returns the problem
        /// text when it could not be applied (e.g. the two AMD driver DLLs are not imported yet), otherwise null.
        /// </summary>
        internal string SetFsr412ForGame(Game game, string model, bool enabled, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return null;
            try
            {
                var warnings = Fsr412Toggler.SetEnabled(settings.Fsr412Folder, targetFolder, model, enabled);
                if (showDialogs && warnings.Count > 0)
                    ShowPopupMessage(game.Name + ": " + string.Join("\n", warnings), "OptiScaler Manager — FSR 4.1.2");
                return null;
            }
            catch (Exception ex)
            {
                logger.Warn($"OptiScalerInjector: FSR 4.1.2 could not be {(enabled ? "applied to" : "removed from")} '{game?.Name}': {ex.Message}");
                if (showDialogs) ShowPopupErrorMessage(game.Name + ": " + ex.Message, "OptiScaler Manager — FSR 4.1.2");
                return ex.Message;
            }
        }

        /// <summary>HLX FSR 4 / HLX FSR 4 Full (HelixSR's own FSR 4) for one game. Returns the problem text, or null when it worked.</summary>
        internal string SetHlxFsr4ForGame(Game game, bool enabled, bool showDialogs, bool full = false)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return null;
            try
            {
                HlxFsr4Toggler.SetEnabled(settings.HelixSrFolder, targetFolder, enabled, full);
                return null;
            }
            catch (Exception ex)
            {
                var label = full ? HlxFsr4Toggler.ModeFull : HlxFsr4Toggler.Mode;
                logger.Warn($"OptiScalerInjector: {label} could not be {(enabled ? "applied to" : "removed from")} '{game?.Name}': {ex.Message}");
                if (showDialogs) ShowPopupErrorMessage(game.Name + ": " + ex.Message, "OptiScaler Manager — " + label);
                return ex.Message;
            }
        }

        internal string SetDittoSrForGame(Game game, bool enabled, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return null;
            try
            {
                DittoSrToggler.SetEnabled(settings.DittoSrFolder, targetFolder, enabled);
                return null;
            }
            catch (Exception ex)
            {
                logger.Warn($"OptiScalerInjector: DittoSR could not be {(enabled ? "applied to" : "removed from")} '{game?.Name}': {ex.Message}");
                if (showDialogs) ShowPopupErrorMessage(game.Name + ": " + ex.Message, "OptiScaler Manager — DittoSR");
                return ex.Message;
            }
        }

        internal void SetCustomFsr4ForGame(Game game, string modeName, bool enabled)
        {
            var entry = settings.FindCustomFsr4Dll(modeName);
            if (entry == null || string.IsNullOrWhiteSpace(entry.DllPath)) return;
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return;

            if (HelixSrToggler.UsesFfxForwarding(targetFolder))
            {
                HelixSrToggler.SetFsr4ForwardingFile(entry.DllPath, targetFolder, enabled, "custom:" + modeName);
                return;
            }
            Fsr4Int8Toggler.SetCustomFsr4Dll(targetFolder, enabled, entry.DllPath);
        }

        internal void ClearForcedFsrForGame(Game game)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return;
            Fsr4Int8Toggler.SetFsr402Int8(targetFolder, false, settings.Fsr4Int8DllFolder);
        }

        internal void ToggleFsr4Int8ForGame(Game game, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        $"Could not determine the executable folder for '{game.Name}'. " +
                        "Make sure the game is installed.", "OptiScaler Manager");
                }
                return;
            }

            var result = Fsr4Int8Toggler.Toggle(targetFolder, settings.Fsr4Int8DllFolder);

            if (!showDialogs)
            {
                return;
            }

            if (result.Success)
            {
                ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FSR 4.0.2d");
            }
            else
            {
                ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FSR 4.0.2d");
            }
        }

        internal void ToggleFsr41ForGame(Game game, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        $"Could not determine the executable folder for '{game.Name}'. " +
                        "Make sure the game is installed.", "OptiScaler Manager");
                }
                return;
            }

            var result = Fsr4Int8Toggler.ToggleFsr41(
                targetFolder,
                GetOptiScalerSourceFolder(game),
                settings.Fsr4Int8DllFolder);

            if (!showDialogs)
            {
                return;
            }

            if (result.Success)
            {
                ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FSR 4.1");
            }
            else
            {
                ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FSR 4.1");
            }
        }

        internal void InjectFsr402DllsForGame(Game game, bool showDialogs)
        {
            if (string.IsNullOrWhiteSpace(settings.Fsr4Int8DllFolder) || !Directory.Exists(settings.Fsr4Int8DllFolder))
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        "FSR 4.0.2d DLL folder is not set or does not exist. Download/install FSR 4.0.2d under Downloads or set the folder in extension settings.",
                        "OptiScaler Manager — FSR 4.0.2 DLLs");
                }
                return;
            }

            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        $"Could not determine the executable folder for '{game.Name}'. " +
                        "Make sure the game is installed.", "OptiScaler Manager — FSR 4.0.2 DLLs");
                }
                return;
            }

            var result = Fsr4Int8Toggler.InjectDllsOnly(
                settings.Fsr4Int8DllFolder,
                targetFolder,
                searchRoot: game.InstallDirectory ?? targetFolder);

            if (!showDialogs)
            {
                return;
            }

            if (result.Success)
            {
                ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FSR 4.0.2 DLLs");
            }
            else
            {
                ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FSR 4.0.2 DLLs");
            }
        }

        internal void ToggleFakeNvapiForGame(Game game, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        $"Could not determine the executable folder for '{game.Name}'. " +
                        "Make sure the game is installed.", "OptiScaler Manager");
                }
                return;
            }

            var result = FakeNvapiToggler.Toggle(targetFolder);

            if (!showDialogs)
            {
                return;
            }

            if (result.Success)
            {
                ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FakeNvapi");
            }
            else
            {
                ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FakeNvapi");
            }
        }

        internal void ToggleForceReflexForGame(Game game, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        $"Could not determine the executable folder for '{game.Name}'. " +
                        "Make sure the game is installed.", "OptiScaler Manager");
                }
                return;
            }

            var result = ForceReflexToggler.Toggle(targetFolder);

            if (!showDialogs)
            {
                return;
            }

            if (result.Success)
            {
                ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — Reflex");
            }
            else
            {
                ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — Reflex");
            }
        }

        // ---- Apex Neural Rendering FG (frame generation provider) --------------------------------

        /// <summary>Flips ANR FG for a game and remembers the choice, so re-injecting / updating keeps it.</summary>
        internal void ToggleAnrFgForGame(Game game, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                    ShowPopupErrorMessage($"Could not determine the executable folder for '{game.Name}'. Make sure the game is installed.", "OptiScaler Manager");
                return;
            }

            var enable = AnrFgToggler.GetState(targetFolder) != AnrFgState.Enabled;
            var result = SetAnrFgForGame(game, targetFolder, enable);
            if (!showDialogs) return;
            if (result.Success) ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — ANR FG");
            else ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — ANR FG");
        }

        internal AnrFgResult SetAnrFgForGame(Game game, string targetFolder, bool enable)
        {
            var result = enable ? AnrFgToggler.Enable(settings.AnrFgFolder, targetFolder) : AnrFgToggler.Disable(targetFolder);
            // Only remember the choice when it took effect, so a failed attempt doesn't silently retry on every inject.
            if (result.Success) settings.SetAnrFgForGame(game.Id, enable);
            return result;
        }

        /// <summary>After OptiScaler was (re)injected: put ANR FG back for games that use it (per-game choice, else the global Nvngx replacement setting).</summary>
        private void ApplyAnrFgAfterInject(Game game, string targetFolder, InjectionResult result)
        {
            try
            {
                if (game == null || !settings.GetAnrFgForGame(game.Id) || !settings.IsAnrFgInstalled) return;
                var anr = AnrFgToggler.Enable(settings.AnrFgFolder, targetFolder);
                if (!anr.Success)
                {
                    logger.Warn($"OptiScalerInjector: ANR FG for '{game.Name}': {anr.Message}");
                    result?.Warnings.Add("ANR FG: " + anr.Message);
                }
            }
            catch (Exception ex)
            {
                logger.Warn($"OptiScalerInjector: ANR FG post-inject for '{game.Name}': {ex.Message}");
                result?.Warnings.Add("ANR FG: " + ex.Message);
            }
        }

        internal void ClearAnrFgUpdateNotification() => RemoveNotification("optiscaler-injector-update-anrfg");

        /// <summary>Copies a freshly downloaded ANR FG package into every game that has it enabled. Returns a one-line summary.</summary>
        internal string RefreshAnrFgInGames()
        {
            var updated = 0;
            var failed = new List<string>();
            foreach (var game in PlayniteApi.Database.Games.ToList())
            {
                try
                {
                    if (game == null || !IsPcGame(game) || !IsGameInstalledOnDisk(game)) continue;
                    var folder = ResolveTargetFolder(game);
                    if (folder == null || AnrFgToggler.GetState(folder) != AnrFgState.Enabled) continue;
                    var r = AnrFgToggler.Enable(settings.AnrFgFolder, folder);
                    if (r.Success) updated++; else failed.Add(game.Name + ": " + r.Message);
                }
                catch (Exception ex) { failed.Add((game?.Name ?? "?") + ": " + ex.Message); }
            }
            if (updated == 0 && failed.Count == 0) return "No game uses ANR FG yet.";
            return "ANR FG refreshed in " + updated + " game(s)." + (failed.Count > 0 ? " Skipped: " + string.Join("; ", failed) : string.Empty);
        }

        internal void ToggleFsr4XyzForGame(Game game, bool enable, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null) return;
            try
            {
                Fsr4XyzToggler.SetEnabled(settings.Fsr4XyzFolder, targetFolder, enable);
                if (showDialogs) ShowPopupMessage(game.Name + ": fsr4xyz " + (enable ? "enabled." : "disabled."), "OptiScaler Manager — FSR 4.1.1b");
            }
            catch (Exception ex)
            {
                if (showDialogs) ShowPopupErrorMessage(game.Name + ": " + ex.Message, "OptiScaler Manager — FSR 4.1.1b");
            }
        }

        internal void ToggleFsr4ShaderOverrideForGame(Game game, bool enable, bool showDialogs, string variant = null)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs) ShowPopupErrorMessage("Could not determine the executable folder for '" + game.Name + "'.", "OptiScaler Manager — FSR4 overrides");
                return;
            }
            try
            {
                var selectedVariant = string.IsNullOrWhiteSpace(variant) ? settings.Fsr4ShaderOverrideVariant : variant;
                Fsr4ShaderOverrideToggler.SetEnabled(settings.Fsr4ShaderOverrideFolder, settings.Fsr4ShaderOverridePackage, selectedVariant, targetFolder, enable);
                if (showDialogs) ShowPopupMessage(game.Name + ": FSR4 shader performance override " + (enable ? "enabled." : "disabled."), "OptiScaler Manager — FSR4 overrides");
            }
            catch (Exception ex)
            {
                if (showDialogs) ShowPopupErrorMessage(game.Name + ": " + ex.Message, "OptiScaler Manager — FSR4 overrides");
            }
        }

        /// <summary>
        /// Toggle HelixSR DLSS as an add-on on whatever OptiScaler build the game already uses.
        /// Does not switch the Opti channel — stable/nightly/discord stay put; only HelixSR\ files
        /// and the dlss upscaler keys are added or removed.
        /// </summary>
        internal void ToggleHelixSrForGame(Game game, bool enable, bool showDialogs)
        {
            if (game == null) return;

            if (enable && !settings.CanUseHelixSrDlssAddon)
            {
                if (showDialogs)
                    ShowPopupErrorMessage(
                        "HelixSR is not installed yet. Install or update HelixSR in Global settings first, so its setup can build the upscaler.",
                        "OptiScaler Manager — HelixSR");
                return;
            }

            settings.SetHelixSrForGame(game.Id, enable);

            var targetFolder = ResolveTargetFolder(game);
            if (string.IsNullOrWhiteSpace(targetFolder) ||
                !File.Exists(Path.Combine(targetFolder, "OptiScaler.ini")))
            {
                if (showDialogs)
                    ShowPopupMessage(
                        enable
                            ? "HelixSR will be injected with OptiScaler the next time you inject this game."
                            : "HelixSR will stay off on the next injection.",
                        "OptiScaler Manager — HelixSR");
                return;
            }

            try
            {
                // HelixSR DLSS and FSR 4 modes (HLX FSR 4, INT8, etc.) fight over the same
                // upscaler keys / FFX DLLs. When turning HelixSR DLSS on with Force INT8 off,
                // clear conflicting FSR 4 modes so Dx*Upscaler can stay on dlss.
                if (enable && !settings.GetForceFsr4Int8OverHelixSr(game.Id))
                {
                    try
                    {
                        if (HlxFsr4Toggler.GetState(targetFolder))
                            HlxFsr4Toggler.SetEnabled(settings.HelixSrFolder, targetFolder, false, full: false);
                    }
                    catch { }
                    try
                    {
                        if (Fsr4XyzToggler.GetState(targetFolder))
                            ToggleFsr4XyzForGame(game, false, showDialogs: false);
                    }
                    catch { }
                    try
                    {
                        if (Fsr4ShaderOverrideToggler.GetState(targetFolder))
                            ToggleFsr4ShaderOverrideForGame(game, false, showDialogs: false);
                    }
                    catch { }
                    try
                    {
                        var fsr412 = Fsr412Toggler.GetModel(targetFolder);
                        if (!string.IsNullOrWhiteSpace(fsr412))
                            SetFsr412ForGame(game, fsr412, false, showDialogs: false);
                    }
                    catch { }
                    try
                    {
                        var model = Fsr4Int8Toggler.GetModelState(targetFolder);
                        if (model == Fsr4ModelState.Fsr402Int8Forced)
                            SetFsr4Int8ForGame(game, false);
                        else if (model == Fsr4ModelState.Fsr41Forced)
                            SetFsr41ForGame(game, false);
                        else if (model == Fsr4ModelState.Fsr41LossyForced)
                            SetFsr41LossyForGame(game, false);
                    }
                    catch { }

                    var prevMode = settings.GetFsr4ModeForGame(game.Id);
                    if (!string.IsNullOrWhiteSpace(prevMode) &&
                        !string.Equals(prevMode, "Off", StringComparison.OrdinalIgnoreCase))
                    {
                        settings.SetFsr4ModeForGame(game.Id, "Off");
                    }
                }

                var result = HelixSrToggler.SetEnabled(settings.HelixSrFolder, targetFolder, enable);
                if (result.Success && enable)
                {
                    try { HelixSrToggler.ApplyDlssModel(targetFolder, GetEffectiveHelixSrDlssModel(game.Id, targetFolder), settings.HelixSrFolder); }
                    catch { }
                    if (HelixSrToggler.IsScalerMode(targetFolder))
                    {
                        var ini = Path.Combine(targetFolder, "OptiScaler.ini");
                        HelixSrToggler.ApplyFsr4Int8Priority(
                            targetFolder, ini,
                            settings.GetForceFsr4Int8OverHelixSr(game.Id),
                            settings.Fsr4Int8DllFolder, null, otherFsr4ModeOwnsDll: false);
                    }
                }

                if (showDialogs)
                {
                    if (result.Success)
                        ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — HelixSR");
                    else
                        ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — HelixSR");
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, $"OptiScalerInjector: HelixSR toggle failed for '{game.Name}'.");
                if (showDialogs)
                    ShowPopupErrorMessage($"{game.Name}: {ex.Message}", "OptiScaler Manager — HelixSR");
            }
        }

        /// <summary>
        /// Re-applies "Force FSR 4 INT8 over HelixSR" (current setting and INT8 DLL) to every injected game on
        /// the HelixSR Scaler build. Runs when settings are saved, so changing the DLL or the global switch
        /// takes effect without toggling anything per game.
        /// </summary>
        /// <summary>
        /// Defer library-wide HelixSR rewrites so EndEdit / settings save never blocks the UI
        /// or races a game launch (which was crashing Playnite for some users).
        /// </summary>
        internal void ScheduleLibraryHelixRefresh()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(400).ConfigureAwait(false);
                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher == null) return;
                    await dispatcher.InvokeAsync(() =>
                    {
                        try { RefreshForcedFsr4Int8Games(); }
                        catch (Exception ex) { logger.Warn("OptiScalerInjector: RefreshForcedFsr4Int8Games failed: " + ex.Message); }
                        try { RefreshHelixSrDlssModelGames(); }
                        catch (Exception ex) { logger.Warn("OptiScalerInjector: RefreshHelixSrDlssModelGames failed: " + ex.Message); }
                    }).Task.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.Warn("OptiScalerInjector: ScheduleLibraryHelixRefresh failed: " + ex.Message);
                }
            });
        }

        internal void RefreshForcedFsr4Int8Games()
        {
            try
            {
                List<Game> games;
                try { games = PlayniteApi.Database.Games.ToList(); }
                catch { return; }

                foreach (var game in games)
                {
                    try
                    {
                        if (game == null || !settings.GetHelixSrForGame(game.Id)) continue;
                        var targetFolder = ResolveTargetFolder(game);
                        if (string.IsNullOrWhiteSpace(targetFolder)) continue;
                        if (UpscalerDetector.IsInjectorInternalPath(targetFolder)) continue;
                        var ini = Path.Combine(targetFolder, "OptiScaler.ini");
                        if (!File.Exists(ini) || !HelixSrToggler.IsScalerMode(targetFolder)) continue;
                        HelixSrToggler.ApplyFsr4Int8Priority(targetFolder, ini, settings.GetForceFsr4Int8OverHelixSr(game.Id), settings.Fsr4Int8DllFolder, null, SavedFsr4ModeOwnsDll(game));
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>The HelixSR folder of every game that has HelixSR enabled.</summary>
        internal List<string> HelixSrGameFolders()
        {
            var folders = new List<string>();
            foreach (var game in PlayniteApi.Database.Games.ToList())
            {
                try
                {
                    if (game == null || !settings.GetHelixSrForGame(game.Id)) continue;
                    var targetFolder = ResolveTargetFolder(game);
                    if (string.IsNullOrWhiteSpace(targetFolder) || UpscalerDetector.IsInjectorInternalPath(targetFolder)) continue;
                    var folder = Path.Combine(targetFolder, "HelixSR");
                    if (Directory.Exists(folder)) folders.Add(folder);
                }
                catch { }
            }
            return folders;
        }

        /// <summary>
        /// Pushes the saved HelixSR DLSS model (E / K) into every game that already has HelixSR enabled.
        /// Called when global settings are saved so changing the dropdown actually takes effect.
        /// </summary>
        internal void RefreshHelixSrDlssModelGames()
        {
            try
            {
                List<Game> games;
                try { games = PlayniteApi.Database.Games.ToList(); }
                catch { return; }

                foreach (var game in games)
                {
                    try
                    {
                        if (game == null || !settings.GetHelixSrForGame(game.Id)) continue;
                        var targetFolder = ResolveTargetFolder(game);
                        if (string.IsNullOrWhiteSpace(targetFolder)) continue;
                        if (UpscalerDetector.IsInjectorInternalPath(targetFolder)) continue;
                        if (!Directory.Exists(Path.Combine(targetFolder, "HelixSR"))) continue;
                        HelixSrToggler.ApplyDlssModel(targetFolder, settings.GetHelixSrDlssModel(game.Id), settings.HelixSrFolder);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private string GetEffectiveHelixSrDlssModel(Guid gameId, string targetFolder)
        {
            if (!settings.HasHelixSrDlssModelOverride(gameId) &&
                HelixSrToggler.TryGetDlssModel(targetFolder, out var configuredModel))
                return configuredModel;
            return settings.GetHelixSrDlssModel(gameId);
        }

        /// <summary>Per-game "Force FSR 4 INT8 over HelixSR" (HelixSR Scaler build): saves it and applies it to the injected game.</summary>
        internal void SetForceFsr4Int8OverHelixSrForGame(Game game, bool enable)
        {
            if (game == null) return;
            settings.SetForceFsr4Int8OverHelixSrForGame(game.Id, enable);
            try
            {
                var targetFolder = ResolveTargetFolder(game);
                if (string.IsNullOrWhiteSpace(targetFolder)) return;
                var ini = Path.Combine(targetFolder, "OptiScaler.ini");
                if (!File.Exists(ini) || !HelixSrToggler.IsScalerMode(targetFolder)) return;
                HelixSrToggler.ApplyFsr4Int8Priority(targetFolder, ini, enable, settings.Fsr4Int8DllFolder, null, SavedFsr4ModeOwnsDll(game));
            }
            catch { }
        }

        /// <summary>True when the game's saved FSR 4 mode is one that manages its own DLL (anything but Off / FSR 4.0.2d).</summary>
        private bool SavedFsr4ModeOwnsDll(Game game)
        {
            var mode = settings.GetFsr4ModeForGame(game.Id);
            return !string.IsNullOrWhiteSpace(mode)
                && !string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(mode, "FSR 4.0.2d", StringComparison.OrdinalIgnoreCase);
        }

        private const string UseGlobalDefaultLabel = "(use global default)";

        private void SetProxyOverrideForGame(Game game)
        {
            var options = new List<GenericItemOption>
            {
                new GenericItemOption(UseGlobalDefaultLabel, $"Currently: {settings.ProxyDllName}")
            };
            options.AddRange(settings.AvailableProxyNames.Select(n => new GenericItemOption(n, "Proxy DLL")));

            var current = settings.GetProxyOverride(game.Id);

            var selected = PlayniteApi.Dialogs.ChooseItemWithSearch(
                options,
                a => options.Where(o => o.Name.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0).ToList(),
                current ?? string.Empty,
                $"Proxy DLL override for '{game.Name}'");

            if (selected == null)
            {
                return; // dialog cancelled
            }

            SetProxyDllForGame(game, selected.Name, showDialogs: true);
        }

        internal bool SetProxyDllForGame(Game game, string selection, bool showDialogs)
        {
            if (game == null || string.IsNullOrWhiteSpace(selection)) return false;
            var useGlobal = string.Equals(selection, UseGlobalDefaultLabel, StringComparison.OrdinalIgnoreCase);
            var proxy = useGlobal ? settings.ProxyDllName : selection;
            var targetFolder = ResolveTargetFolder(game);
            if (!string.IsNullOrWhiteSpace(targetFolder))
                targetFolder = FileInjector.FindInjectedFolder(targetFolder, game.InstallDirectory) ?? targetFolder;

            string message;
            if (!string.IsNullOrWhiteSpace(targetFolder) && FileInjector.FolderLooksInjected(targetFolder))
            {
                if (game.IsRunning || game.IsLaunching)
                {
                    if (showDialogs)
                        ShowPopupErrorMessage("Close the game before changing its proxy DLL. The setting was not changed.", "OptiScaler Manager");
                    return false;
                }

                var changed = FileInjector.ChangeProxy(targetFolder, proxy);
                if (!changed.Success)
                {
                    if (showDialogs)
                        ShowPopupErrorMessage(changed.Message, "OptiScaler Manager");
                    return false;
                }
                message = changed.Message;
            }
            else
            {
                message = useGlobal
                    ? $"'{game.Name}' will use the global default proxy DLL ({settings.ProxyDllName}) on its next injection."
                    : $"'{game.Name}' will use '{proxy}' on its next injection.";
            }

            settings.SetProxyOverride(game.Id, useGlobal ? null : proxy);
            if (showDialogs)
                ShowPopupMessage(message, "OptiScaler Manager");
            return true;
        }

        private string ResolveProxyDllName(Game game)
        {
            return settings.GetProxyOverride(game.Id) ?? settings.ProxyDllName;
        }

        // Preserve per-game choices and an existing tracked Opti proxy during updates;
        // silently leaving both old and new proxies would load OptiScaler twice.
        private string ResolveProxyDllNameForInjection(Game game, string targetFolder)
        {
            var explicitProxy = settings.GetProxyOverride(game.Id);
            if (!string.IsNullOrWhiteSpace(explicitProxy)) return explicitProxy;
            var existing = FileInjector.FindTrackedProxy(targetFolder);
            if (!string.IsNullOrWhiteSpace(existing)) return existing;
            var request = CaptureMenuFolderRequest(game);
            return VulkanProxyDetector.IsVulkanOrDxvk(targetFolder, request.SelectedExe, request.KnownExe)
                ? "winmm.dll" : settings.ProxyDllName;
        }

        private string GetOptiScalerSourceFolder(Game game)
        {
            return game == null ? settings.GetOptiScalerBuildFolder(settings.OptiScalerDownloadChannel) : settings.GetOptiScalerFolderForGame(game.Id);
        }

        internal bool SwitchOptiScalerChannelForGame(Game game, string channel, bool showDialogs)
        {
            if (game == null) return false;
            var sourceFolder = settings.GetOptiScalerBuildFolder(channel);
            if (string.Equals(channel, "helixsr", StringComparison.OrdinalIgnoreCase) && !settings.IsHelixSrScalerInstalled)
            {
                if (showDialogs)
                    ShowPopupErrorMessage("The HelixSR Scaler comes with HelixSR. Install or update HelixSR in Global settings first, so its setup can build the upscaler.", "OptiScaler Manager");
                return false;
            }
            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder) ||
                string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(sourceFolder, "OptiScaler.dll")))
            {
                if (showDialogs)
                    ShowPopupErrorMessage($"The {channel} OptiScaler build is not installed yet. Install it from Global settings > Downloads first.", "OptiScaler Manager");
                return false;
            }

            var targetFolder = ResolveTargetFolder(game);
            if (string.IsNullOrWhiteSpace(targetFolder)) return false;
            if (!File.Exists(Path.Combine(targetFolder, "OptiScaler.ini")))
            {
                if (showDialogs) ShowPopupMessage("OptiScaler is not injected in this game yet. The selected version will be used on the next injection.", "OptiScaler Manager");
                return true;
            }
            if (game.IsRunning || game.IsLaunching)
            {
                if (showDialogs)
                    ShowPopupErrorMessage("Close the game before changing OptiScaler builds. The selected version was not changed.", "OptiScaler Manager");
                return false;
            }

            try
            {
                var toHelixSrChannel = string.Equals(channel, "helixsr", StringComparison.OrdinalIgnoreCase);
                var fromHelixSrChannel = string.Equals(
                    settings.GetOptiScalerChannelForGame(game.Id), "helixsr", StringComparison.OrdinalIgnoreCase);
                // HelixSR is part of the HelixSR Scaler build. Do not carry that build's implicit
                // per-game HelixSR state into Stable/Nightly/Discord; opening the settings UI can
                // persist the active scaler state as an override. Preserve the separate add-on only
                // when switching between non-HelixSR builds and it is actually enabled there.
                var keepHelixSr = toHelixSrChannel ||
                    (!fromHelixSrChannel && settings.GetHelixSrForGame(game.Id));

                if (!keepHelixSr && HelixSrToggler.IsScalerMode(targetFolder))
                {
                    HelixSrToggler.SetEnabled(settings.HelixSrFolder, targetFolder, false);
                }

                // The ini is removed below, so remember the game's ReShade on/off choice and put it back afterwards.
                var reshadeBeforeSwitch = ReshadeToggler.GetState(targetFolder);

                // A different OptiScaler build must not inherit the old build's OptiScaler.ini: delete it along
                // with the old payload so the new build seeds its own ini and the saved FSR 4 mode is re-applied on top.
                var proxy = ResolveProxyDllNameForInjection(game, targetFolder);
                var proxyProblem = FileInjector.ValidateWinmmTarget(targetFolder, proxy);
                if (proxyProblem != null) { if (showDialogs) ShowPopupErrorMessage(proxyProblem, "OptiScaler Manager"); return false; }
                var removal = FileInjector.Remove(targetFolder, proxy);
                if (!removal.Success)
                {
                    if (showDialogs)
                        ShowPopupErrorMessage(
                            "The previous OptiScaler build could not be fully removed, so the new build was not installed.\n\n" + removal.Message,
                            "OptiScaler Manager");
                    return false;
                }
                var result = FileInjector.Inject(
                    sourceFolder, targetFolder, proxy,
                    settings.GetEffectiveEnableFakeNvapi(channel), settings.GetEffectiveForceDisableReflex(channel), settings.EnableReshadeByDefault,
                    IsDefaultFsr4Mode(Fsr4Int8Toggler.ModeNative), IsDefaultFsr4Mode("FSR 4.0.2d"),
                    settings.DefaultUpscaler, settings.OverrideSharpnessByDefault, settings.SharpnessValue,
                    settings.Fsr4Int8DllFolder, settings.DisableSplashByDefault,
                    settings.MenuShortcutKey, settings.FpsShortcutKey, settings.FgShortcutKey,
                    settings.EnableFrameGenByDefault, settings.FgInput, settings.FgOutput,
                    settings.FgNvngxReplacement, keepHelixSr, settings.HelixSrFolder, settings.GetForceFsr4Int8OverHelixSr(game.Id));
                string fsr412Problem = null;
                if (result.Success)
                {
                    // The prior HelixSR Scaler channel supplied HelixSR implicitly. Clear the
                    // stale add-on override after a successful switch so later reinjections do not
                    // silently recreate HelixSR\ in a non-HelixSR build.
                    if (fromHelixSrChannel && !toHelixSrChannel)
                        settings.SetHelixSrForGame(game.Id, false);

                    if (reshadeBeforeSwitch != ReshadeState.NotFound)
                        ReshadeToggler.SetEnabled(targetFolder, reshadeBeforeSwitch == ReshadeState.Enabled);

                    var mode = settings.GetFsr4ModeForGame(game.Id);
                    if (string.Equals(mode, Fsr4Int8Toggler.ModeNative, StringComparison.OrdinalIgnoreCase)) SetFsr4NativeForGame(game, true);
                    else if (string.Equals(mode, "FSR 4.1", StringComparison.OrdinalIgnoreCase)) SetFsr41ForGame(game, true);
                    else if (string.Equals(mode, "Lossy FSR 4.1", StringComparison.OrdinalIgnoreCase)) SetFsr41LossyForGame(game, true);
                    else if (string.Equals(mode, "FSR 4.0.2d", StringComparison.OrdinalIgnoreCase)) SetFsr4Int8ForGame(game, true);
                    else if (string.Equals(mode, "FSR 4.1.1b", StringComparison.OrdinalIgnoreCase)) ToggleFsr4XyzForGame(game, true, showDialogs: false);
                    else if (Fsr4ShaderOverrideToggler.VariantForMode(mode) != null) ToggleFsr4ShaderOverrideForGame(game, true, showDialogs: false, variant: Fsr4ShaderOverrideToggler.VariantForMode(mode));
                    else if (Fsr412Toggler.ModelForMode(mode) != null) fsr412Problem = SetFsr412ForGame(game, Fsr412Toggler.ModelForMode(mode), true, showDialogs: false);
                    else if (mode == DittoSrToggler.Mode) fsr412Problem = SetDittoSrForGame(game, true, showDialogs: false);
                    else if (HlxFsr4Toggler.IsMode(mode)) fsr412Problem = SetHlxFsr4ForGame(game, true, showDialogs: false, full: HlxFsr4Toggler.IsFullMode(mode));
                    else if (settings.FindCustomFsr4Dll(mode) != null) SetCustomFsr4ForGame(game, mode, true);
                }

                if (showDialogs)
                {
                    if (result.Success) ShowPopupMessage($"Switched {game.Name} to OptiScaler {channel}. The previous OptiScaler files and OptiScaler.ini were removed first, so the new build starts with its own default ini." + (fsr412Problem != null ? "\n\nThe saved FSR 4 mode could not be re-applied: " + fsr412Problem : string.Empty), "OptiScaler Manager");
                    else ShowPopupErrorMessage(result.Message, "OptiScaler Manager");
                }
                return result.Success;
            }
            catch (Exception ex)
            {
                if (showDialogs) ShowPopupErrorMessage(ex.Message, "OptiScaler Manager");
                return false;
            }
        }

        /// <summary>Re-injects a game from whatever source it currently resolves to (stock build or HelixSR Scaler).</summary>
        private InjectionResult ReinjectGame(Game game, string targetFolder)
        {
            var proxy = ResolveProxyDllNameForInjection(game, targetFolder);
            var proxyProblem = FileInjector.ValidateWinmmTarget(targetFolder, proxy);
            if (proxyProblem != null) return new InjectionResult { Success = false, Message = proxyProblem };
            FileInjector.PrepareForChannelSwitch(targetFolder);
            var reinjected = FileInjector.Inject(
                GetOptiScalerSourceFolder(game), targetFolder, proxy,
                settings.GetEffectiveEnableFakeNvapi(settings.GetOptiScalerChannelForGame(game.Id)), settings.GetEffectiveForceDisableReflex(settings.GetOptiScalerChannelForGame(game.Id)), settings.EnableReshadeByDefault,
                IsDefaultFsr4Mode(Fsr4Int8Toggler.ModeNative), IsDefaultFsr4Mode("FSR 4.0.2d"),
                settings.DefaultUpscaler, settings.OverrideSharpnessByDefault, settings.SharpnessValue,
                settings.Fsr4Int8DllFolder, settings.DisableSplashByDefault,
                settings.MenuShortcutKey, settings.FpsShortcutKey, settings.FgShortcutKey,
                settings.EnableFrameGenByDefault, settings.FgInput, settings.FgOutput,
                settings.FgNvngxReplacement, settings.GetHelixSrForGame(game.Id), settings.HelixSrFolder, settings.GetForceFsr4Int8OverHelixSr(game.Id));
            if (reinjected.Success) ApplyAnrFgAfterInject(game, targetFolder, reinjected);
            return reinjected;
        }

        private void ReapplySavedFsr4Mode(Game game)
        {
            var mode = settings.GetFsr4ModeForGame(game.Id);
            if (string.IsNullOrWhiteSpace(mode) || string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase)) return;
            if (string.Equals(mode, Fsr4Int8Toggler.ModeNative, StringComparison.OrdinalIgnoreCase)) SetFsr4NativeForGame(game, true);
            else if (string.Equals(mode, "FSR 4.1", StringComparison.OrdinalIgnoreCase)) SetFsr41ForGame(game, true);
            else if (string.Equals(mode, "Lossy FSR 4.1", StringComparison.OrdinalIgnoreCase)) SetFsr41LossyForGame(game, true);
            else if (string.Equals(mode, "FSR 4.0.2d", StringComparison.OrdinalIgnoreCase)) SetFsr4Int8ForGame(game, true);
            else if (string.Equals(mode, "FSR 4.1.1b", StringComparison.OrdinalIgnoreCase)) ToggleFsr4XyzForGame(game, true, showDialogs: false);
            else if (Fsr4ShaderOverrideToggler.VariantForMode(mode) != null) ToggleFsr4ShaderOverrideForGame(game, true, showDialogs: false, variant: Fsr4ShaderOverrideToggler.VariantForMode(mode));
            else if (Fsr412Toggler.ModelForMode(mode) != null) SetFsr412ForGame(game, Fsr412Toggler.ModelForMode(mode), true, showDialogs: false);
            else if (mode == DittoSrToggler.Mode) SetDittoSrForGame(game, true, showDialogs: false);
            else if (HlxFsr4Toggler.IsMode(mode)) SetHlxFsr4ForGame(game, true, showDialogs: false, full: HlxFsr4Toggler.IsFullMode(mode));
            else if (settings.FindCustomFsr4Dll(mode) != null) SetCustomFsr4ForGame(game, mode, true);
        }

        private void TryAutoInject(Game game)
        {
            if (game == null || !IsPcGame(game) || !IsGameInstalledOnDisk(game))
            {
                return;
            }

            if (settings.IsAutoInjectOptedOut(game.Id))
            {
                logger.Info($"OptiScalerInjector: auto-inject skipped for '{game.Name}' — user removed OptiScaler (opt-out until manual inject).");
                return;
            }

            if (!settings.VerifySettings(out var errors, settings.GetHelixSrForGame(game.Id)))
            {
                var msg = "OptiScalerInjector: settings invalid, skipping auto-inject. " +
                          string.Join(" ", errors);
                logger.Warn(msg);
                try
                {
                    Notify(
                        "optiscaler_settings_invalid",
                        "OptiScaler Manager: auto-inject skipped — " + string.Join(" ", errors),
                        NotificationType.Error,
                        settings.NotifyAutoInjectProblems);
                }
                catch { }
                return;
            }

            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                logger.Warn($"OptiScalerInjector: no unambiguous executable folder for '{game.Name}', skip auto-inject.");
                return;
            }

            // An older version may have injected into a different folder (e.g. ngx).
            // Never silently create a second installation or migrate/delete old files.
            var installRoot = !string.IsNullOrWhiteSpace(game.InstallDirectory) && Directory.Exists(game.InstallDirectory)
                ? game.InstallDirectory : targetFolder;
            var skipReason = OnlineGameGuard.SkipReason(game, targetFolder);
            if (skipReason != null)
            {
                logger.Info($"OptiScalerInjector: auto-inject skipped for '{game.Name}' — {skipReason}.");
                return;
            }
            if (UpscalerDetector.HasExistingInjectionInTree(installRoot))
            {
                logger.Info($"OptiScalerInjector: auto-inject skipped for '{game.Name}' — existing injection or incomplete scan.");
                return;
            }

            // Auto-inject is only for genuinely new installs.  Database add/update
            // events can also fire for games that already have OptiScaler (metadata
            // refreshes, manual action edits, library resyncs, etc.).  Reinjecting here
            // can try to overwrite DLLs that the running game already has loaded.
            var existingIni = Path.Combine(targetFolder, "OptiScaler.ini");
            if (File.Exists(existingIni))
            {
                logger.Info($"OptiScalerInjector: auto-inject skipped for '{game.Name}' — OptiScaler is already installed in '{targetFolder}'.");
                return;
            }

            // Only auto-inject into games that actually ship DLSS / FSR / XeSS.
            var detected = UpscalerDetector.DetectForGame(game.InstallDirectory, targetFolder);
            if (detected.Count == 0)
            {
                logger.Info($"OptiScalerInjector: auto-inject skipped for '{game.Name}' — no DLSS/FSR/XeSS support detected in '{targetFolder}'.");
                return;
            }

            var freshInstall = true;

            var result = FileInjector.Inject(
                GetOptiScalerSourceFolder(game), targetFolder, ResolveProxyDllNameForInjection(game, targetFolder),
                settings.GetEffectiveEnableFakeNvapi(settings.GetOptiScalerChannelForGame(game.Id)), settings.GetEffectiveForceDisableReflex(settings.GetOptiScalerChannelForGame(game.Id)), settings.EnableReshadeByDefault,
                IsDefaultFsr4Mode(Fsr4Int8Toggler.ModeNative), IsDefaultFsr4Mode("FSR 4.0.2d"),
                settings.DefaultUpscaler, settings.OverrideSharpnessByDefault, settings.SharpnessValue,
                settings.Fsr4Int8DllFolder, settings.DisableSplashByDefault,
                settings.MenuShortcutKey, settings.FpsShortcutKey, settings.FgShortcutKey,
                settings.EnableFrameGenByDefault, settings.FgInput, settings.FgOutput,
                settings.FgNvngxReplacement, settings.GetHelixSrForGame(game.Id), settings.HelixSrFolder, settings.GetForceFsr4Int8OverHelixSr(game.Id));

            if (result.Success) ApplyAnrFgAfterInject(game, targetFolder, result);

            if (result.Success && freshInstall)
            {
                ApplyDefaultFsr4ModeForFreshInstall(game);
                ApplyLatencyDefaultsForFreshInstall(targetFolder);
            }

            logger.Info(
                $"OptiScalerInjector: auto-inject for '{game.Name}' " +
                $"(detected: {(detected.Count == 0 ? "none" : string.Join(", ", detected))}) " +
                $"-> {result.Message}");

            try
            {
                Notify(
                    "optiscaler_autoinject_" + game.Id,
                    result.Success
                        ? $"OptiScaler injected into '{game.Name}'."
                        : $"OptiScaler auto-inject for '{game.Name}': {result.Message}",
                    result.Success ? NotificationType.Info : NotificationType.Error,
                    result.Success ? settings.NotifyAutoInjectSuccess : settings.NotifyAutoInjectProblems);
            }
            catch { }
        }

        internal void PublishUpdateNotifications(ManagedUpdateReport report)
        {
            ShowUpdateNotifications(report);
        }

        /// <summary>Removes every "has got an update" notification (used after Update all).</summary>
        internal void ClearUpdateNotifications(bool preserveHelixSr = false)
        {
            RemoveNotification("optiscaler-injector-update-optiscaler");
            if (!preserveHelixSr)
                RemoveNotification("optiscaler-injector-update-helixsr");
            RemoveNotification("optiscaler-injector-update-anrfg");
            RemoveNotification("optiscaler-injector-update-cyboman");
            RemoveNotification("optiscaler-injector-managed-updates");
        }

        internal void ClearPopupNotifications()
        {
            ClearUpdateNotifications();
            RemoveNotification("optiscaler-injector-autoupdate-incomplete");
            RemoveNotification("optiscaler-injector-autoupdate");
            RemoveNotification("optiscaler-injector-autoupdate-failed");
            RemoveNotification("optiscaler-injector-game-refresh");
            try
            {
                foreach (var game in PlayniteApi.Database.Games)
                    if (game != null) RemoveNotification("optiscaler_autoinject_" + game.Id);
            }
            catch { }
        }

        /// <summary>Adds a Playnite notification when the matching toggle is on; never throws.</summary>
        private void Notify(string id, string text, NotificationType type, bool enabled)
        {
            if (!enabled || !settings.ShowPopups) return;
            try { PlayniteApi.Notifications.Add(id, text, type); }
            catch { /* notifications are optional */ }
        }

        private void RemoveNotification(string id)
        {
            try { PlayniteApi.Notifications.Remove(id); }
            catch { }
        }

        /// <summary>Update alerts have their own per-component switches, independent of general popups.</summary>
        private void NotifyUpdate(string id, string text, bool enabled)
        {
            if (!enabled) return;
            try { PlayniteApi.Notifications.Add(new NotificationMessage(id, text, NotificationType.Info, OpenUpdatesSection)); }
            catch { /* notifications are optional */ }
        }

        /// <summary>
        /// One short notification per component, e.g. "HelixSR has got an update." A component
        /// that is up to date has its old notification cleared. Each kind can be turned off
        /// in the Notifications section of the settings.
        /// </summary>
        private void ShowUpdateNotifications(ManagedUpdateReport report)
        {
            if (report == null) return;

            void Show(string id, bool hasUpdate, bool enabled, string name)
            {
                if (hasUpdate && enabled)
                    NotifyUpdate(id, name + " has got an update.", enabled);
                else
                    RemoveNotification(id);
            }

            Show("optiscaler-injector-update-optiscaler", report.OptiScalerHasUpdate, settings.NotifyOptiScalerUpdate, "OptiScaler");
            Show("optiscaler-injector-update-helixsr", report.HelixSrHasUpdate, settings.NotifyHelixSrUpdate, "HelixSR");
            Show("optiscaler-injector-update-anrfg", report.AnrFgHasUpdate, settings.NotifyAnrFgUpdate, "ANR FG");
            Show("optiscaler-injector-update-cyboman", report.CybomanHasUpdate, settings.NotifyFsrDllUpdates, "FSR 4.1.1 shader overrides");
            RemoveNotification("optiscaler-injector-managed-updates");
        }

        private void ApplyLatencyDefaultsForFreshInstall(string targetFolder)
        {
            LatencySettings.ApplyDefaults(targetFolder, settings.LatencyFpsLimit, settings.LatencyInput,
                settings.LatencyOutput, settings.LatencyForceState, settings.LatencyOverrideVsync,
                settings.LatencyForceVsync, settings.LatencySyncInterval);
        }

        private bool IsDefaultFsr4Mode(string mode)
        {
            return string.Equals(settings.Fsr4DefaultMode, mode, StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyDefaultFsr4ModeForFreshInstall(Game game)
        {
            if (game == null) return;

            // Per-game override wins; otherwise the global FSR 4 default mode.
            var mode = settings.GetFsr4ModeForGame(game.Id);
            if (string.IsNullOrWhiteSpace(mode) ||
                string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // HelixSR DLSS mode on a non-HelixSR Opti build: enable the HelixSR add-on.
            if (string.Equals(mode, GameSettingsViewModel.HelixSrDlssMode, StringComparison.OrdinalIgnoreCase))
            {
                ToggleHelixSrForGame(game, true, showDialogs: false);
                return;
            }

            // HelixSR Scaler path: with "Force FSR 4 INT8 over HelixSR" off, the first inject
            // must stay on HelixSR's own DLSS backend. Applying a global FSR 4 default here
            // was flipping brand-new installs to HLX FSR 4 / INT8 even when every Force
            // toggle was off. User can still pick an FSR 4 mode later from the per-game menu.
            if (settings.GetHelixSrForGame(game.Id) &&
                !settings.GetForceFsr4Int8OverHelixSr(game.Id))
            {
                logger.Info(
                    $"OptiScalerInjector: skipped applying FSR 4 default '{mode}' on first inject for '{game.Name}' " +
                    "(HelixSR is on and Force FSR 4 INT8 over HelixSR is off).");
                return;
            }

            var cybomanVariant = Fsr4ShaderOverrideToggler.VariantForMode(mode);
            if (cybomanVariant != null)
            {
                ToggleFsr4ShaderOverrideForGame(game, true, showDialogs: false, variant: cybomanVariant);
                return;
            }
            switch (mode)
            {
                case Fsr4Int8Toggler.ModeNative:
                    SetFsr4NativeForGame(game, true);
                    break;
                case "Lossy FSR 4.1":
                    SetFsr41LossyForGame(game, true);
                    break;
                case "FSR 4.1.1b":
                    ToggleFsr4XyzForGame(game, true, showDialogs: false);
                    break;
                case Fsr4ShaderOverrideToggler.ModeExact:
                case Fsr4ShaderOverrideToggler.ModeLossy:
                case Fsr4ShaderOverrideToggler.ModeLiteExact:
                case Fsr4ShaderOverrideToggler.ModeLiteLossy:
                    ToggleFsr4ShaderOverrideForGame(game, true, showDialogs: false, variant: Fsr4ShaderOverrideToggler.VariantForMode(mode));
                    break;
                case Fsr412Toggler.ModeRdna2:
                    SetFsr412ForGame(game, Fsr412Toggler.ModelRdna2, true, showDialogs: false);
                    break;
                case Fsr412Toggler.ModeLite:
                    SetFsr412ForGame(game, Fsr412Toggler.ModelLite, true, showDialogs: false);
                    break;
                case DittoSrToggler.Mode:
                    SetDittoSrForGame(game, true, showDialogs: false);
                    break;
                case HlxFsr4Toggler.Mode:
                    SetHlxFsr4ForGame(game, true, showDialogs: false, full: false);
                    break;
                case HlxFsr4Toggler.ModeFull:
                    SetHlxFsr4ForGame(game, true, showDialogs: false, full: true);
                    break;
                default:
                    if (settings.FindCustomFsr4Dll(mode) != null)
                        SetCustomFsr4ForGame(game, mode, true);
                    break;
            }
        }

        internal string RemoveHelixSrInstalledGames()
        {
            var disabled = 0;
            var failed = 0;
            var failures = new List<string>();
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var game in PlayniteApi.Database.Games.ToList())
            {
                if (game == null || !settings.GetHelixSrForGame(game.Id))
                    continue;

                try
                {
                    var targetFolder = ResolveTargetFolder(game);
                    if (!string.IsNullOrWhiteSpace(targetFolder) && File.Exists(Path.Combine(targetFolder, "OptiScaler.ini")))
                    {
                        var normalized = Path.GetFullPath(targetFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        if (seenTargets.Add(normalized))
                        {
                            var result = HelixSrToggler.SetEnabled(settings.HelixSrFolder, targetFolder, false);
                            if (!result.Success)
                            {
                                failed++;
                                failures.Add($"{game.Name}: {result.Message}");
                            }
                            else
                            {
                                // HelixSR games ran on the Scaler: put the regular OptiScaler build back.
                                settings.SetHelixSrForGame(game.Id, false);
                                var back = ReinjectGame(game, targetFolder);
                                if (!back.Success)
                                {
                                    failed++;
                                    failures.Add($"{game.Name}: {back.Message}");
                                }
                                else
                                {
                                    disabled++;
                                }
                            }
                        }
                    }

                    // Clear the per-game enabled state even when the game is currently unavailable.
                    settings.SetHelixSrForGame(game.Id, false);
                }
                catch (Exception ex)
                {
                    failed++;
                    failures.Add($"{game.Name}: {ex.Message}");
                    settings.SetHelixSrForGame(game.Id, false);
                }
            }

            // A global default would otherwise turn HelixSR back on for games without overrides.
            settings.EnableHelixSrByDefault = false;
            if (string.Equals(settings.OptiScalerDownloadChannel, "helixsr", StringComparison.OrdinalIgnoreCase))
                settings.OptiScalerDownloadChannel = "stable";
            settings.Persist();

            var summary = disabled > 0
                ? $"Disabled HelixSR in {disabled} installed game(s)."
                : "No installed games required a HelixSR runtime removal.";
            if (failed > 0) summary += $" {failed} game(s) could not be fully restored.";
            if (failures.Count > 0)
                summary += "\n\n" + string.Join("\n", failures.Take(8)) + (failures.Count > 8 ? $"\n…and {failures.Count - 8} more." : string.Empty);
            return summary;
        }

        /// <summary>One line per action for the settings page's live activity log.</summary>
        public static event Action<string> ActivityReported;

        internal static void ReportActivity(string text)
        {
            try { ActivityReported?.Invoke(text); } catch { }
        }

        internal string UpdateHelixSrInstalledGames()
        {
            if (string.IsNullOrWhiteSpace(settings.HelixSrFolder) || !Directory.Exists(settings.HelixSrFolder))
                throw new InvalidOperationException("HelixSR files folder is not configured or does not exist.");

            // Vulkan kernels switched off stay off after an update or rebuild.
            if (HelixSrVulkan.RememberedOff(settings.HelixSrFolder))
                HelixSrVulkan.Set(new[] { settings.HelixSrFolder, settings.HelixSrScalerFolder }, false, new List<string>());

            var updated = 0;
            var failed = 0;
            var found = 0;
            var skippedDuplicates = 0;
            var failures = new List<string>();
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var game in PlayniteApi.Database.Games.ToList())
            {
                if (game == null || !settings.GetHelixSrForGame(game.Id))
                    continue;

                string targetFolder;
                try
                {
                    targetFolder = ResolveTargetFolder(game);
                }
                catch (Exception ex)
                {
                    logger.Warn($"OptiScalerInjector: could not resolve HelixSR target for '{game?.Name}': {ex.Message}");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(targetFolder) || !File.Exists(Path.Combine(targetFolder, "OptiScaler.ini")))
                    continue;

                var normalizedTarget = Path.GetFullPath(targetFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!seenTargets.Add(normalizedTarget))
                {
                    skippedDuplicates++;
                    continue;
                }

                found++;
                ReportActivity($"Updating HelixSR in {game.Name}…");
                try
                {
                    // Refresh only HelixSR's runtime/configuration. Do not reinject or replace
                    // the selected Stable/Nightly/Discord OptiScaler payload for a HelixSR update.
                    var result = ReinjectGame(game, targetFolder);
                    if (!result.Success)
                    {
                        failed++;
                        failures.Add($"{game.Name}: {result.Message}");
                        continue;
                    }

                    // Reapply the saved FSR mode so HelixSR 1.7+'s my-fsr payload survives
                    // a runtime refresh without touching the OptiScaler build itself.
                    var savedFsrMode = settings.GetFsr4ModeForGame(game.Id);
                    if (!string.Equals(savedFsrMode, "Off", StringComparison.OrdinalIgnoreCase))
                    {
                        if (settings.FindCustomFsr4Dll(savedFsrMode) != null)
                            SetCustomFsr4ForGame(game, savedFsrMode, true);
                        else if (string.Equals(savedFsrMode, Fsr4Int8Toggler.ModeNative, StringComparison.OrdinalIgnoreCase))
                            SetFsr4NativeForGame(game, true);
                        else if (string.Equals(savedFsrMode, "FSR 4.0.2d", StringComparison.OrdinalIgnoreCase))
                            SetFsr4Int8ForGame(game, true);
                        else if (string.Equals(savedFsrMode, "FSR 4.1.1b", StringComparison.OrdinalIgnoreCase))
                            ToggleFsr4XyzForGame(game, true, showDialogs: false);
                        else if (Fsr4ShaderOverrideToggler.VariantForMode(savedFsrMode) != null)
                            ToggleFsr4ShaderOverrideForGame(game, true, showDialogs: false, variant: Fsr4ShaderOverrideToggler.VariantForMode(savedFsrMode));
                        else if (Fsr412Toggler.ModelForMode(savedFsrMode) != null)
                            SetFsr412ForGame(game, Fsr412Toggler.ModelForMode(savedFsrMode), true, showDialogs: false);
                        else if (savedFsrMode == DittoSrToggler.Mode)
                            SetDittoSrForGame(game, true, showDialogs: false);
                        else if (HlxFsr4Toggler.IsMode(savedFsrMode))
                            SetHlxFsr4ForGame(game, true, showDialogs: false, full: HlxFsr4Toggler.IsFullMode(savedFsrMode));
                    }

                    ReportActivity($"✓ {game.Name} updated");
                    updated++;
                }
                catch (Exception ex)
                {
                    failed++;
                    failures.Add($"{game.Name}: {ex.Message}");
                    ReportActivity($"✗ {game.Name} failed: {ex.Message}");
                    logger.Error(ex, $"OptiScalerInjector: HelixSR-only refresh failed for '{game.Name}'.");
                }
            }

            if (found == 0)
                return "No games with HelixSR enabled and OptiScaler already installed were found.";

            var summary = $"Updated HelixSR for {updated} game(s) without replacing OptiScaler DLLs.";
            if (failed > 0) summary += $" {failed} game(s) failed.";
            if (skippedDuplicates > 0) summary += $" Skipped {skippedDuplicates} duplicate game path(s).";
            if (failures.Count > 0)
                summary += "\n\n" + string.Join("\n", failures.Take(8)) + (failures.Count > 8 ? $"\n…and {failures.Count - 8} more." : string.Empty);
            return summary;
        }

        /// <summary>
        /// Writes the global Latency &amp; FPS values into the OptiScaler.ini of every game that already
        /// has OptiScaler installed (including options set back to auto). Nothing else is touched.
        /// </summary>
        internal string ApplyLatencyDefaultsToInstalledGames()
        {
            var applied = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var game in PlayniteApi.Database.Games.ToList())
            {
                string targetFolder;
                try { targetFolder = ResolveTargetFolder(game); }
                catch { continue; }

                if (string.IsNullOrWhiteSpace(targetFolder) ||
                    !File.Exists(Path.Combine(targetFolder, "OptiScaler.ini")))
                    continue;

                var normalized = Path.GetFullPath(targetFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!seen.Add(normalized)) continue;

                LatencySettings.ApplyDefaults(targetFolder, settings.LatencyFpsLimit, settings.LatencyInput,
                    settings.LatencyOutput, settings.LatencyForceState, settings.LatencyOverrideVsync,
                    settings.LatencyForceVsync, settings.LatencySyncInterval, writeAutoValues: true);
                applied++;
            }

            return applied == 0
                ? "No games with OptiScaler already installed were found."
                : $"Applied the Latency & FPS values to {applied} installed game(s). Restart running games to pick them up.";
        }

        /// <param name="channelFilter">
        /// When set, only games whose effective OptiScaler channel matches this value are refreshed.
        /// Used after installing a specific build so a Nightly download does not rewrite games still on Stable.
        /// </param>
        internal string UpdateInstalledGames(string channelFilter = null, Guid? gameIdFilter = null, Action<bool> onComplete = null)
        {
            if (string.IsNullOrWhiteSpace(settings.OptiScalerFolder) || !Directory.Exists(settings.OptiScalerFolder))
                throw new InvalidOperationException("OptiScaler files folder is not configured or does not exist.");

            var filter = string.IsNullOrWhiteSpace(channelFilter) ? null : channelFilter.Trim().ToLowerInvariant();
            var updated = 0;
            var failed = 0;
            var found = 0;
            var skippedDuplicates = 0;
            var failures = new List<string>();
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var game in PlayniteApi.Database.Games.ToList())
            {
                if (game == null || (gameIdFilter.HasValue && game.Id != gameIdFilter.Value)) continue;
                if (gameIdFilter.HasValue && PlayniteApi.Database.Games.Any(g => g != null && (g.IsRunning || g.IsLaunching)))
                {
                    onComplete?.Invoke(false);
                    return "Game refresh deferred while a game is running or launching.";
                }
                if (filter != null)
                {
                    var gameChannel = settings.GetOptiScalerChannelForGame(game.Id);
                    if (!string.Equals(gameChannel, filter, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                string targetFolder;
                try
                {
                    targetFolder = ResolveTargetFolder(game);
                }
                catch (Exception ex)
                {
                    logger.Warn($"OptiScalerInjector: could not resolve target for '{game?.Name}': {ex.Message}");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(targetFolder) ||
                    !File.Exists(Path.Combine(targetFolder, "OptiScaler.ini")))
                    continue;

                var normalizedTarget = Path.GetFullPath(targetFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!seenTargets.Add(normalizedTarget))
                {
                    skippedDuplicates++;
                    continue;
                }

                found++;
                ReportActivity($"Updating OptiScaler files in {game.Name}…");

                // Snapshot per-game binary-backed choices before refreshing the payload.
                // A package update must not silently turn a custom FSR build or disabled
                // ReShade back into the stock/default state.
                var reshadeState = ReshadeToggler.GetState(targetFolder);
                var fsrModelState = Fsr4Int8Toggler.GetModelState(targetFolder);
                var fsr4XyzEnabled = Fsr4XyzToggler.GetState(targetFolder);
                var fsr4ShaderOverrideEnabled = Fsr4ShaderOverrideToggler.GetState(targetFolder);
                var fsr412Model = Fsr412Toggler.GetModel(targetFolder);
                var hlxFsr4Active = HlxFsr4Toggler.GetState(targetFolder);
                var dittoSrActive = DittoSrToggler.GetState(targetFolder);
                var fsr4ShaderOverrideVariant = Fsr4ShaderOverrideToggler.GetVariant(targetFolder);

                try
                {
                    var result = FileInjector.Inject(
                        GetOptiScalerSourceFolder(game), targetFolder, ResolveProxyDllNameForInjection(game, targetFolder),
                        settings.GetEffectiveEnableFakeNvapi(settings.GetOptiScalerChannelForGame(game.Id)), settings.GetEffectiveForceDisableReflex(settings.GetOptiScalerChannelForGame(game.Id)), settings.EnableReshadeByDefault,
                        IsDefaultFsr4Mode(Fsr4Int8Toggler.ModeNative), IsDefaultFsr4Mode("FSR 4.0.2d"),
                        settings.DefaultUpscaler, settings.OverrideSharpnessByDefault, settings.SharpnessValue,
                        settings.Fsr4Int8DllFolder, settings.DisableSplashByDefault,
                        settings.MenuShortcutKey, settings.FpsShortcutKey, settings.FgShortcutKey,
                        settings.EnableFrameGenByDefault, settings.FgInput, settings.FgOutput,
                        settings.FgNvngxReplacement, settings.GetHelixSrForGame(game.Id), settings.HelixSrFolder, settings.GetForceFsr4Int8OverHelixSr(game.Id));

                    if (!result.Success)
                    {
                        failed++;
                        failures.Add($"{game.Name}: {result.Message}");
                        continue;
                    }

                    // Restore the binary-backed per-game choices that the refreshed stock
                    // payload may have overwritten. INI settings themselves are already
                    // preserved by FileInjector.Inject on existing installations.
                    if (reshadeState != ReshadeState.NotFound)
                    {
                        ReshadeToggler.SetEnabled(targetFolder, reshadeState == ReshadeState.Enabled);
                    }

                    var savedFsrMode = settings.GetFsr4ModeForGame(game.Id);
                    if (fsr412Model != null)
                    {
                        SetFsr412ForGame(game, fsr412Model, true, showDialogs: false);
                    }
                    else if (dittoSrActive)
                    {
                        SetDittoSrForGame(game, true, showDialogs: false);
                    }
                    else if (hlxFsr4Active)
                    {
                        SetHlxFsr4ForGame(game, true, showDialogs: false,
                            full: HlxFsr4Toggler.IsFullMode(HlxFsr4Toggler.GetActiveMode(targetFolder)));
                    }
                    else if (settings.FindCustomFsr4Dll(savedFsrMode) != null)
                    {
                        SetCustomFsr4ForGame(game, savedFsrMode, true);
                    }
                    else if (fsr4XyzEnabled)
                    {
                        if (gameIdFilter.HasValue) Fsr4XyzToggler.SetEnabled(settings.Fsr4XyzFolder, targetFolder, true);
                        else ToggleFsr4XyzForGame(game, true, showDialogs: false);
                    }
                    else if (fsr4ShaderOverrideEnabled)
                    {
                        // Keep the game's own variant (exact / lossy / lossy2), not the global default.
                        if (gameIdFilter.HasValue) Fsr4ShaderOverrideToggler.SetEnabled(settings.Fsr4ShaderOverrideFolder, settings.Fsr4ShaderOverridePackage, fsr4ShaderOverrideVariant, targetFolder, true);
                        else ToggleFsr4ShaderOverrideForGame(game, true, showDialogs: false, variant: fsr4ShaderOverrideVariant);
                    }
                    else
                    {
                        switch (fsrModelState)
                        {
                            case Fsr4ModelState.Fsr41Forced:
                                if (string.Equals(savedFsrMode, Fsr4Int8Toggler.ModeNative, StringComparison.OrdinalIgnoreCase))
                                    SetFsr4NativeForGame(game, true);
                                else
                                    SetFsr41ForGame(game, true);
                                break;
                            case Fsr4ModelState.Fsr41LossyForced:
                                SetFsr41LossyForGame(game, true);
                                break;
                            case Fsr4ModelState.Fsr402Int8Forced:
                                if (gameIdFilter.HasValue)
                                {
                                    if (HelixSrToggler.UsesFfxForwarding(targetFolder))
                                    {
                                        var applied = HelixSrToggler.SetFsr4Forwarding(settings.Fsr4Int8DllFolder, targetFolder, true, "int8");
                                        if (!applied.Success) throw new InvalidOperationException(applied.Message);
                                    }
                                    else
                                    {
                                        var applied = Fsr4Int8Toggler.SetFsr402Int8(targetFolder, true, settings.Fsr4Int8DllFolder);
                                        if (!applied.Success) throw new InvalidOperationException(applied.Message);
                                    }
                                }
                                else SetFsr4Int8ForGame(game, true);
                                break;
                        }
                    }

                    ReportActivity($"✓ {game.Name} updated");
                    updated++;
                }
                catch (Exception ex)
                {
                    failed++;
                    failures.Add($"{game.Name}: {ex.Message}");
                    ReportActivity($"✗ {game.Name} failed: {ex.Message}");
                    logger.Error(ex, $"OptiScalerInjector: bulk DLL refresh failed for '{game.Name}'.");
                }
            }

            if (found == 0)
            {
                onComplete?.Invoke(false);
                return filter == null
                    ? "No Playnite games with an existing OptiScaler.ini were found."
                    : $"No Playnite games using the {filter} build have an existing OptiScaler.ini.";
            }

            onComplete?.Invoke(failed == 0 && updated > 0);
            var summary = filter == null
                ? $"Updated OptiScaler DLLs for {updated} game(s)."
                : $"Updated OptiScaler DLLs for {updated} game(s) on the {filter} build.";
            if (failed > 0)
                summary += $" {failed} game(s) failed.";
            if (skippedDuplicates > 0)
                summary += $" Skipped {skippedDuplicates} duplicate game path(s).";
            if (failures.Count > 0)
                summary += "\n\n" + string.Join("\n", failures.Take(8)) + (failures.Count > 8 ? $"\n…and {failures.Count - 8} more." : string.Empty);
            return summary;
        }

        internal void InjectForGame(Game game, bool showDialogs)
        {
            if (!settings.VerifySettings(out var errors, settings.GetHelixSrForGame(game.Id)))
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(string.Join("\n", errors), "OptiScaler Manager");
                }
                return;
            }

            // Use cache when valid — clearing on every inject made the per-game menu and
            // Inject button wait on a full folder scan every click.
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null && showDialogs)
            {
                ShowPopupMessage(
                    $"Could not confidently determine the injection folder for '{game.Name}'. Choose the folder containing the actual game executable.",
                    "OptiScaler Manager");
                if (ChooseGameFolder(game)) targetFolder = ResolveTargetFolder(game);
            }
            if (targetFolder == null) return;

            var freshInstall = !File.Exists(Path.Combine(targetFolder, "OptiScaler.ini"));

            // Manual inject cancels any auto-inject opt-out from a previous Remove.
            if (game != null)
                settings.SetAutoInjectOptOut(game.Id, false);

            var result = FileInjector.Inject(
                GetOptiScalerSourceFolder(game), targetFolder, ResolveProxyDllNameForInjection(game, targetFolder),
                settings.GetEffectiveEnableFakeNvapi(settings.GetOptiScalerChannelForGame(game.Id)), settings.GetEffectiveForceDisableReflex(settings.GetOptiScalerChannelForGame(game.Id)), settings.EnableReshadeByDefault,
                IsDefaultFsr4Mode(Fsr4Int8Toggler.ModeNative), IsDefaultFsr4Mode("FSR 4.0.2d"),
                settings.DefaultUpscaler, settings.OverrideSharpnessByDefault, settings.SharpnessValue,
                settings.Fsr4Int8DllFolder, settings.DisableSplashByDefault,
                settings.MenuShortcutKey, settings.FpsShortcutKey, settings.FgShortcutKey,
                settings.EnableFrameGenByDefault, settings.FgInput, settings.FgOutput,
                settings.FgNvngxReplacement, settings.GetHelixSrForGame(game.Id), settings.HelixSrFolder, settings.GetForceFsr4Int8OverHelixSr(game.Id));

            if (result.Success)
            {
                // Old DittoSR swaps first; a game that still uses DittoSR gets it again below.
                DittoSrToggler.RemoveLeftovers(targetFolder);

                try
                {
                    if (settings.GetHelixSrForGame(game.Id))
                    {
                        // HelixSR DLSS add-on (or HelixSR Scaler channel).
                        if (!HelixSrToggler.IsScalerMode(targetFolder))
                            HelixSrToggler.SetEnabled(settings.HelixSrFolder, targetFolder, true);
                        HelixSrToggler.ApplyDlssModel(targetFolder, GetEffectiveHelixSrDlssModel(game.Id, targetFolder), settings.HelixSrFolder);
                        if (HelixSrToggler.IsScalerMode(targetFolder) &&
                            !settings.GetForceFsr4Int8OverHelixSr(game.Id))
                        {
                            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
                            HelixSrToggler.ApplyFsr4Int8Priority(
                                targetFolder, ini, false, settings.Fsr4Int8DllFolder, null, otherFsr4ModeOwnsDll: false);
                        }
                    }
                    else if (!string.Equals(settings.GetOptiScalerChannelForGame(game.Id), "helixsr", StringComparison.OrdinalIgnoreCase) &&
                             HelixSrToggler.IsScalerMode(targetFolder))
                    {
                        // Stale HelixSR\ from a previous HelixSR DLSS session — remove so HLX FSR 4 / INT8 can apply.
                        HelixSrToggler.SetEnabled(settings.HelixSrFolder, targetFolder, false);
                    }
                }
                catch (Exception ex)
                {
                    logger.Warn($"OptiScalerInjector: HelixSR post-inject for '{game.Name}': {ex.Message}");
                    result.Warnings.Add("HelixSR post-inject: " + ex.Message);
                }

                // Always re-apply the saved FSR 4 mode after inject (not only on first install).
                // Otherwise HLX FSR 4 / INT8 selected in the UI never lands when Opti.ini already existed.
                try { ApplyDefaultFsr4ModeForFreshInstall(game); }
                catch (Exception ex)
                {
                    logger.Warn($"OptiScalerInjector: FSR4 mode post-inject for '{game.Name}': {ex.Message}");
                    result.Warnings.Add("FSR 4 mode could not be applied: " + ex.Message);
                }

                if (freshInstall)
                    ApplyLatencyDefaultsForFreshInstall(targetFolder);

                ApplyAnrFgAfterInject(game, targetFolder, result);
            }

            if (!showDialogs)
            {
                return;
            }

            var msg = result.Message;
            if (result.Warnings.Any())
            {
                msg += "\n\n" + string.Join("\n", result.Warnings);
            }

            if (result.Success)
            {
                ShowPopupMessage(msg, "OptiScaler Manager");
            }
            else
            {
                ShowPopupErrorMessage(msg, "OptiScaler Manager");
            }
        }

        // Independent of the global "Enable FakeNvapi" setting/checkbox — lets a single
        // game get FakeNvapi without turning it on (and remembering to turn it back off)
        // for every other game. Requires OptiScaler to already be injected for this game.
        internal void InjectFakeNvapiForGame(Game game, bool showDialogs)
        {
            if (string.IsNullOrWhiteSpace(settings.OptiScalerFolder) || !Directory.Exists(settings.OptiScalerFolder))
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        "OptiScaler folder is not set or does not exist. Set it in the extension settings first.",
                        "OptiScaler Manager — FakeNvapi");
                }
                return;
            }

            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        $"Could not determine the executable folder for '{game.Name}'. " +
                        "Make sure the game is installed.", "OptiScaler Manager — FakeNvapi");
                }
                return;
            }

            var result = FileInjector.InjectFakeNvapiOnly(GetOptiScalerSourceFolder(game), targetFolder, settings.ForceDisableReflex);

            if (!showDialogs)
            {
                return;
            }

            var msg = result.Message;
            if (result.Warnings.Any())
            {
                msg += "\n\n" + string.Join("\n", result.Warnings);
            }

            if (result.Success)
            {
                ShowPopupMessage($"{game.Name}: {msg}", "OptiScaler Manager — FakeNvapi");
            }
            else
            {
                ShowPopupErrorMessage($"{game.Name}: {msg}", "OptiScaler Manager — FakeNvapi");
            }
        }

        // Removes just nvapi64.dll / fakenvapi.ini, independent of the rest of the
        // OptiScaler injection — mirrors InjectFakeNvapiForGame for symmetry.
        internal void RemoveFakeNvapiForGame(Game game, bool showDialogs)
        {
            var targetFolder = ResolveTargetFolder(game);
            if (targetFolder == null)
            {
                if (showDialogs)
                {
                    ShowPopupErrorMessage(
                        $"Could not determine the executable folder for '{game.Name}'. " +
                        "Make sure the game is installed.", "OptiScaler Manager — FakeNvapi");
                }
                return;
            }

            var result = FileInjector.RemoveFakeNvapiOnly(targetFolder);

            if (!showDialogs)
            {
                return;
            }

            if (result.Success)
            {
                ShowPopupMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FakeNvapi");
            }
            else
            {
                ShowPopupErrorMessage($"{game.Name}: {result.Message}", "OptiScaler Manager — FakeNvapi");
            }
        }

        internal void RemoveForGame(Game game, bool showDialogs, bool confirm = true)
        {
            // Prefer cache first; FindInjectedFolder recovers if the cached path is stale.
            var targetFolder = ResolveTargetFolder(game);
            targetFolder = FileInjector.FindInjectedFolder(targetFolder, game?.InstallDirectory)
                           ?? targetFolder;

            if (targetFolder == null)
            {
                if (showDialogs)
                    ShowPopupErrorMessage(
                        "Could not resolve the game folder to remove OptiScaler from.",
                        "OptiScaler Manager");
                return;
            }

            if (game != null && (game.IsRunning || game.IsLaunching))
            {
                if (showDialogs)
                    ShowPopupErrorMessage("Close the game before removing OptiScaler. No files were changed.", "OptiScaler Manager");
                return;
            }

            if (showDialogs && confirm)
            {
                var confirmResult = ShowPopupMessage(
                    $"Remove OptiScaler from {game.Name}?\n\nThis deletes everything the injector added (proxy DLL, OptiScaler files, OptiScaler.ini, HelixSR files) and restores any original game files it replaced, so the folder returns to how it was before injection. The game's OptiScaler settings are lost.\n\nFolder:\n{targetFolder}",
                    "OptiScaler Manager — Remove OptiScaler",
                    MessageBoxButton.YesNo);
                if (confirmResult != MessageBoxResult.Yes) return;
            }

            var trackedProxy = FileInjector.FindTrackedProxy(targetFolder);
            // Saved before deleting: even a removal that only partly works must not be undone by auto-inject.
            if (game != null)
                settings.SetAutoInjectOptOut(game.Id, true);
            var result = FileInjector.Remove(targetFolder, trackedProxy ?? ResolveProxyDllName(game));

            // User explicitly removed — do not auto-inject this game again until they
            // inject manually from the menu (library updates / path events must not
            // put OptiScaler back). Drop the folder cache so the next inject re-detects.
            if (result.Success && game != null)
            {
                targetFolderCache.TryRemove(game.Id, out _);
            }

            if (!showDialogs)
            {
                return;
            }

            var leftover = FileInjector.InjectionEvidence(FileInjector.FindInjectedFolder(targetFolder, game?.InstallDirectory));
            if (leftover != null)
            {
                ShowPopupErrorMessage(result.Message + "\n\nStill detected because of this file: " + leftover + "\nFolder: " +
                    FileInjector.FindInjectedFolder(targetFolder, game?.InstallDirectory), "OptiScaler Manager");
                return;
            }

            if (result.Success)
            {
                ShowPopupMessage(result.Message, "OptiScaler Manager");
            }
            else
            {
                ShowPopupErrorMessage(result.Message, "OptiScaler Manager");
            }
        }

        private void ApplyGlobalDefaultUpscalerForGame(Game game, bool showDialogs)
        {
            if (game == null) return;

            var selected = settings.DefaultUpscaler?.Trim();
            if (string.IsNullOrWhiteSpace(selected) ||
                string.Equals(selected, "auto", StringComparison.OrdinalIgnoreCase))
            {
                if (showDialogs)
                    ShowPopupMessage(
                        "Set Default upscaler to a specific value (for example, fsr31) in OptiScaler Manager global settings first.",
                        "OptiScaler Manager");
                return;
            }

            var targetFolder = ResolveTargetFolder(game);
            var iniPath = string.IsNullOrWhiteSpace(targetFolder)
                ? null
                : Path.Combine(targetFolder, "OptiScaler.ini");
            if (string.IsNullOrWhiteSpace(iniPath) || !File.Exists(iniPath))
            {
                if (showDialogs)
                    ShowPopupMessage(
                        $"OptiScaler.ini was not found for {game.Name}. Inject OptiScaler into this game first.",
                        "OptiScaler Manager");
                return;
            }

            var confirm = MessageBox.Show(
                $"Apply the global default upscaler '{selected}' to {game.Name}?\n\nThis updates the Dx11, Dx12 and Vulkan upscaler selections in OptiScaler.ini. It replaces the current selections in that file.",
                "OptiScaler Manager — Apply default upscaler",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                UpscalerSharpnessDefaults.ApplyDefaultUpscaler(iniPath, selected);
                var dx11 = IniEditor.GetValue(iniPath, "Upscalers", "Dx11Upscaler") ?? "(unset)";
                var dx12 = IniEditor.GetValue(iniPath, "Upscalers", "Dx12Upscaler") ?? "(unset)";
                var vulkan = IniEditor.GetValue(iniPath, "Upscalers", "VulkanUpscaler") ?? "(unset)";
                logger.Info($"OptiScalerInjector: applied global upscaler '{selected}' to '{game.Name}' (DX11={dx11}, DX12={dx12}, Vulkan={vulkan}).");
                if (showDialogs)
                    ShowPopupMessage(
                        $"Applied '{selected}' to {game.Name}.\n\nDX11: {dx11}\nDX12: {dx12}\nVulkan: {vulkan}\n\nRestart the game for OptiScaler to read the updated configuration.",
                        "OptiScaler Manager");
            }
            catch (Exception ex)
            {
                logger.Error(ex, $"OptiScalerInjector: failed applying global default upscaler to '{game.Name}'.");
                if (showDialogs)
                    ShowPopupErrorMessage(ex.Message, "OptiScaler Manager");
            }
        }

        internal void DetectForGame(Game game)
        {
            var targetFolder = ResolveTargetFolder(game) ?? game.InstallDirectory;
            var detected = UpscalerDetector.Detect(targetFolder ?? string.Empty);

            var proxyNote = settings.GetProxyOverride(game.Id) != null
                ? $"\nProxy DLL: {ResolveProxyDllName(game)} (per-game override)"
                : $"\nProxy DLL: {ResolveProxyDllName(game)} (global default)";

            var msg = (detected.Count == 0
                ? $"No known DLSS/FSR/XeSS signature files were found for '{game.Name}'."
                : $"Detected for '{game.Name}': {string.Join(", ", detected)}") + proxyNote;

            ShowPopupMessage(msg, "OptiScaler Manager — Detection");
        }

        // Old overrides store an EXE path; new overrides store the selected folder.
        // A missing explicit selection must never fall back to a different destination.
        private static string ResolveExplicitInjectionFolder(string selectedPath)
        {
            if (string.IsNullOrWhiteSpace(selectedPath)) return null;
            try
            {
                var fullPath = Path.GetFullPath(selectedPath);
                string folder;
                if (Directory.Exists(fullPath))
                    folder = fullPath;
                else if (File.Exists(fullPath) && string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase))
                    folder = Path.GetDirectoryName(fullPath);
                else
                    return null;
                return !string.IsNullOrWhiteSpace(folder) && !UpscalerDetector.IsInjectorInternalPath(folder) ? folder : null;
            }
            catch { return null; }
        }

        internal bool ChooseGameFolder(Game game)
        {
            if (game == null) return false;
            var previous = ResolveExplicitInjectionFolder(settings.GetGameExecutableOverride(game.Id));
            if (string.IsNullOrWhiteSpace(previous))
            {
                targetFolderCache.TryGetValue(game.Id, out previous);
                if (string.IsNullOrWhiteSpace(previous) || !Directory.Exists(previous))
                    previous = game.InstallDirectory;
            }
            string selected;
            try
            {
                // Keep the native dialog owned by the active Playnite window, including the per-game panel.
                var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
                var ownerHandle = owner == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                selected = ModernFolderPicker.Choose("Select the folder containing the game executable", previous, ownerHandle);
            }
            catch (Exception ex)
            {
                logger.Warn("OptiScalerInjector: could not open the folder picker: " + ex);
                ShowPopupErrorMessage("Could not open the folder picker. Check the Playnite log.", "OptiScaler Manager");
                return false;
            }
            if (string.IsNullOrWhiteSpace(selected)) return false;
            string folder;
            try { folder = Path.GetFullPath(selected); }
            catch { return false; }
            if (!Directory.Exists(folder) || UpscalerDetector.IsInjectorInternalPath(folder))
            {
                ShowPopupErrorMessage("Select an existing game folder outside OptiScaler's backup or payload folders.", "OptiScaler Manager");
                return false;
            }
            settings.SetGameExecutableOverride(game.Id, folder);
            targetFolderCache.TryRemove(game.Id, out _);
            return true;
        }

        internal void ResetGameExecutable(Game game)
        {
            if (game == null) return;
            settings.SetGameExecutableOverride(game.Id, null);
            targetFolderCache.TryRemove(game.Id, out _);
        }

        private sealed class MenuFolderRequest
        {
            public string SelectedExe, CachedFolder, InstallDirectory, KnownExe, WorkingDirectory;
            public bool SameInputs(MenuFolderRequest other)
            {
                return other != null &&
                    string.Equals(SelectedExe, other.SelectedExe, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(CachedFolder, other.CachedFolder, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(InstallDirectory, other.InstallDirectory, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(KnownExe, other.KnownExe, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(WorkingDirectory, other.WorkingDirectory, StringComparison.OrdinalIgnoreCase);
            }
        }

        private MenuFolderRequest CaptureMenuFolderRequest(Game game)
        {
            var request = new MenuFolderRequest
            {
                SelectedExe = settings.GetGameExecutableOverride(game.Id),
                InstallDirectory = game.InstallDirectory
            };
            targetFolderCache.TryGetValue(game.Id, out request.CachedFolder);
            try
            {
                var action = game.GameActions?.FirstOrDefault(a => a.IsPlayAction && a.Type == GameActionType.File);
                if (action != null)
                {
                    var expanded = PlayniteApi.ExpandGameVariables(game, action);
                    var path = expanded?.Path ?? action.Path;
                    request.WorkingDirectory = expanded?.WorkingDir ?? action.WorkingDir;
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        if (Path.IsPathRooted(path)) request.KnownExe = path;
                        else
                        {
                            var baseDir = !string.IsNullOrWhiteSpace(request.WorkingDirectory)
                                ? request.WorkingDirectory : request.InstallDirectory;
                            if (!string.IsNullOrWhiteSpace(baseDir)) request.KnownExe = Path.Combine(baseDir, path);
                        }
                    }
                }
            }
            catch { }
            return request;
        }

        private static string ResolveMenuFolder(MenuFolderRequest request)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(request.SelectedExe))
                    return ResolveExplicitInjectionFolder(request.SelectedExe);
                if (!string.IsNullOrEmpty(request.CachedFolder) && Directory.Exists(request.CachedFolder))
                {
                    var safe = UpscalerDetector.EscapeInjectorInternalPath(request.CachedFolder);
                    if (safe != null && string.Equals(Path.GetFullPath(safe), Path.GetFullPath(request.CachedFolder), StringComparison.OrdinalIgnoreCase)) return request.CachedFolder;
                }
                string root = null;
                if (!string.IsNullOrWhiteSpace(request.InstallDirectory) && Directory.Exists(request.InstallDirectory)) root = request.InstallDirectory;
                else if (!string.IsNullOrWhiteSpace(request.KnownExe) && File.Exists(request.KnownExe)) root = Path.GetDirectoryName(request.KnownExe);
                else if (!string.IsNullOrWhiteSpace(request.WorkingDirectory) && Directory.Exists(request.WorkingDirectory)) root = request.WorkingDirectory;
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
                return UpscalerDetector.EscapeInjectorInternalPath(UpscalerDetector.FindLikelyExecutableFolder(root, request.KnownExe));
            }
            catch { return null; }
        }

        internal string ResolveTargetFolder(Game game)
        {
            if (game == null)
                return null;

            // Explicit folder or legacy EXE selection wins over cache and heuristics.
            // If it goes missing, do not silently inject somewhere else.
            var selectedPath = settings.GetGameExecutableOverride(game.Id);
            if (!string.IsNullOrWhiteSpace(selectedPath))
                return ResolveExplicitInjectionFolder(selectedPath);

            if (targetFolderCache.TryGetValue(game.Id, out var cached) &&
                !string.IsNullOrEmpty(cached) &&
                Directory.Exists(cached))
            {
                // Drop stale cache entries that point into .optiscaler_backup nests.
                var safeCached = UpscalerDetector.EscapeInjectorInternalPath(cached);
                if (safeCached != null &&
                    string.Equals(Path.GetFullPath(safeCached), Path.GetFullPath(cached), StringComparison.OrdinalIgnoreCase))
                    return cached;
                targetFolderCache.TryRemove(game.Id, out _);
            }

            string knownExe = null;
            string actionWorkingDir = null;
            try
            {
                var playAction = game.GameActions?.FirstOrDefault(
                    a => a.IsPlayAction && a.Type == GameActionType.File);

                if (playAction != null)
                {
                    var expanded = PlayniteApi.ExpandGameVariables(game, playAction);
                    var path = expanded?.Path ?? playAction.Path;
                    actionWorkingDir = expanded?.WorkingDir ?? playAction.WorkingDir;

                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        if (Path.IsPathRooted(path))
                        {
                            knownExe = path;
                        }
                        else
                        {
                            var baseDir = !string.IsNullOrWhiteSpace(actionWorkingDir)
                                ? actionWorkingDir
                                : game.InstallDirectory;
                            if (!string.IsNullOrWhiteSpace(baseDir))
                                knownExe = Path.Combine(baseDir, path);
                        }
                    }
                }
            }
            catch
            {
                // Not every install setup exposes a direct exe path.
            }

            // Manual game entries often have no InstallDirectory at all. If their
            // play action points to a real EXE, use that EXE's directory as the root.
            string searchRoot = null;
            if (!string.IsNullOrWhiteSpace(game.InstallDirectory) && Directory.Exists(game.InstallDirectory))
            {
                searchRoot = game.InstallDirectory;
            }
            else if (!string.IsNullOrWhiteSpace(knownExe) && File.Exists(knownExe))
            {
                searchRoot = Path.GetDirectoryName(knownExe);
            }
            else if (!string.IsNullOrWhiteSpace(actionWorkingDir) && Directory.Exists(actionWorkingDir))
            {
                searchRoot = actionWorkingDir;
            }

            if (string.IsNullOrWhiteSpace(searchRoot) || !Directory.Exists(searchRoot))
                return null;

            var folder = UpscalerDetector.FindLikelyExecutableFolder(searchRoot, knownExe);
            folder = UpscalerDetector.EscapeInjectorInternalPath(folder);
            if (!string.IsNullOrEmpty(folder))
                targetFolderCache[game.Id] = folder;
            return folder;
        }

    }
}
