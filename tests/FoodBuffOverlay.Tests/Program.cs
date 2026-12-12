using FoodBuffOverlay;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            VerifyCultureMappingAndSettingsCompatibility();
            VerifyLocalizationFallback();
            VerifySemVersion();
            VerifyReleaseParser();
            VerifyPublicCheck();
            if (args.Contains("--live"))
            {
                using (var service = new UpdateService())
                {
                    var current = typeof(UpdateService).Assembly.GetName().Version;
                    var result = service.CheckAsync(current, CancellationToken.None).GetAwaiter().GetResult();
                    Assert(result.Status == UpdateCheckStatus.UpToDate, "Live current version check: " + result.Error + result.HttpStatus);
                    result = service.CheckAsync(new Version(1, 0, 0), CancellationToken.None).GetAwaiter().GetResult();
                    Assert(result.Status == UpdateCheckStatus.UpdateAvailable, "Live update not found");
                    var package = service.DownloadAndVerifyAsync(result.Release, CancellationToken.None).GetAwaiter().GetResult();
                    Assert(File.Exists(package.StagedDllPath), "Live release did not verify");
                    Directory.Delete(Directory.GetParent(Path.GetDirectoryName(package.StagedDllPath)).FullName, true);
                }
            }
            VerifyHashAndZipSafety();
            VerifyLogReplayBoundsAndTargetRetention();
            VerifySettingsPersistenceLifecycle();
            VerifyBackgroundTaskShutdown();
            VerifySupportLink();
            VerifyLocalizedUi(args.FirstOrDefault(x => x.EndsWith("RoxyzsActPlugin.dll", StringComparison.OrdinalIgnoreCase)));
            VerifyParty();
            VerifyPersonalCountdown();
            var placement = new PluginSettings { PartyLeft = Screen.PrimaryScreen.WorkingArea.Left + 40, PartyTop = Screen.PrimaryScreen.WorkingArea.Top + 60 };
            using (var partyWindow = new PartyForm(placement))
            {
                var source = new FfxivDataSource();
                var tracker = new FoodBuffLogTracker();
                placement.PositionPreview = true;
                placement.Locked = true;
                placement.DutyOnly = true;
                partyWindow.RefreshRows(source, tracker);
                Assert(!partyWindow.Visible, "Personal preview must not display the party window");
                placement.PartyPreview = true;
                partyWindow.RefreshRows(source, tracker);
                var handle = partyWindow.Handle;
                Assert(partyWindow.Visible && partyWindow.Opacity > 0 && partyWindow.AccessibleDescription.Contains("11:59"), "Party preview in solo/outside duty");
                var invalidations = 0;
                partyWindow.Invalidated += (s, e) => invalidations++;
                partyWindow.RefreshRows(source, tracker);
                Assert(invalidations == 0, "Static party preview should not repaint");
                placement.PartyLocked = true;
                partyWindow.RefreshRows(source, tracker);
                Assert(handle == partyWindow.Handle, "Locking must preserve the party window");
                placement.PartyPreview = false;
                placement.PartyOverlay = true;
                placement.DutyOnly = false;
                source.Party.Add(Tuple.Create(3u, "Test Member", FoodBuffState.Missing()));
                partyWindow.RefreshRows(source, tracker);
                Assert(partyWindow.Visible && partyWindow.AccessibleDescription.Contains("Test Member"), "Live party list");
                using (var image = new System.Drawing.Bitmap(partyWindow.Width, partyWindow.Height))
                {
                    partyWindow.DrawToBitmap(image, partyWindow.ClientRectangle);
                    var accent = image.GetPixel(2, image.Height / 2);
                    Assert(accent.R > 200 && accent.G < 140, "Missing food uses personal overlay red accent");
                }
                invalidations = 0;
                partyWindow.RefreshRows(source, tracker);
                Assert(invalidations == 0, "Unchanged party warning should not repaint");
                source.Party[0] = Tuple.Create(5u, "Replacement", FoodBuffState.Missing());
                partyWindow.RefreshRows(source, tracker);
                Assert(invalidations > 0 && partyWindow.AccessibleDescription.Contains("Replacement"), "Same-size roster change");
                tracker.ProcessLine(StatusLine(26, DateTime.Now.AddSeconds(-1), 5, 3600));
                partyWindow.RefreshRows(source, tracker);
                Assert(!partyWindow.Visible, "A log-only food gain should clear the last party warning");
                placement.Language = "ja";
                tracker.ProcessLine(StatusLine(30, DateTime.Now, 5, 0));
                partyWindow.RefreshRows(source, tracker);
                Assert(partyWindow.Visible && partyWindow.AccessibleDescription.Contains(Localization.Get("ja", "OverlayMissing")),
                    "Food removal should show the warning again in the current language");
                placement.PartyWarningMinutes = 7;
                source.Party[0] = Tuple.Create(3u, "Test Member", FoodBuffState.FromRemaining(TimeSpan.FromMinutes(9), 12));
                source.Party.Add(Tuple.Create(4u, "Other Member", FoodBuffState.Unavailable()));
                partyWindow.RefreshRows(source, tracker);
                Assert(!partyWindow.Visible, "Healthy and unavailable members must not trigger a party warning");
                source.Party[1] = Tuple.Create(4u, "Other Member", FoodBuffState.FromRemaining(TimeSpan.FromMinutes(7), 12));
                partyWindow.RefreshRows(source, tracker);
                Assert(partyWindow.Visible && partyWindow.AccessibleDescription.Contains("Test Member") &&
                    partyWindow.AccessibleDescription.Contains("Other Member"), "One member at the party threshold shows the full list");
                source.Party.RemoveAt(1);
                partyWindow.RefreshRows(source, tracker);
                Assert(!partyWindow.Visible, "Hide when the last warning clears");
                placement.Left += 80;
                partyWindow.RefreshRows(new FfxivDataSource(), new FoodBuffLogTracker());
                Assert(partyWindow.Left == placement.PartyLeft && partyWindow.Top == placement.PartyTop, "Party position must be independent");
            }
            VerifyRepositoryIsConfigured();
            Console.WriteLine("FoodBuffOverlay tests: PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FoodBuffOverlay tests: FAIL");
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void VerifyPersonalCountdown()
    {
        var settings = new PluginSettings { Language = "en", Locked = true };
        var sample = FoodBuffState.FromRemaining(TimeSpan.FromMinutes(13), 12);
        var threshold = sample.SampledAtUtc.AddMinutes(1);
        using (var overlay = new OverlayForm(settings))
        {
            overlay.Location = new System.Drawing.Point(-20000, -20000);
            overlay.SetState(sample.At(threshold.AddMilliseconds(-1), 12));
            Assert(!overlay.Visible, "Do not warn before the exact threshold");
            var warning = sample.At(threshold, 12);
            overlay.SetState(warning);
            Assert(overlay.Visible && OverlayForm.FormatRemaining(warning.Seconds) == "12:00", "Show at the threshold");
            int invalidations = 0;
            overlay.Invalidated += (s, e) => invalidations++;
            overlay.SetState(sample.At(threshold.AddMilliseconds(200), 12));
            Assert(invalidations == 0, "The same rounded second should not repaint");
            overlay.SetState(sample.At(threshold.AddSeconds(1), 12));
            Assert(invalidations > 0, "A changed countdown second should repaint");
            Assert(sample.At(threshold.AddMinutes(13), 12).Seconds == 0, "Do not display a negative countdown");
            overlay.SetState(FoodBuffState.Missing().At(threshold, 12));
            invalidations = 0;
            overlay.SetState(FoodBuffState.Missing().At(threshold, 12));
            Assert(overlay.Visible && invalidations == 0, "A static missing-food warning should not repaint");
            settings.Language = "ja";
            overlay.SetState(FoodBuffState.Missing().At(threshold, 12));
            Assert(invalidations > 0, "A language change must refresh static text");
            overlay.Allowed = false;
            overlay.SetState(warning);
            Assert(!overlay.Visible, "Outside duty");
            settings.PositionPreview = true;
            overlay.SetState(sample.At(threshold, 7));
            invalidations = 0;
            overlay.SetState(sample.At(threshold.AddSeconds(1), 7));
            Assert(overlay.Visible && invalidations == 0, "A static preview ignores hidden countdown changes");
            settings.PositionPreview = false;
            overlay.Allowed = true;
            overlay.SetState(sample.At(threshold, 7));
            Assert(!overlay.Visible, "Preview ends without a warning at the new threshold");
        }
    }

    private static void VerifyLogReplayBoundsAndTargetRetention()
    {
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "synthetic.log");
            var old = DateTime.Now.AddMinutes(-1);
            var beforeBoundary = StatusLine(26, old, 0x100, 3600);
            var replayOnly = StatusLine(26, old.AddSeconds(1), 0x102, 3600);
            File.WriteAllText(path, beforeBoundary + "\r\n" + replayOnly + "\r\n", new UTF8Encoding(false));
            var tracker = new FoodBuffLogTracker();
            var liveRemoval = StatusLine(30, DateTime.Now, 0x100, 0);
            var appendedAfterBoundary = StatusLine(26, DateTime.Now.AddSeconds(1), 0x101, 3600);
            tracker.ReplayCurrentLogAsync(path, CancellationToken.None, FoodBuffLogTracker.MaximumReplayBytes,
                FoodBuffLogTracker.ReplayTimeLimitMilliseconds, () =>
                {
                    tracker.ProcessLine(liveRemoval);
                    File.AppendAllText(path, appendedAfterBoundary + "\r\n", new UTF8Encoding(false));
                }).GetAwaiter().GetResult();

            Assert(tracker.Resolve(FoodBuffState.Missing(), 0x100, 12).Condition == FoodBuffCondition.Missing,
                "A delayed replay event overwrote a newer live removal.");
            Assert(tracker.Resolve(FoodBuffState.Missing(), 0x101, 12).Condition == FoodBuffCondition.Missing,
                "Replay read bytes appended after its fixed boundary.");
            Assert(tracker.Resolve(FoodBuffState.Missing(), 0x102, 12).Condition == FoodBuffCondition.Active,
                "Replay did not recover a status present at the captured boundary.");

            var splitPath = Path.Combine(root, "split.log");
            var first = StatusLine(26, old, 0x103, 3600) + "\n";
            var padding = 32768 - 1 - Encoding.UTF8.GetPreamble().Length - Encoding.UTF8.GetByteCount(first);
            File.WriteAllText(splitPath, first + new string('x', padding - 1) + "\n" +
                StatusLine(26, old, 0x104, 3600) + "\n", Encoding.UTF8);
            var split = new FoodBuffLogTracker();
            split.ReplayCurrentLogAsync(splitPath, CancellationToken.None).GetAwaiter().GetResult();
            Assert(split.Resolve(FoodBuffState.Missing(), 0x103, 12).Condition == FoodBuffCondition.Active &&
                split.Resolve(FoodBuffState.Missing(), 0x104, 12).Condition == FoodBuffCondition.Active,
                "Replay skipped a UTF-8 BOM or a status prefix crossing the read boundary.");

            var clippedPath = Path.Combine(root, "clipped.log");
            var clipped = StatusLine(26, old, 0x201, 3600);
            var complete = StatusLine(26, old.AddSeconds(2), 0x202, 3600);
            var content = clipped + "\r\n" + complete + "\r\n";
            File.WriteAllText(clippedPath, content, new UTF8Encoding(false));
            var limited = new FoodBuffLogTracker();
            limited.ReplayCurrentLogAsync(clippedPath, CancellationToken.None, content.Length - clipped.Length / 2,
                FoodBuffLogTracker.ReplayTimeLimitMilliseconds, null).GetAwaiter().GetResult();
            Assert(limited.Resolve(FoodBuffState.Missing(), 0x201, 12).Condition == FoodBuffCondition.Missing,
                "Replay accepted the clipped first partial line.");
            Assert(limited.Resolve(FoodBuffState.Missing(), 0x202, 12).Condition == FoodBuffCondition.Active,
                "Replay failed to process a complete line within its byte budget.");

            var timeoutTracker = new FoodBuffLogTracker();
            timeoutTracker.ReplayCurrentLogAsync(clippedPath, CancellationToken.None, FoodBuffLogTracker.MaximumReplayBytes,
                1, () => Thread.Sleep(10)).GetAwaiter().GetResult();
            Assert(timeoutTracker.TrackedTargetCount == 0, "Replay exceeded its elapsed-time budget.");

            using (var cancelled = new CancellationTokenSource())
            {
                AssertThrows<OperationCanceledException>(() => limited.ReplayCurrentLogAsync(path, cancelled.Token,
                    FoodBuffLogTracker.MaximumReplayBytes, FoodBuffLogTracker.ReplayTimeLimitMilliseconds,
                    () => cancelled.Cancel()).GetAwaiter().GetResult(), "Replay ignored cancellation at its captured boundary.");
            }

            var cap = new FoodBuffLogTracker();
            cap.Resolve(FoodBuffState.Missing(), 1, 12); // Identify and retain the player's record before the target flood.
            Assert(cap.ProcessLine(StatusLine(26, DateTime.Now, 1, 3600)), "Player status line was not parsed.");
            for (uint id = 2; id < 5002; id++)
                cap.ProcessLine(StatusLine(26, DateTime.Now.AddSeconds(id), id, 3600));
            Assert(cap.TrackedTargetCount <= 4096, "Target state exceeded its hard cap.");
            Assert(cap.Resolve(FoodBuffState.Missing(), 1, 12).Condition == FoodBuffCondition.Active,
                "Target eviction lost the player's active status.");
            cap.PruneExpiredStates(DateTime.UtcNow.AddMinutes(31));
            Assert(cap.TrackedTargetCount == 1 && cap.Resolve(FoodBuffState.Missing(), 1, 12).Condition == FoodBuffCondition.Active,
                "Retention pruning did not discard stale other targets while retaining the player.");

            Assert(!cap.ProcessLine("00|not a status event|30|name|1|source|name|00000001|target"),
                "Unrelated log lines should be rejected before full status parsing.");

            var concurrent = new FoodBuffLogTracker();
            var origin = DateTime.Now.AddMinutes(-1);
            var snapshot = FoodBuffState.FromRemaining(TimeSpan.FromMinutes(2), 12);
            Parallel.Invoke(
                () =>
                {
                    for (int i = 0; i < 1000; i++)
                        concurrent.ProcessLine(StatusLine(i % 2 == 0 ? 26 : 30, origin.AddMilliseconds(i * 10), 3, 1800));
                },
                () =>
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        var now = DateTime.UtcNow;
                        var fallback = concurrent.ResolveMemberAt(FoodBuffState.Missing(), 3, now, 12);
                        Assert(fallback.Condition == FoodBuffCondition.Active || fallback.Condition == FoodBuffCondition.Missing,
                            "A party lookup observed an incomplete log event");
                        Assert(concurrent.ResolveMemberAt(snapshot, 3, now, 12).Condition == FoodBuffCondition.Expiring,
                            "A known snapshot must take precedence over the concurrent log");
                    }
                });
            Assert(concurrent.ResolveMemberAt(FoodBuffState.Missing(), 3, DateTime.UtcNow, 12).Condition == FoodBuffCondition.Missing,
                "The final removal must be visible after the writer stops");
        }
        finally { Directory.Delete(root, true); }
    }

    private static string StatusLine(int type, DateTime timestamp, uint targetId, double duration) =>
        type.ToString(CultureInfo.InvariantCulture) + "|" + timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) +
        "|0030|Well Fed|" + duration.ToString(CultureInfo.InvariantCulture) + "|00000001|Player|" +
        targetId.ToString("X8", CultureInfo.InvariantCulture) + "|Target";

    private static void VerifySettingsPersistenceLifecycle()
    {
        Assert(SettingsPersistence.AutosaveIntervalMilliseconds == 60000, "Settings autosave interval must be 60 seconds.");
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "settings.xml");
            var settings = new PluginSettings { Language = "en", WarningMinutes = 12 };
            var writes = 0;
            Action<string, byte[]> writer = (target, bytes) => { writes++; AtomicSettingsFile.Write(target, bytes); };
            var persistence = new SettingsPersistence(path, settings, writer);
            Assert(!persistence.SaveIfChanged(settings) && writes == 0, "Unchanged settings must not be written.");

            settings.WarningMinutes = 15;
            Assert(persistence.IsDirty(settings), "Edited settings should be dirty.");
            settings.WarningMinutes = 16; // Continuous edits collapse into the one next interval save.
            Assert(persistence.SaveIfChanged(settings) && writes == 1, "Changed settings should write once at the interval.");
            Assert(!persistence.SaveIfChanged(settings) && writes == 1, "Unchanged interval must not write again.");

            settings.Language = "ja"; // Normal unload flushes pending edits before the next 60-second tick.
            Assert(persistence.SaveIfChanged(settings) && writes == 2, "Final save did not flush pending edits.");
            var reloaded = PluginSettings.Load(path);
            Assert(reloaded.WarningMinutes == 16 && reloaded.Language == "ja", "Saved settings did not reload.");
            var persistedBytes = File.ReadAllBytes(path);

            var failing = new SettingsPersistence(path, reloaded, (target, bytes) => { throw new IOException("simulated save failure"); });
            reloaded.WarningMinutes = 19;
            AssertThrows<IOException>(() => failing.SaveIfChanged(reloaded), "Save failure was not surfaced.");
            Assert(failing.IsDirty(reloaded), "Failed save must retain dirty state for retry.");
            Assert(File.ReadAllBytes(path).SequenceEqual(persistedBytes), "Failed save damaged the existing settings file.");
            var retry = new SettingsPersistence(path, PluginSettings.Load(path), AtomicSettingsFile.Write);
            Assert(retry.IsDirty(reloaded) && retry.SaveIfChanged(reloaded), "A later retry should persist pending edits.");
            Assert(PluginSettings.Load(path).WarningMinutes == 19, "Retry did not persist settings.");
            Assert(!Directory.GetFiles(root, "*.tmp-*", SearchOption.TopDirectoryOnly).Any(), "Atomic save left temporary files behind.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void VerifyBackgroundTaskShutdown()
    {
        var group = new BackgroundTaskGroup();
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        Assert(group.TryStart(token => Task.Run(() => { entered.Set(); release.Wait(); })), "Background task did not start.");
        Assert(entered.Wait(TimeSpan.FromSeconds(5)), "Background task did not enter its work section.");
        var shutdown = Task.Run(() => group.StopAndWait());
        Assert(!shutdown.Wait(TimeSpan.FromMilliseconds(100)), "Shutdown returned while tracked work was still running.");
        release.Set();
        Assert(shutdown.Wait(TimeSpan.FromSeconds(5)), "Shutdown did not finish after work completed.");
        Assert(!group.TryStart(token => Task.CompletedTask), "New work was accepted after shutdown began.");
        group.Dispose(); entered.Dispose(); release.Dispose();

        var cancellable = new BackgroundTaskGroup();
        cancellable.TryStart(token => Task.Delay(Timeout.Infinite, token));
        cancellable.StopAndWait();
        cancellable.Dispose();
    }

    private static void VerifyCultureMappingAndSettingsCompatibility()
    {
        Assert(Localization.MapCulture(new CultureInfo("ja-JP")) == "ja", "ja mapping failed.");
        Assert(Localization.MapCulture(new CultureInfo("zh-TW")) == "zh-CN", "zh mapping failed.");
        Assert(Localization.MapCulture(new CultureInfo("ko-KR")) == "ko", "ko mapping failed.");
        Assert(Localization.MapCulture(new CultureInfo("fr-FR")) == "en", "unsupported culture must use English.");

        var first = new PluginSettings();
        Assert(first.InitializeLanguageIfMissing(new CultureInfo("ja-JP")), "First-run language should initialize.");
        Assert(first.Language == "ja", "First-run OS language was not applied.");
        Assert(!first.InitializeLanguageIfMissing(new CultureInfo("ko-KR")), "Saved language must not be overwritten.");
        Assert(first.Language == "ja", "Saved language changed unexpectedly.");

        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "old.xml");
            File.WriteAllText(path, "<?xml version=\"1.0\"?><PluginSettings><OverlayEnabled>true</OverlayEnabled><DutyOnly>true</DutyOnly><WarningMinutes>23</WarningMinutes></PluginSettings>", Encoding.UTF8);
            var loaded = PluginSettings.Load(path);
            Assert(loaded.PartyDutyOnly && loaded.PartyWarningMinutes == 23, "Migrate former shared settings");
            loaded.DutyOnly = false;
            loaded.WarningMinutes = 4;
            loaded.PartyOpacityPercent = 63;
            loaded.Save(path);
            loaded = PluginSettings.Load(path);
            Assert(!loaded.DutyOnly && loaded.PartyDutyOnly && loaded.WarningMinutes == 4 && loaded.PartyWarningMinutes == 23 &&
                loaded.PartyOpacityPercent == 63 && loaded.OpacityPercent == 94, "Independent overlay settings round trip");
            Assert(loaded.Language == null, "Old config must remain distinguishable as first-run language.");
            Assert(loaded.CheckUpdatesOnStartup, "New update setting must have a safe default.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void VerifyLocalizationFallback()
    {
        Assert(Localization.Get("unsupported", "TabSupport") == "Support", "Unsupported language fallback failed.");
        Assert(Localization.Get("ko", "FallbackProbe") == "English fallback", "Missing translation-key fallback failed.");
        Assert(Localization.Get("ja", "TabSupport") == "支援", "Japanese support tab is incorrect.");
        Assert(Localization.Get("zh-CN", "TabSupport") == "支持", "Chinese support tab is incorrect.");
        Assert(Localization.Get("ko", "TabSupport") == "후원", "Korean support tab is incorrect.");
        Assert(!Localization.MissingUserKeys("ja").Any(), "Japanese resources have missing user-facing keys.");
        Assert(!Localization.MissingUserKeys("zh-CN").Any(), "Chinese resources have missing user-facing keys.");
        Assert(!Localization.MissingUserKeys("ko").Any(), "Korean resources have missing user-facing keys.");
    }

    private static void VerifySemVersion()
    {
        SemVersion stable, older, prerelease;
        Assert(SemVersion.TryParse("v1.2.3", out stable), "v-prefixed SemVer failed.");
        Assert(SemVersion.TryParse("1.2.2", out older), "SemVer failed.");
        Assert(SemVersion.TryParse("1.2.3-beta.1", out prerelease), "Prerelease SemVer failed.");
        Assert(stable.CompareTo(older) > 0, "SemVer numeric comparison failed.");
        Assert(stable.CompareTo(prerelease) > 0, "Stable release must sort after prerelease.");
        Assert(!SemVersion.TryParse("release-one", out older), "Invalid SemVer was accepted.");
    }

    private static void VerifyReleaseParser()
    {
        var json = "[" +
            "{\"tag_name\":\"v1.3.0-beta.1\",\"draft\":false,\"prerelease\":true,\"assets\":[]}," +
            "{\"tag_name\":\"v1.2.1\",\"name\":\"Stable\",\"body\":\"Fixes\\nMore\",\"draft\":false,\"prerelease\":false," +
            "\"assets\":[{\"name\":\"FoodBuffOverlay-v1.2.1.zip\",\"browser_download_url\":\"https://github.com/o/r/releases/x.zip\",\"size\":123}]}," +
            "{\"tag_name\":\"v9.0.0\",\"draft\":true,\"prerelease\":false,\"assets\":[]}]";
        var releases = ReleaseParser.ParseStableReleases(json);
        Assert(releases.Count == 1 && releases[0].Version.ToString() == "1.2.1", "Stable release filtering failed.");
        Assert(releases[0].Notes == "Fixes More", "Release notes summary failed.");
        Assert(releases[0].Assets.Count == 1, "Release assets parsing failed.");
        Assert(UpdateService.EvaluateResponse(json, new Version(1, 2, 0)).Status == UpdateCheckStatus.UpdateAvailable, "Update-available evaluation failed.");
        Assert(UpdateService.EvaluateResponse(json, new Version(1, 2, 1)).Status == UpdateCheckStatus.UpToDate, "Up-to-date evaluation failed.");
        Assert(UpdateService.EvaluateResponse("not json", new Version(1, 2, 0)).Status == UpdateCheckStatus.Failed, "Malformed response was not contained.");
        Assert(UpdateService.EvaluateResponse("[]", new Version(1, 2, 0)).Status == UpdateCheckStatus.NoStableRelease, "No-release evaluation failed.");
        var networkFailure = UpdateService.CheckFromFetcherAsync(
            () => System.Threading.Tasks.Task.FromException<string>(new HttpRequestException("offline")), new Version(1, 2, 0)).GetAwaiter().GetResult();
        Assert(networkFailure.Status == UpdateCheckStatus.Failed, "Network failure was not contained.");
    }

    private static void VerifyHashAndZipSafety()
    {
        var root = TemporaryDirectory();
        try
        {
            var file = Path.Combine(root, "asset.zip");
            File.WriteAllText(file, "known content", Encoding.UTF8);
            var hash = UpdatePackageVerifier.ComputeSha256(file);
            Assert(UpdatePackageVerifier.VerifySha256(file, hash), "SHA-256 success path failed.");
            Assert(!UpdatePackageVerifier.VerifySha256(file, new string('0', 64)), "Corrupt asset hash was accepted.");
            Assert(UpdatePackageVerifier.FindManifestHash(hash + "  asset.zip", "asset.zip") == hash, "Manifest parsing failed.");
            AssertThrows<InvalidDataException>(() => UpdatePackageVerifier.SafeDestination(root, "../escape.dll"), "Zip Slip path was accepted.");
            Assert(UpdatePackageVerifier.SafeDestination(root, "folder/file.txt").StartsWith(Path.GetFullPath(root)), "Safe ZIP path failed.");

            var zip = Path.Combine(root, "bad.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create)) archive.CreateEntry("../escape.dll");
            AssertThrows<InvalidDataException>(() => UpdatePackageVerifier.ExtractValidated(zip, Path.Combine(root, "extract")), "Malicious ZIP extracted.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void VerifySupportLink()
    {
        ProcessStartInfo captured = null; string error;
        var result = SettingsControl.TryOpenSupportLink(info => captured = info, out error);
        Assert(result && error == null, "Injected link opener should succeed.");
        Assert(captured.FileName == "https://ko-fi.com/roxyz0501" && captured.UseShellExecute, "Support URL/default-browser setting is incorrect.");
        result = SettingsControl.TryOpenSupportLink(info => { throw new InvalidOperationException("browser failure"); }, out error);
        Assert(!result && error.Contains("browser failure"), "Browser launch exception was not contained.");
    }

    private sealed class PublicCheckHandler : HttpMessageHandler
    {
        public int ApiCalls;
        public string Location = UpdateConfiguration.RepositoryUrl + "/releases/tag/v1.5.1";
        public int Status = 403;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Head && request.RequestUri.AbsoluteUri == UpdateConfiguration.RepositoryUrl + "/releases/latest")
            {
                var response = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
                response.Headers.Location = new Uri(Location);
                return Task.FromResult(response);
            }
            Assert(request.RequestUri.AbsoluteUri == UpdateConfiguration.ReleasesApiUrl, "Unexpected request");
            ApiCalls++;
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)Status));
        }
    }

    private static void VerifyPublicCheck()
    {
        var handler = new PublicCheckHandler();
        using (var service = new UpdateService(handler))
        {
            Func<Version, UpdateCheckResult> check = version => service.CheckAsync(version, CancellationToken.None).GetAwaiter().GetResult();
            Assert(check(new Version(1, 5, 1)).Status == UpdateCheckStatus.UpToDate && handler.ApiCalls == 0, "Same release used API");
            foreach (var status in new[] { 403, 429 })
            {
                handler.Status = status;
                var available = check(new Version(1, 4, 0));
                Assert(available.Status == UpdateCheckStatus.UpdateAvailable && available.Release.Assets.Count == 2 &&
                    available.Release.Assets.All(a => a.DownloadUrl.StartsWith(UpdateConfiguration.RepositoryUrl + "/releases/download/v1.5.1/")), "Rate limit fallback");
            }
            foreach (var location in new[] { "https://github.com/other/project/releases/tag/v9.0.0", UpdateConfiguration.RepositoryUrl + "/releases/tag/v9.0.0-rc1" })
            {
                handler.Location = location;
                Assert(check(new Version(1, 0)).HttpStatus == 429, "Untrusted fallback accepted");
            }
        }
    }

    private static void VerifyLocalizedUi(string portalDll)
    {
        var settings = new PluginSettings { Language = "en", PartyPreview = true };
        using (var window = new Form { ClientSize = new System.Drawing.Size(360, 420), StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-16000,-16000), ShowInTaskbar = false })
        using (var page = new TabPage())
        using (var status = new Label())
        using (var control = new SettingsControl(settings))
        using (var partyOverlay = new PartyForm(settings))
        {
            var outer = new TabControl { Dock = DockStyle.Fill };
            window.Controls.Add(outer); outer.TabPages.Add(page); page.Controls.Add(control); window.Show();
            var tabs = Descendants(control).OfType<Roxyz.Act.UI.PluginTabs>().Single();
            var language = tabs.TabPages.OfType<Roxyz.Act.UI.PluginLanguagePage>().Single();
            var updates = tabs.TabPages.OfType<Roxyz.Act.UI.PluginUpdatePage>().Single();
            var support = tabs.TabPages[3];
            Assert(tabs.TabCount == 4 && tabs.TabPages[1] == language && tabs.TabPages[2] == updates, "Standalone tabs");
            Assert(Descendants(updates).OfType<LinkLabel>().Single().Text.Contains("food-buff-overlay"), "Repository link");
            tabs.AddContentPage(new TabPage("Extra"));
            Assert(tabs.TabPages[4] == support, "Dynamic page displaced Support");
            control.SettingsChanged += delegate { control.ApplyTo(settings); };
            var combo = Descendants(language).OfType<ComboBox>().Single();
            control.SetUpdateChecking();
            foreach (var index in new[] { 1, 2, 3, 0, 1 })
            {
                combo.SelectedIndex = index;
                string code = language.LanguageCode;
                Assert(settings.Language == code && updates.Text == Localization.Get(code, "TabUpdate") &&
                    support.Text == Localization.Get(code, "TabSupport"), "Standalone language");
                updates.SetLanguage(code);
                updates.SetLanguage(code);
                tabs.SelectedTab = updates; Application.DoEvents();
                using (var image = new System.Drawing.Bitmap(updates.Width, updates.Height)) updates.DrawToBitmap(image, updates.ClientRectangle);
            }

            var entry = new FoodBuffOverlayPlugin();
            Action<string,object> bind = (name,value) => entry.GetType().GetField(name,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(entry,value);
            bind("settings", settings); bind("control",control); bind("pluginPage",page); bind("status",status);
            if (portalDll != null)
            {
                var childTabs = System.Reflection.Assembly.LoadFrom(portalDll).GetType("RoxyzsActPlugin.ChildTabs",true);
                childTabs.GetMethod("HideManagementPages",System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(null,new object[]{page});
                Assert(tabs.TabCount == 2 && !tabs.TabPages.Contains(updates) && !tabs.TabPages.Contains(language) && !tabs.TabPages.Contains(support), "Portal management page filtering");
            }
            bind("partyForm", partyOverlay);
            var original = PluginSettings.Serialize(settings);
            foreach (var code in new[] { "ko", "en", "zh-CN", "ja", "en", "en" })
            {
                entry.SetHostedLanguage(code);
                control.ApplyTo(settings);
                Assert(settings.DisplayLanguage == code && settings.Language == "ja" && PluginSettings.Serialize(settings).SequenceEqual(original), "Hosted language leaked into config");
                Assert(partyOverlay.AccessibleDescription.Contains(Localization.Get(code, "OverlayMissing")), "Hosted party overlay translation");
                Assert(status.Text == Localization.Get(code, "Started") && Descendants(updates).Any(x => x.Text == Localization.Get(code, "Checking")), "Hosted status translation");
            }
            entry.SetHostedLanguage(null);
            Assert(language.LanguageCode == "ja" && settings.DisplayLanguage == "ja", "Restore standalone language");
        }
    }

    private sealed class SampleMember
    {
        public uint ID { get; set; }
        public byte type => 1;
        public int PartyType { get; set; }
        public string Name => "Player" + ID;
        public object[] NetworkBuffs { get; set; } = Array.Empty<object>();
    }
    private sealed class FieldBuff
    {
        public ushort BuffID = 48;
        public double Duration = 750;
        public DateTime Timestamp;
    }
    private sealed class SampleRepo
    {
        public List<SampleMember> Members = new List<SampleMember>();
        public uint PlayerId = 1;
        public int Lists, ClockReads;
        public DateTime Now = DateTime.Now;
        public uint Player() => PlayerId;
        public DateTime Clock() { ClockReads++; return Now; }
        public List<SampleMember> Combatants() { Lists++; return Members; }
        public uint Zone { get; set; }
        public uint Territory() => Zone;
    }
    private static void VerifyParty()
    {
        var repo = new SampleRepo();
        var source = new FfxivDataSource();
        Action<string,object> bind = (name,value) => typeof(FfxivDataSource).GetField(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(source,value);
        bind("repository",repo);
        bind("getPlayerId",typeof(SampleRepo).GetMethod("Player"));
        bind("getCombatants",typeof(SampleRepo).GetMethod("Combatants"));
        bind("getServerTimestamp",typeof(SampleRepo).GetMethod("Clock"));
        bind("territory",typeof(SampleRepo).GetMethod("Territory"));
        bind("resources",typeof(SampleRepo).GetMethod("Territory"));
        bind("duties",new Dictionary<uint,string>{{42,"Duty"}});
        repo.Members.Add(new SampleMember{ID=1});
        repo.Members.Add(new SampleMember{ID=2,PartyType=2});
        source.Read(12,false,true,false);
        Assert(source.Party.Count==0,"Solo/alliance must be hidden");
        repo.Members.Add(new SampleMember{ID=3,PartyType=1});
        source.Read(12,true,true,true);
        Assert(!source.InDuty && source.Party.Count==0,"Outside duty");
        source.Read(12,true,true,false);
        Assert(!source.InDuty && source.Party.Count == 2, "Personal duty filter must not hide the party");
        source.Read(12,false,true,true);
        Assert(!source.InDuty && source.Party.Count == 0, "Independent party duty filter");
        repo.Zone=42;
        source.Read(12,true,true,true);
        Assert(source.InDuty && source.Party.Select(x=>x.Item1).SequenceEqual(new uint[]{1,3}),"Party roster");
        source.Read(12,true,false,false);
        Assert(source.Party.Count==0,"Party disabled");
        Assert(repo.ClockReads == 0, "Empty buffs should not query server time");
        repo.Members[0].NetworkBuffs = new object[] { new FieldBuff { Timestamp = repo.Now.AddSeconds(-30) } };
        repo.Members[2].NetworkBuffs = new object[] { new { BuffID = 3 }, new { BuffID = 48, Duration = 1800, Timestamp = repo.Now } };
        var own = source.Read(12, true, true, true);
        Assert(repo.ClockReads == 1 && own.Remaining == TimeSpan.FromMinutes(12) &&
            own.Condition == FoodBuffCondition.Expiring && source.Party[1].Item3.Remaining == TimeSpan.FromMinutes(30),
            "Use one timestamp for the player and party, supporting both buff fields and properties");
        repo.Now = repo.Now.AddSeconds(1);
        Assert(source.Read(12, true, true, true).Remaining == TimeSpan.FromSeconds(719) && repo.ClockReads == 2,
            "Each poll should read fresh server time");
        var lists = repo.Lists;
        repo.PlayerId = 0;
        Assert(source.Read(12, true, true, true).Condition == FoodBuffCondition.Unavailable &&
            repo.Lists == lists && source.Party.Count == 0, "Logout should drop the roster without reading combatants");
    }

    private static void VerifyRepositoryIsConfigured()
    {
        Assert(UpdateConfiguration.IsConfigured, "The published update repository must be configured.");
        Assert(UpdateConfiguration.ReleasesApiUrl == "https://api.github.com/repos/Roxyz0501/food-buff-overlay/releases?per_page=10",
            "The update API must point to the plugin's real repository.");
        Assert(UpdateService.CheckFromFetcherAsync(() => throw new HttpRequestException("offline"), new Version(1, 2, 0)).Result.Status == UpdateCheckStatus.Failed,
            "Network failures must be contained after repository configuration.");
        UpdateService.EnsureAllowedUri(new Uri("https://api.github.com/repos/o/r/releases"), true);
        UpdateService.EnsureAllowedUri(new Uri("https://github.com/o/r/releases/download/v/a.zip"), false);
        AssertThrows<InvalidDataException>(() => UpdateService.EnsureAllowedUri(new Uri("http://github.com/o/r/a.zip"), false), "HTTP URL was accepted.");
        AssertThrows<InvalidDataException>(() => UpdateService.EnsureAllowedUri(new Uri("https://example.com/a.zip"), false), "Arbitrary host was accepted.");
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }

    private static string TemporaryDirectory() { var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-temp", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void AssertThrows<T>(Action action, string message) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException(message);
    }
}
