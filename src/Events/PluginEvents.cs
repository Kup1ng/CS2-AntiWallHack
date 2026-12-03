using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

public sealed partial class Plugin
{
    private readonly List<Guid> eventHooks = [];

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
        // Release 1.0.5 records a detonation only while the filter runs (not faulted, enabled, VIS loaded).
        if (faulted || !config.Enabled || maps?.Current == null || visibility == null)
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
        if (!physicsReady || mapName.Split('/')[^1] != e.MapName.Split('/')[^1])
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
        maps?.ChangeMap("");
    }

    private HookResult OnServerSpawn(EventServerSpawn e)
    {
        SetMap(e.MapName, e.AddonName);
        physicsReady = mapLoaded;
        return HookResult.Continue;
    }

    private void SetMap(string name, string addon)
    {
        string identity = MapIdentity.Resolve(name, addon == "0" ? "" : addon);
        mapUnloading = false;
        mapLoaded = identity.Length != 0;

        if (mapName == identity)
        {
            return;
        }
        mapName = identity;
        physicsReady = false;
        maps?.ChangeMap(identity);
        ResetFilter();

        if (config.Enabled)
        {
            maps?.Tick(false, Environment.TickCount64);
        }
    }

    // Release 1.0.5: a map named by the engine, resolved against the game files (stock map or workshop id hint).
    private void SetEngineMap(string name)
    {
        SetMap(MapIdentity.ResolveEngineMap(Core.GameFilesDirectory, name, Core.Engine.WorkshopId), "");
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
        maps.Tick(physicsReady, Environment.TickCount64);

        if (!ReferenceEquals(previous, maps.Current))
        {
            ResetFilter();
        }
    }

    private void OnGameTick()
    {
        // Each OnTick closes the previous tick's measurements.
        if (Perf.Enabled)
            Perf.EndTick(Core.Logger);

        compare?.Tick();

        long started = Perf.Start();
        TickGame();
        Perf.Stop(PerfSection.GameTick, started);

        if (TestSwitches.TickDriver && !TestSwitches.TransmitSeen)
            DriveFromTick();

        TestSwitches.TransmitSeen = false;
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

