using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

public sealed partial class Plugin
{
    private readonly List<Guid> eventHooks = [];

    // The newer 1.0.5 build's last Debug identity line, so each distinct line is logged once.
    private string lastIdentityDiagnostic = "";

    // CheckRuntimeMap's last ResolveRuntime inputs and result (fork speed work). ResolveRuntime is a pure function of its
    // three strings, so equal inputs give an equal result and the call (Token, Split, Resolve: allocations on every pass)
    // is skipped. Null until the first call.
    private string? runtimeCurrent;
    private string? runtimeMap;
    private string? runtimeAddon;
    private string? runtimeResolved;

    private void RegisterEvents()
    {
        Core.Event.OnMapLoad += OnMapLoad;
        Core.Event.OnMapUnload += OnMapUnload;
        Core.Event.OnWorldUpdate += OnWorldUpdate;
        Core.Event.OnTick += OnGameTick;
        
        eventHooks.Add(Core.GameEvent.HookPost<EventPlayerSpawn>(OnPlayerSpawn));
        eventHooks.Add(Core.GameEvent.HookPost<EventPlayerDeath>(OnPlayerDeath));
        eventHooks.Add(Core.GameEvent.HookPost<EventPlayerDisconnect>(OnPlayerDisconnect));
        eventHooks.Add(Core.GameEvent.HookPost<EventRoundStart>(OnRoundStart));
        eventHooks.Add(Core.GameEvent.HookPost<EventRoundEnd>(OnRoundEnd));
        eventHooks.Add(Core.GameEvent.HookPost<EventHegrenadeDetonate>(OnHeDetonate));
        eventHooks.Add(Core.GameEvent.HookPost<EventServerSpawn>(OnServerSpawn));
    }

    private void UnregisterEvents()
    {
        Core.Event.OnMapLoad -= OnMapLoad;
        Core.Event.OnMapUnload -= OnMapUnload;
        Core.Event.OnWorldUpdate -= OnWorldUpdate;
        Core.Event.OnTick -= OnGameTick;

        foreach (var eventId in eventHooks)
            Core.GameEvent.Unhook(eventId);

        eventHooks.Clear();
    }

    // Release 1.0.5: spawn, death and disconnect invalidate only that player (94270dd and 1.0.4 reset the whole filter).
    private HookResult OnPlayerSpawn(EventPlayerSpawn e) => ResetPlayer(e.UserIdController);

    private HookResult OnHeDetonate(EventHegrenadeDetonate e)
    {
        // Release 1.0.5 records a detonation only while the filter runs (not stopped, enabled, VIS or sight tree loaded).
        if (fallback.Stopped || !config.Enabled || !Ready || visibility == null)
            return HookResult.Continue;

        // Read once (in upstream's argument order) so the awh_compare reference gets exactly the real one's values.
        System.Numerics.Vector3 center = new(e.X, e.Y, e.Z);
        float time = Core.Engine.GlobalVars.CurrentTime;
        visibility.OnSmokeExplosion(center, time);
        compare?.OnSmokeExplosion(center, time);
        return HookResult.Continue;
    }

    private HookResult OnPlayerDeath(EventPlayerDeath e) => ResetPlayer(e.UserIdController);
    private HookResult OnPlayerDisconnect(EventPlayerDisconnect e) => ResetPlayer(e.UserIdController);

    // Release 1.0.5's ResetPlayer: the event's controller, if valid, names the player whose slot is invalidated at the
    // current tick. While awh_compare is on, the reference is invalidated at the same moment with the same values.
    private HookResult ResetPlayer(CCSPlayerController? controller)
    {
        var player = controller != null && controller.IsValid ? Core.PlayerManager.GetPlayerFromController(controller) : null;

        if (player != null && visibility != null)
        {
            int slot = player.PlayerID;
            int tick = Core.Engine.GlobalVars.TickCount;
            visibility.InvalidatePlayer(slot, tick);
            compare?.OnInvalidatePlayer(slot, tick);

            if (PeekProbe.Active)
                peek?.OnInvalidate(slot);
        }

        return HookResult.Continue;
    }

    private HookResult OnRoundStart(EventRoundStart _)
    {
        roundEnded = false;
        return ResetVisibility();
    }

    private HookResult OnRoundEnd(EventRoundEnd _)
    {
        roundEnded = true;
        return ResetVisibility();
    }

    private HookResult ResetVisibility()
    {
        ResetFilter();
        return HookResult.Continue;
    }

    private void OnMapLoad(IOnMapLoadEvent e)
    {
        roundEnded = false;
        ResetFilter();
        ConfigureTransmitConvar();

        // Release 1.0.5: keep the map OnServerSpawn or OnTick already resolved (same last path segment, physics ready).
        // The newer 1.0.5 build also re-resolves a workshop path whose identity differs from the current one.
        if (!physicsReady || (e.MapName.StartsWith("workshop/", StringComparison.Ordinal) && MapIdentity.Resolve(e.MapName) != mapName) || mapName.Split('/')[^1] != e.MapName.Split('/')[^1])
        {
            SetEngineMap(e.MapName);
        }
    }

    private void OnMapUnload(IOnMapUnloadEvent _)
    {
        ResetFilter();
        mapLoaded = false;
        mapUnloading = true;
        physicsReady = false;
        mapName = "";
        ChangeMap("");
    }

    private HookResult OnServerSpawn(EventServerSpawn e)
    {
        SetMap(e.MapName, e.AddonName);
        physicsReady = mapLoaded;
        return HookResult.Continue;
    }

    // The filter has something to work with: the map's VIS table, its sight tree, or both.
    private bool Ready => maps?.Current != null || sights?.Current != null;

    private void SetMap(string name, string addon)
    {
        // The newer 1.0.5 build: while a VIS map is loaded, a name resolves against the current identity (ResolveRuntime),
        // and one that resolves to nothing only resets the filter and keeps the loaded map.
        string identity = Ready ? MapIdentity.ResolveRuntime(mapName, name, addon) : MapIdentity.Resolve(name, addon == "0" ? "" : addon);

        if (identity.Length == 0 && Ready)
        {
            ResetFilter();
            return;
        }

        mapUnloading = false;
        mapLoaded = identity.Length != 0;

        if (mapName == identity)
        {
            return;
        }
        mapName = identity;
        physicsReady = false;
        ChangeMap(identity);
        ResetFilter();

        if (config.Enabled)
        {
            maps?.Tick(false, Environment.TickCount64);
            sights?.Tick(Environment.TickCount64);
        }
    }

    // Both loaders go to the new map together. The filter lets go of the old tree first: the loader frees its memory.
    private void ChangeMap(string identity)
    {
        lineTest = null;
        fallback.NewMap();
        visibility?.UseTree(null);
        sights?.ChangeMap(identity);
        maps?.ChangeMap(identity);
    }

    // Release 1.0.5: a map named by the engine, resolved against the game files (stock map or workshop id hint).
    private void SetEngineMap(string name)
    {
        SetMap(MapIdentity.ResolveEngineMap(Core.GameFilesDirectory, name, Core.Engine.WorkshopId), "");
    }

    // The newer 1.0.5 build's CheckRuntimeMap, run at the top of every pass (OnTransmit, and DriveFromTick for bot tests):
    // the engine's current map name and workshop id must resolve to the loaded identity, or the pass is skipped. Nothing
    // resolved resets the filter; a different identity switches the map (SetMap). The Debug line names maps only.
    private bool CheckRuntimeMap()
    {
        if (mapUnloading)
        {
            return false;
        }

        string map = Core.Engine.GlobalVars.MapName.ToString();
        string workshopId = Core.Engine.WorkshopId;
        string resolved = Ready ? ResolveRuntime(mapName, map, map.StartsWith("workshop/", StringComparison.Ordinal) ? "" : workshopId) : MapIdentity.ResolveEngineMap(Core.GameFilesDirectory, map, workshopId);

        if (config.Debug)
        {
            string line = $"VIS identity current={mapName} map={map} addon={workshopId} resolved={resolved}";

            if (line != lastIdentityDiagnostic)
            {
                Core.Logger.LogInformation("{Message}", line);
                lastIdentityDiagnostic = line;
            }
        }

        if (resolved.Length == 0)
        {
            ResetFilter();
            return false;
        }

        if (resolved != mapName)
        {
            SetMap(resolved, "");
            return false;
        }

        return true;
    }

    // MapIdentity.ResolveRuntime, memoized on its inputs (compared by content, ordinal). The ResolveEngineMap branch is not
    // memoized: it depends on the file system (File.Exists), as in the newer 1.0.5 build.
    private string ResolveRuntime(string current, string map, string addon)
    {
        if (runtimeResolved == null || current != runtimeCurrent || map != runtimeMap || addon != runtimeAddon)
        {
            runtimeResolved = MapIdentity.ResolveRuntime(current, map, addon);
            runtimeCurrent = current;
            runtimeMap = map;
            runtimeAddon = addon;
        }

        return runtimeResolved;
    }

    private void OnWorldUpdate()
    {
        long started = Perf.Start();
        UpdateWorld();
        Perf.Stop(PerfSection.WorldUpdate, started);
    }

    private void UpdateWorld()
    {
        if (!config.Enabled || maps == null || !mapLoaded)
        {
            return;
        }

        // Server spawn or a processed game tick establishes readiness. World
        // components are not a reliable readiness signal in the managed entity cache.
        // Poll and publish here even when an empty server is hibernating.
        var previous = maps.Current;
        maps.Needed = sights?.Current == null || compare != null;
        maps.Tick(physicsReady, Environment.TickCount64);

        if (UpdateTree() || !ReferenceEquals(previous, maps.Current))
        {
            ResetFilter();
        }
    }

    // Gives the filter a tree that has just been loaded, and takes away one the live audit has found wrong. This is the
    // only place where the filter changes its way while a map runs, always on the game thread and between two passes.
    private bool UpdateTree()
    {
        if (sights == null || visibility == null)
        {
            return false;
        }

        if (visibility.TreeFault is { } fault)
        {
            GiveUpTree(fault);
            return true;
        }

        var previous = sights.Current;
        sights.Tick(Environment.TickCount64);

        if (ReferenceEquals(previous, sights.Current))
        {
            return false;
        }

        try
        {
            visibility.UseTree(sights.Current);
        }
        catch (Exception error)
        {
            Core.Logger.LogError(error, "[AntiWallHack] The sight tree could not be taken into use.");
            GiveUpTree($"it could not be taken into use ({error.GetType().Name})");
        }

        return true;
    }

    private void OnGameTick()
    {
        // Each OnTick closes the previous tick's measurements.
        if (Perf.Enabled)
            Perf.EndTick(Core.Logger);

        KeepThings();
        compare?.Tick();
        SmokeWatch.Current?.Tick();
        TickLineTest();

        long started = Perf.Start();
        TickGame();
        Perf.Stop(PerfSection.GameTick, started);

        if (TestSwitches.TickDriver && !TestSwitches.TransmitSeen)
            DriveFromTick();

        TestSwitches.TransmitSeen = false;
    }

    // The doors and props are followed on every tick of the game, whether or not somebody is filtered on it.
    private void KeepThings()
    {
        if (mapUnloading || visibility?.Tree is not { } tree)
            return;

        try
        {
            tree.Idle(Core.Engine.GlobalVars.TickCount);
        }
        catch (Exception error)
        {
            OnFailure(error);
        }
    }

    private void TickGame()
    {
        if (!config.Enabled || mapUnloading || physicsReady || Core.EntitySystem.GetGameRules() == null)
        {
            return;
        }

        if (!mapLoaded)
        {
            SetEngineMap(Core.Engine.GlobalVars.MapName.ToString());
        }
        
        physicsReady = mapLoaded;
    }

}

