using Microsoft.Extensions.Logging;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TiaMcpServer.Siemens
{
    // Background warm-up of the code search text cache (see ReadSearchText in
    // Portal.Software.Search.cs).
    //
    // The first FindInCode / FindRepeatedInstanceCalls over a whole PLC exports every block once:
    // on a large test PLC that was 12 calls and about 8 minutes (live 2026-12-16), all
    // of it while the client waited. After 'Connect' (and 'OpenTiaProject', 'GoOffline') this walks
    // the blocks and PLC data types of every PLC software in the background and exports the ones
    // whose kept text is missing or older than the object's ModifiedDate, so the first search
    // already finds most of the text on disk.
    //
    // Openness cannot export in parallel, so it is one object at a time, each step under the
    // instance's Gate like a request. A step is taken only when no request waits for the Gate and
    // the last request ended at least QuietTime ago: a client's burst of calls runs as before, and
    // a request arriving mid-step waits for that one export only (about a second).
    //
    // Stops for good on: Disconnect, another project opened, TIA Portal refusing exports because
    // the PLC is online (status says so; GoOffline starts it again). The server option
    // Off by default (since 2026-12-25); the server option '--cache-warmup' turns it on
    // ('--no-cache-warmup' still turns it off and wins). GetState shows its status.
    //
    // Callers: McpServer.Connect, OpenTiaProject, GoOffline; McpServer.GetState for the status.
    // Affected API: additive - GetState gets a 'cacheWarmup' field. File I/O: the existing cache
    // folder %TEMP%\TiaMcpServerCache\search.
    public partial class Portal
    {
        /// <summary>On only with the server option '--cache-warmup' (and without '--no-cache-warmup').</summary>
        public static bool CacheWarmupEnabled { get; set; } = false;

        private static readonly TimeSpan WarmupQuietTime = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan WarmupPoll = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan WarmupPause = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan WarmupStartDelay = TimeSpan.FromSeconds(3);

        private readonly ConcurrentDictionary<int, CacheWarmupRun> _warmups = new();

        /// <summary>
        /// Starts the warm-up for an attached instance unless one is already running there. Never
        /// throws and never waits: the caller is a tool that must answer right away.
        /// </summary>
        public void StartCacheWarmup(int portalId, bool onlyIfPausedOnline = false)
        {
            if (!CacheWarmupEnabled || !_contexts.TryGetValue(portalId, out var context))
            {
                return;
            }

            lock (_warmups)
            {
                if (_warmups.TryGetValue(portalId, out var previous))
                {
                    if (!previous.IsFinished)
                    {
                        return;
                    }

                    if (onlyIfPausedOnline && !previous.StoppedOnline)
                    {
                        return;
                    }
                }
                else if (onlyIfPausedOnline)
                {
                    return;
                }

                var run = new CacheWarmupRun();
                _warmups[portalId] = run;

                _ = Task.Run(() => RunCacheWarmupAsync(context, run));
            }
        }

        /// <summary>For GetState: one line on the warm-up of the instance, null when none ran.</summary>
        public string? DescribeCacheWarmup(int? portalId)
        {
            if (!CacheWarmupEnabled)
            {
                return "off (default; start the server with --cache-warmup to turn it on)";
            }

            if (portalId is not int id || !_warmups.TryGetValue(id, out var run))
            {
                return null;
            }

            return run.Describe();
        }

        private async Task RunCacheWarmupAsync(PortalContext context, CacheWarmupRun run)
        {
            try
            {
                await Task.Delay(WarmupStartDelay).ConfigureAwait(false);

                string? project = null;
                var softwarePaths = new List<string>();

                if (!await WarmupStepAsync(context, run, () =>
                    {
                        RefreshProject(context);
                        project = context.Project?.Path?.FullName;

                        if (project != null)
                        {
                            foreach (var path in GetSoftwarePaths())
                            {
                                if (IsPlcSoftware(path))
                                {
                                    softwarePaths.Add(path);
                                }
                            }
                        }
                    }).ConfigureAwait(false))
                {
                    return;
                }

                if (project == null)
                {
                    run.Finish("no project open");
                    return;
                }

                run.Project = project;

                // Groups are listed one per step (listing all ~800 blocks at once held the instance
                // for tens of seconds); objects found go to the queue below.
                var groups = new Queue<(string Software, object Group)>();
                var targets = new Queue<(string Software, object Item)>();

                foreach (var softwarePath in softwarePaths)
                {
                    var software = softwarePath;

                    if (!await WarmupStepAsync(context, run, () => EnqueueRootGroups(software, groups)).ConfigureAwait(false))
                    {
                        return;
                    }
                }

                run.State = "running";

                while (groups.Count > 0 || targets.Count > 0)
                {
                    var stepOk = true;

                    if (groups.Count > 0)
                    {
                        var (software, group) = groups.Dequeue();
                        stepOk = await WarmupStepAsync(context, run, () =>
                        {
                            CheckSameProject(context, project);
                            ListWarmupGroup(software, group, groups, targets, run);
                        }).ConfigureAwait(false);
                    }
                    else
                    {
                        var (software, item) = targets.Dequeue();
                        stepOk = await WarmupStepAsync(context, run, () =>
                        {
                            CheckSameProject(context, project);
                            WarmOne(software, item, run);
                        }).ConfigureAwait(false);
                    }

                    if (!stepOk)
                    {
                        return;
                    }

                    await Task.Delay(WarmupPause).ConfigureAwait(false);
                }

                run.Finish("done");
                _logger?.LogInformation("Cache warm-up on instance {PortalId}: {Status}", context.Id, run.Describe());
            }
            catch (Exception ex)
            {
                run.Finish("stopped: " + ex.Message);
                _logger?.LogDebug(ex, "Cache warm-up on instance {PortalId} stopped", context.Id);
            }
        }

        /// <summary>
        /// Waits for a quiet moment, then runs one step under the instance's Gate and the shared
        /// Openness lock. False when the run has ended (the run's status says why).
        /// </summary>
        private async Task<bool> WarmupStepAsync(PortalContext context, CacheWarmupRun run, Action step)
        {
            while (true)
            {
                if (context.IsDisposed)
                {
                    run.Finish("stopped: disconnected");
                    return false;
                }

                if (context.Waiting == 0 && DateTime.UtcNow - context.LastRequestEnd >= WarmupQuietTime &&
                    await context.Gate.WaitAsync(0).ConfigureAwait(false))
                {
                    // a request may have started waiting between the check and the take
                    if (context.Waiting == 0)
                    {
                        break;
                    }

                    context.Gate.Release();
                }

                await Task.Delay(WarmupPoll).ConfigureAwait(false);
            }

            try
            {
                if (context.IsDisposed)
                {
                    run.Finish("stopped: disconnected");
                    return false;
                }

                _scoped.Value = context;

                Operation.RunQuiet(() =>
                {
                    step();
                    return true;
                });

                return true;
            }
            catch (WarmupStop stop)
            {
                run.Finish(stop.Message, stop.Online);
                return false;
            }
            finally
            {
                _scoped.Value = null;
                context.Gate.Release();
            }
        }

        private void CheckSameProject(PortalContext context, string project)
        {
            if (!string.Equals(context.Project?.Path?.FullName, project, StringComparison.OrdinalIgnoreCase))
            {
                throw new WarmupStop("stopped: another project was opened", false);
            }
        }

        private bool IsPlcSoftware(string softwarePath)
        {
            try
            {
                return GetPlcSoftware(softwarePath) != null;
            }
            catch
            {
                return false;
            }
        }

        private void EnqueueRootGroups(string softwarePath, Queue<(string Software, object Group)> groups)
        {
            var software = GetPlcSoftware(softwarePath);

            if (software?.BlockGroup != null)
            {
                groups.Enqueue((softwarePath, software.BlockGroup));
            }

            if (software?.TypeGroup != null)
            {
                groups.Enqueue((softwarePath, software.TypeGroup));
            }
        }

        private static void ListWarmupGroup(string softwarePath, object group,
            Queue<(string Software, object Group)> groups, Queue<(string Software, object Item)> targets, CacheWarmupRun run)
        {
            try
            {
                if (group is PlcBlockGroup blockGroup)
                {
                    foreach (var block in blockGroup.Blocks)
                    {
                        // inconsistent objects cannot be exported; FindInCode lists them as unsearchable
                        if (block != null && block.IsConsistent)
                        {
                            targets.Enqueue((softwarePath, block));
                            run.AddFound();
                        }
                    }

                    foreach (var sub in blockGroup.Groups)
                    {
                        groups.Enqueue((softwarePath, sub));
                    }
                }
                else if (group is PlcTypeGroup typeGroup)
                {
                    foreach (var type in typeGroup.Types)
                    {
                        if (type != null && type.IsConsistent)
                        {
                            targets.Enqueue((softwarePath, type));
                            run.AddFound();
                        }
                    }

                    foreach (var sub in typeGroup.Groups)
                    {
                        groups.Enqueue((softwarePath, sub));
                    }
                }
            }
            catch (Exception)
            {
                // a group deleted meanwhile: skip it
                run.AddFailed();
            }
        }

        private void WarmOne(string softwarePath, object item, CacheWarmupRun run)
        {
            var block = item as PlcBlock;
            var type = item as PlcType;
            string path;
            DateTime stamp;

            try
            {
                path = block != null ? GetBlockPath(block) : GetTypePath(type!);
                stamp = block?.ModifiedDate ?? type!.ModifiedDate;
            }
            catch (Exception)
            {
                // deleted since it was listed
                run.AddFailed();
                return;
            }

            run.Current = path;

            if (HasFreshSearchText(softwarePath, path, stamp))
            {
                run.AddFresh();
                return;
            }

            try
            {
                ReadSearchText(softwarePath, path, block, type, out _);
                run.AddExported();
            }
            catch (Exception ex) when (IsOnlineRefusal(ex))
            {
                throw new WarmupStop("paused: PLC online, TIA Portal exports nothing online (GoOffline starts it again)", true);
            }
            catch (Exception)
            {
                // know-how protected or refused: FindInCode reports these itself
                run.AddFailed();
            }
        }

        private sealed class WarmupStop : Exception
        {
            public WarmupStop(string message, bool online) : base(message)
            {
                Online = online;
            }

            public bool Online { get; }
        }

        private sealed class CacheWarmupRun
        {
            private int _found;
            private int _fresh;
            private int _exported;
            private int _failed;
            private volatile string _state = "starting";
            private volatile string? _current;
            private DateTime? _finishedAt;

            public DateTime StartedAt { get; } = DateTime.Now;
            public string? Project { get; set; }
            public string State { get => _state; set => _state = value; }
            public string? Current { get => _current; set => _current = value; }
            public bool IsFinished { get; private set; }
            public bool StoppedOnline { get; private set; }

            public void AddFound() => Interlocked.Increment(ref _found);
            public void AddFresh() => Interlocked.Increment(ref _fresh);
            public void AddExported() => Interlocked.Increment(ref _exported);
            public void AddFailed() => Interlocked.Increment(ref _failed);

            public void Finish(string state, bool online = false)
            {
                if (IsFinished)
                {
                    return;
                }

                _finishedAt = DateTime.Now;
                StoppedOnline = online;
                _state = state;
                _current = null;
                IsFinished = true;
            }

            public string Describe()
            {
                var done = _fresh + _exported + _failed;
                var minutes = ((_finishedAt ?? DateTime.Now) - StartedAt).TotalMinutes;
                var counts = $"{done}/{_found} objects ({_fresh} already cached, {_exported} exported" +
                             (_failed > 0 ? $", {_failed} unreadable" : string.Empty) + $"), {minutes:0.0} min";

                return IsFinished || _state != "running"
                    ? $"{_state}: {counts}"
                    : $"running: {counts}" + (_current != null ? $", at '{_current}'" : string.Empty) +
                      ". Code searches already use what is cached; requests go first";
            }
        }
    }
}
