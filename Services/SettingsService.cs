using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.Services
{
    public class SettingsService
    {
        private static readonly string DataDir = AppPaths.LocalAppDataDir;

        private static readonly string SettingsFile = AppPaths.SettingsJsonPath;
        private static readonly string ServersFile  = Path.Combine(DataDir, "servers.json");

        private static readonly string LatencyFile = Path.Combine(DataDir, "latency.json");

        private static readonly string QualityFile = Path.Combine(DataDir, "quality.json");
        private static readonly string UsageFile = Path.Combine(DataDir, "usage-7d.json");
        private string? _lastUsageJson;

        // A malformed or newer-format file is left intact. No session state is ever restored.
        internal async Task<SessionUsage?> LoadUsageAsync()
        {
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_writesSealed) return null;
                if (!File.Exists(UsageFile))
                {
                    var empty = new SessionUsage();
                    _lastUsageJson = empty.ToJson(DateTimeOffset.UtcNow);
                    return empty;
                }
                await using var stream = File.OpenRead(UsageFile);
                var buffer = new byte[SessionUsage.MaxFileBytes + 1];
                var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false).ConfigureAwait(false);
                if (count > SessionUsage.MaxFileBytes) return null;
                var text = System.Text.Encoding.UTF8.GetString(buffer, 0, count);
                var ledger = SessionUsage.FromJson(text, DateTimeOffset.UtcNow);
                if (ledger != null) _lastUsageJson = text;
                return ledger;
            }
            catch(Exception e) { Debug.WriteLine("[Usage] Read failed: " + e.GetType().Name); return null; }
            finally { _writeGate.Release(); }
        }

        internal async Task SaveUsageAsync(SessionUsage ledger)
        {
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_writesSealed || _serverReadFailed) return;
                // Serialize after acquiring the write gate so a stale snapshot cannot win a race.
                var json = ledger.ToJson(DateTimeOffset.UtcNow);
                if (json == _lastUsageJson) return;
                await AtomicFile.WriteAllTextAsync(UsageFile, json).ConfigureAwait(false);
                _lastUsageJson = json;
            }
            catch(Exception e) { Debug.WriteLine("[Usage] Write failed: " + e.GetType().Name); }
            finally { _writeGate.Release(); }
        }

        internal async Task<ServerQualityHistory> LoadQualityAsync()
        {
            try
            {
                var info = new FileInfo(QualityFile);
                if (info.Exists && info.Length <= 12 * 1024 * 1024)
                {
                    var protectedJson = await File.ReadAllTextAsync(QualityFile).ConfigureAwait(false);
                    return ServerQualityHistory.FromJson(SecureLocalConfig.ReadQuality(protectedJson));
                }
            }
            catch (Exception ex) { Debug.WriteLine("[Quality] Cache unavailable: " + ex.GetType().Name); }
            return new();
        }
        internal async Task<bool> SaveQualityAsync(ServerQualityHistory history)
        {
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_writesSealed || _serverReadFailed) return false;
                string envelope = await Task.Run(() => SecureLocalConfig.ProtectQuality(history.ToJson())).ConfigureAwait(false);
                await AtomicFile.WriteAllTextAsync(QualityFile, envelope).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) { Debug.WriteLine("[Quality] Cache not saved: " + ex.GetType().Name); return false; }
            finally { _writeGate.Release(); }
        }

        internal async Task<LatencyCache> LoadLatencyAsync()
        {
            try
            {
                if (File.Exists(LatencyFile))
                {
                    var json = await File.ReadAllTextAsync(LatencyFile).ConfigureAwait(false);
                    if (JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.LatencyCache)
                        is { Results: not null } cache) return cache;
                }
            }
            catch (Exception ex) { Debug.WriteLine($"Latency cache read failed: {ex.Message}"); }
            return new();
        }

        internal async Task SaveLatencyAsync(LatencyCache snapshot)
        {
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_writesSealed || _serverReadFailed) return;
                var json = JsonSerializer.Serialize(snapshot, AppJsonSerializerContext.Default.LatencyCache);
                await AtomicFile.WriteAllTextAsync(LatencyFile, json).ConfigureAwait(false);
            }
            catch (Exception ex) { Debug.WriteLine($"Latency cache write failed: {ex.Message}"); }
            finally { _writeGate.Release(); }
        }

        internal async Task SaveDashboardPlacementAsync(Windows.Graphics.RectInt32 r)
        {
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_writesSealed || !DashboardPlacement.Valid(r)) return;
                await AtomicFile.WriteAllTextAsync(DashboardPlacement.FilePath,
                    FormattableString.Invariant($"[{r.X},{r.Y},{r.Width},{r.Height}]")).ConfigureAwait(false);
            }
            catch(Exception) { /* Geometry is best-effort; do not block shutdown or surface networking errors. */ }
            finally { _writeGate.Release(); }
        }

        private AppSettings? _cachedSettings;
        private bool _serverReadFailed; public bool ServerReadFailed => _serverReadFailed;

        // Every write to settings.json / servers.json passes this gate, so a factory reset can
        // wait out a write already in flight before it seals the files.
        private readonly SemaphoreSlim _writeGate = new(1, 1);

        // Set by ResetToDefaultsAsync and left set when it succeeds, because the caller restarts
        // straight afterwards. Any other write before exit would come from state loaded before
        // the reset (a held AppSettings instance, the live server list) and bring the wiped data
        // back. Only touched under _writeGate.
        private volatile bool _writesSealed;
        internal bool ServerWritesSealed => _writesSealed;

        public SettingsService()
        {
            Directory.CreateDirectory(DataDir);
        }

        /// <summary>Drop the in-memory cache so the next LoadSettingsAsync re-reads the file.
        /// Used when an external process (e.g. the user's text editor) may have modified
        /// settings.json on disk.</summary>
        public void InvalidateCache() => _cachedSettings = null;

        /// <summary>Invalidate the cache and reload from disk in one call.</summary>
        public async Task<AppSettings> ReloadAsync()
        {
            InvalidateCache();
            return await LoadSettingsAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Drop the cache and shell-open settings.json in the user's default .json editor.
        /// Cache is dropped first so subsequent reads pick up whatever the editor writes.
        /// Throws if the OS reports no association for .json.
        /// </summary>
        public void OpenInExternalEditor()
        {
            InvalidateCache();
            Process.Start(new ProcessStartInfo
            {
                FileName = SettingsFile,
                UseShellExecute = true,
            })?.Dispose();
        }

        /// <summary>
        /// Resets all application settings and server entries to defaults on disk,
        /// and deletes user-authored config profiles, generated xray configs, the recent
        /// connections list and the lifecycle log.
        /// On success every later save is refused for the life of the process, so the
        /// caller must restart straight afterwards.
        /// </summary>
        public async Task ResetToDefaultsAsync()
        {
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                _writesSealed = true;

                // A failed deletion must reach the caller so it reports failure instead of
                // restarting into an apparently successful but incomplete factory reset.
                if (Directory.Exists(AppPaths.ProfilesDir))
                {
                    Directory.Delete(AppPaths.ProfilesDir, recursive: true);
                }
                File.Delete(AppPaths.XrayConfigPath);
                File.Delete(AppPaths.XrayConfigPreviewPath);
                File.Delete(AppPaths.XraySpeedtestConfigPath);
                // The taskbar's recent list itself is emptied by the startup refresh after the
                // restart, which prunes every ID the (now empty) server list no longer has.
                File.Delete(AppPaths.RecentConnectionsPath);
                File.Delete(DashboardPlacement.FilePath);
                File.Delete(LatencyFile);
                File.Delete(QualityFile);
                File.Delete(UsageFile);
                // Jump-list launches put the node ID in the lifecycle log's START lines, i.e. the
                // same timestamped history as the recent list. The restart that follows writes
                // this process's EXIT into a fresh file.
                File.Delete(AppPaths.LifecycleLogPath);
                File.Delete(AppPaths.LifecycleLogOldPath);

                var defaultSettings = new AppSettings
                {
                    Preferences = ClientPreferences.Fresh(), RoutingRegion = InferDefaultRoutingRegion(),
                    SkipInitialImport = true,
                };
                _cachedSettings = defaultSettings;
                var settingsJson = SecureLocalConfig.ProtectSettings(JsonSerializer.Serialize(defaultSettings, AppJsonSerializerContext.Readable<AppSettings>()));
                var serversJson = SecureLocalConfig.ProtectServers(JsonSerializer.Serialize(new List<ServerEntry>(), AppJsonSerializerContext.Readable<List<ServerEntry>>()));
                await AtomicFile.WriteAllTextAsync(SettingsFile, settingsJson).ConfigureAwait(false);
                await AtomicFile.WriteAllTextAsync(ServersFile, serversJson).ConfigureAwait(false);
            }
            catch
            {
                // No restart follows a failed reset, so the app has to be able to save again.
                _writesSealed = false;
                throw;
            }
            finally
            {
                _writeGate.Release();
            }
        }

        // ── AppSettings ───────────────────────────────────────────────────────

        public async Task<AppSettings> LoadSettingsAsync()
        {
            if (_cachedSettings is not null)
                return _cachedSettings;

            try
            {
                if (!File.Exists(SettingsFile))
                {
                    _cachedSettings = new AppSettings { Preferences = ClientPreferences.Fresh(), RoutingRegion = InferDefaultRoutingRegion() };
                    return _cachedSettings;
                }

                var diskText = await File.ReadAllTextAsync(SettingsFile).ConfigureAwait(false);
                var (json, needsMigration) = SecureLocalConfig.ReadSettings(diskText);
                // A literal "null" body deserializes to null without throwing. Treat it as a
                // failed load rather than an empty one, or the next save writes defaults over it.
                var loaded = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.AppSettings)
                             ?? throw new JsonException("settings.json deserialized to null.");

                // Migrate only after successful JSON parsing and DPAPI encryption. The
                // exact original text must still be on disk before the atomic replacement.
                if (needsMigration)
                {
                    var protectedJson = SecureLocalConfig.ProtectSettings(json);
                    await _writeGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (!_writesSealed && File.Exists(SettingsFile) &&
                            await File.ReadAllTextAsync(SettingsFile).ConfigureAwait(false) == diskText)
                            await AtomicFile.WriteAllTextAsync(SettingsFile, protectedJson).ConfigureAwait(false);
                    }
                    finally { _writeGate.Release(); }
                }
                // An older version exposed LAN without authentication. Re-enable explicitly
                // in the UI to generate a password rather than migrating an open proxy.
                if (loaded.AllowLanConnections && !LanAccessPolicy.IsValidPassword(loaded.LanPassword))
                    loaded.AllowLanConnections = false;
                loaded.Preferences ??= new();
                loaded.Preferences.Normalize(loaded.IsTunMode);
                _cachedSettings = loaded;

                // One-time migration: settings.json written before XrayLogLevel existed only has
                // the legacy VerboseXrayLog bool. Populate the new field so every other reader
                // can trust it's non-null instead of re-deriving the fallback on every read.
                _cachedSettings.XrayLogLevel ??= _cachedSettings.VerboseXrayLog ? XrayLogLevel.Info : XrayLogLevel.Warning;

                return _cachedSettings;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SettingsService] Failed to load settings: {ex.Message}");
                // Deliberately not cached: the next call retries the file, so a hand-repair takes
                // effect without a restart. The instance is stamped so SaveSettingsAsync refuses
                // it no matter how much later the caller gets around to saving.
                return new AppSettings { IsFailedLoadFallback = true };
            }
        }

        /// <summary>
        /// First-run default for <see cref="AppSettings.RoutingRegion"/>. Deliberately narrow:
        /// only an explicit RU/IR Windows home region deviates from "cn" — geosite ships domestic
        /// lists for cn/ru/ir only, and system locale/region is a weak signal for everyone else
        /// (many zh users run en-US Windows or set region to US on VPS/VMs).
        /// </summary>
        private static string InferDefaultRoutingRegion()
        {
            try
            {
                var region = Windows.System.UserProfile.GlobalizationPreferences.HomeGeographicRegion;
                if (string.Equals(region, "RU", StringComparison.OrdinalIgnoreCase)) return "ru";
                if (string.Equals(region, "IR", StringComparison.OrdinalIgnoreCase)) return "ir";
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SettingsService] Region inference failed: {ex.Message}");
            }
            return "cn";
        }

        /// <summary>
        /// Persists <paramref name="settings"/>. Returns false — without writing — when the
        /// instance came from a failed load (see <see cref="AppSettings.IsFailedLoadFallback"/>),
        /// or after a factory reset (see <see cref="ResetToDefaultsAsync"/>); callers that report
        /// success to the user, or act on the save having happened, must check it. Throws on I/O
        /// failure, as before.
        /// </summary>
        public async Task<bool> SaveSettingsAsync(AppSettings settings)
        {
            if (settings.IsFailedLoadFallback)
            {
                // Defaults handed out for an unreadable settings.json: writing them back is the
                // data loss, not the fix. Why the check rides the instance rather than a flag on
                // this service is argued in full on AppSettings.IsFailedLoadFallback.
                Debug.WriteLine("[SettingsService] Save refused: settings came from a failed load.");
                return false;
            }

            // Serialized before the gate so it still happens on the caller's thread, as before:
            // the instance is live state the UI thread keeps mutating.
            var json = SecureLocalConfig.ProtectSettings(JsonSerializer.Serialize(settings, AppJsonSerializerContext.Readable<AppSettings>()));
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_writesSealed)
                {
                    Debug.WriteLine("[SettingsService] Save refused: a factory reset replaced the files.");
                    return false;
                }

                _cachedSettings = settings;
                await AtomicFile.WriteAllTextAsync(SettingsFile, json).ConfigureAwait(false);
                return true;
            }
            finally
            {
                _writeGate.Release();
            }
        }

        // ── Server list ───────────────────────────────────────────────────────

        public async Task<List<ServerEntry>> LoadServersAsync()
        {
            try
            {
                if (!File.Exists(ServersFile))
                {
                    _serverReadFailed = false;
                    return new List<ServerEntry>();
                }

                var diskText = await File.ReadAllTextAsync(ServersFile).ConfigureAwait(false);
                var (json, needsMigration) = SecureLocalConfig.ReadServers(diskText);
                var list = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.ListServerEntry)
                           ?? throw new JsonException("Invalid server list.");

                _serverReadFailed = false;
                // Persist once if legacy JSON has no Id keys, so field-initializer-generated
                // Ids don't regenerate on every launch and break LastAutoConnectServerId.
                if (needsMigration || (list.Count > 0 && !json.Contains("\"Id\":", StringComparison.Ordinal)))
                    await SaveServersAsync(list).ConfigureAwait(false);

                return list;
            }
            catch
            {
                _serverReadFailed = true;
                Debug.WriteLine("[SettingsService] Failed to load servers (data preserved).");
                return [];
            }
        }

        public async Task SaveServersAsync(IEnumerable<ServerEntry> servers, bool explicitlyReplaceUnreadable = false, bool requireWrite = false)
        {
            var serverList = servers as List<ServerEntry> ?? servers.ToList();
            // Capture the mutable UI-owned rows synchronously *before* yielding. Only compact
            // immutable JSON crosses threads; the same gate orders protection and atomic writes.
            var snapshot = JsonSerializer.Serialize(serverList, AppJsonSerializerContext.CompactServers);
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_writesSealed)
                {
                    if (requireWrite) throw new InvalidOperationException("Server writes are sealed after factory reset.");
                    Debug.WriteLine("[SettingsService] Server save refused: a factory reset replaced the files.");
                    return;
                }

                if (_serverReadFailed && !explicitlyReplaceUnreadable)
                    throw new InvalidOperationException("Server data could not be restored; original file was not overwritten.");
                var json = await Task.Run(()=>SecureLocalConfig.ProtectServers(snapshot)).ConfigureAwait(false);
                await AtomicFile.WriteAllTextAsync(ServersFile, json).ConfigureAwait(false);
                _serverReadFailed = false;
            }
            finally
            {
                _writeGate.Release();
            }
        }
    }
}
