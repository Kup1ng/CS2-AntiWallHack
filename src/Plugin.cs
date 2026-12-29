using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.Plugins;
using Microsoft.Extensions.Logging;

namespace AntiWallHack;

[PluginMetadata(Id = "AntiWallHack", Name = "AntiWallHack", Version = "1.0.7-csclub.1", Author = "M1K@c", Description = "Server-side visibility and smoke filtering for enemies.")]
public sealed partial class Plugin : BasePlugin
{
    private Config config = new();

    private PlayerVisibility? visibility;
    private TransmitHook? transmitHook;
    private IConVar? dontTransmit;

    private string? previousConvarValue;

    private readonly Fallback fallback = new();
    private bool roundEnded;
    private VisibilityLoader? maps;
    private SightLoader? sights;
    private string mapName = "";
    private bool mapLoaded;
    private bool physicsReady;
    private bool mapUnloading;

    public Plugin(ISwiftlyCore core) : base(core){}

    public override void Load(bool hotReload)
    {
        LoadConfig();

        visibility = new PlayerVisibility(Core, config);
        string mapsDirectory = Path.Combine(Core.PluginPath, "resources", "maps");
        Directory.CreateDirectory(mapsDirectory);
        maps = new VisibilityLoader(Core.GameFilesDirectory, mapsDirectory, message => Core.Logger.LogInformation("{Message}", message), config.Debug);
        sights = new SightLoader(Core.GameFilesDirectory, Path.Combine(Core.PluginPath, "sight"), config.Enabled && config.UseSightTree, message => Core.Logger.LogInformation("{Message}", message), SightWarmUp.Run);

        try
        {
            ConfigureTransmitConvar();
            transmitHook = new TransmitHook(Core, OnTransmit, OnFailure);
            RegisterEvents();
            RegisterCommands();
            
            if (hotReload)
            {
                SetEngineMap(Core.Engine.GlobalVars.MapName.ToString());
                physicsReady = mapLoaded && Core.EntitySystem.GetGameRules() != null;
            }
        }
        catch
        {
            Unload();
            throw;
        }
    }

    private void ConfigureTransmitConvar()
    {
        dontTransmit ??= Core.ConVar.FindAsString("sv_enable_donttransmit");

        if (dontTransmit == null)
        {
            Core.Logger.LogInformation("sv_enable_donttransmit is not exposed by this server. Skipping the optional convar workaround.");
            return;
        }

        previousConvarValue ??= dontTransmit.ValueAsString;
        dontTransmit.ValueAsString = "0";
    }

    private unsafe void OnTransmit(nint infos, int count)
    {
        TestSwitches.TransmitSeen = true;

        if (fallback.Stopped || !config.Enabled || visibility == null || infos == 0 || count is < 1 or > 64)
            return;

        long gate = Perf.Start();

        // The newer 1.0.5 build checks the engine's map identity before it reads the VIS map (see CheckRuntimeMap).
        if (!CheckRuntimeMap() || !Ready)
            return;

        // Null when only the sight tree is there: then the older check, which needs the table, never runs.
        var map = maps?.Current;

        if (!Config.CanFilterWithConvar(dontTransmit?.ValueAsString))
        {
            ResetFilter();
            return;
        }

        var rules = Core.EntitySystem.GetGameRules();
        Perf.Stop(PerfSection.Gate, gate);

        if (rules == null || rules.WarmupPeriod || rules.FreezePeriod || roundEnded)
        {
            ResetFilter();
            return;
        }

        int tick = Core.Engine.GlobalVars.TickCount;

        long begin = Perf.Start();
        visibility.BeginFrame(tick, map);
        Perf.Stop(PerfSection.BeginFrame, begin);
        compare?.BeginPass(visibility);

        long evaluate = Perf.Start();

        // A fresh reverse-direction reveal can cancel an earlier hide in this batch.
        for (int offset = 0; offset < count; offset++)
        {
            int index = (offset + (tick & int.MaxValue) % count) % count;
            if (TransmitInfo.TryRead(((nint*)infos)[index], out int recipient, out _, out _))
            {
                visibility.EvaluateViewer(recipient, tick, map);
            }
        }

        if (TestSwitches.BotViewers)
            visibility.EvaluateBots(tick, map);

        visibility.EndEvaluate();
        Perf.Stop(PerfSection.Evaluate, evaluate);

        for (int i = 0; i < count; i++)
        {
            if (!TransmitInfo.TryRead(((nint*)infos)[i], out int slot, out nint primary, out nint suppressed))
                continue;

            long hidden = Perf.Start();
            bool filtered = visibility.TryGetHidden(slot, tick, out var indices);
            Perf.Stop(PerfSection.Hidden, hidden);
            compare?.Capture(slot, filtered, indices);
            if (!filtered)
                continue;

            long withhold = Perf.Start();
            int withheld = 0;

            foreach (int index in indices)
            {
                if (TransmitMask.Withhold((uint*)primary, (uint*)suppressed, index))
                    withheld++;
            }

            Perf.Stop(PerfSection.Withhold, withhold, PerfCounter.Withheld, withheld);
        }

        // awh_peek (test only): reads this pass's withhold decisions; when off, this static test is its only cost.
        if (PeekProbe.Active)
            RunPeek(map, tick);

        // awh_compare: upstream's pipeline on the same pass, after every withhold above (reads only, never throws).
        if (map != null)
            compare?.RunTransmit(infos, count, tick, map, visibility);
    }

    // Test only (awh_test_bot_viewers 2): OnTransmit's evaluation and TryGetHidden for bot viewers, timed as a transmit
    // call with 0 recipients, on a tick when CS2 sent no snapshot (no human, no CSTV). It withholds nothing.
    private void DriveFromTick()
    {
        if (fallback.Stopped || !config.Enabled || visibility == null)
            return;

        Perf.BeginTransmit();
        try
        {
            // The same map check as OnTransmit (inside the timed, guarded part, as there), so bot tests see the same map state.
            if (!CheckRuntimeMap() || !Ready)
                return;

            var map = maps?.Current;

            var rules = Core.EntitySystem.GetGameRules();
            if (rules == null || rules.WarmupPeriod || rules.FreezePeriod || roundEnded)
            {
                ResetFilter();
                return;
            }

            int tick = Core.Engine.GlobalVars.TickCount;

            long begin = Perf.Start();
            visibility.BeginFrame(tick, map);
            Perf.Stop(PerfSection.BeginFrame, begin);
            compare?.BeginPass(visibility);

            long evaluate = Perf.Start();
            visibility.EvaluateBots(tick, map);
            visibility.EndEvaluate();
            Perf.Stop(PerfSection.Evaluate, evaluate);

            // The recipient half too (TryGetHidden per bot slot, timed as hidden), without withholding: there are no infos.
            visibility.MeasureHiddenForBots(tick, compare);

            if (PeekProbe.Active)
                RunPeek(map, tick);

            if (map != null)
                compare?.RunTick(tick, map, visibility);
        }
        catch (Exception error)
        {
            OnFailure(error);
        }
        finally
        {
            Perf.EndTransmit(0);
        }
    }

    // An error that got out of a pass. Nothing of the pass is running any more, so the tree may be let go of here.
    private void OnFailure(Exception error)
    {
        switch (fallback.Fail(visibility?.Tree != null))
        {
            case FallbackStep.OlderCheck:
                Core.Logger.LogError(error, "[AntiWallHack] The check with the sight tree failed.");
                GiveUpTree($"its check failed ({error.GetType().Name})");
                break;

            case FallbackStep.Stop:
                Core.Logger.LogError(error, "AntiWallHack filtering stopped. Players remain visible until the map changes or the plugin is reloaded.");
                break;
        }

        ResetFilter();
    }

    // The map goes on with the older check.
    private void GiveUpTree(string reason)
    {
        lineTest = null;
        visibility?.UseTree(null);
        sights?.Refuse(reason);
    }

    // Every reset of the filter. While awh_compare is on, the upstream reference is reset at the same moment.
    private void ResetFilter()
    {
        visibility?.Reset();
        compare?.OnReset();
        // A stopped probe stays frozen at `off` for status/report; `awh_peek on` always builds a new one.
        if (PeekProbe.Active)
            peek?.OnFilterReset();
    }

    public override void Unload()
    {
        transmitHook?.Dispose();
        transmitHook = null;

        UnregisterEvents();
        UnregisterCommands();
        maps?.Dispose();
        maps = null;

        ResetFilter();
        visibility?.UseTree(null);
        sights?.Dispose();
        sights = null;
        compare = null;
        PeekProbe.Active = false;
        peek = null;

        if (previousConvarValue != null && dontTransmit != null && Config.CanFilterWithConvar(dontTransmit.ValueAsString))
        {
            dontTransmit.ValueAsString = previousConvarValue;
        }
    }
}



