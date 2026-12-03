using System.Runtime.InteropServices;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Memory;

namespace AntiWallHack;

internal sealed unsafe class TransmitHook : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CheckTransmit(nint self, nint infos, int count, nint unionBits, nint unknownBits, nint networkables, nint indices, int entityCount);

    private readonly IUnmanagedFunction<CheckTransmit> function;
    private readonly Guid hook;

    // Release 1.0.5: the vtable index from SwiftlyS2's gamedata entry "CSource2GameEntities::CheckTransmit", accepted
    // only in 1..128.
    internal static int ResolveIndex(SwiftlyS2.Shared.Services.IGameDataService gamedata)
    {
        if (!gamedata.TryGetOffset("CSource2GameEntities::CheckTransmit", out nint index) || index <= 0 || index > 128)
            throw new InvalidOperationException("CSource2GameEntities::CheckTransmit offset missing or invalid. Check SwiftlyS2 gamedata.");

        return checked((int)index);
    }

    public TransmitHook(ISwiftlyCore core, Action<nint, int> post, Action<Exception> failure)
    {
        nint table = core.Memory.GetVTableAddress("server", "CSource2GameEntities") ?? throw new InvalidOperationException("CSource2GameEntities vtable unavailable.");
        
        if (table == 0)
            throw new InvalidOperationException("Null transmit vtable.");

        int offset = ResolveIndex(core.GameData);
        function = core.Memory.GetUnmanagedFunctionByVTable<CheckTransmit>(table, offset);
        
        hook = function.AddHook(next => (self, infos, count, union, unknown, networkables, indices, entities) =>
        {
            long engine = Perf.Start();
            next()(self, infos, count, union, unknown, networkables, indices, entities);
            Perf.Stop(PerfSection.Engine, engine);
            Perf.BeginTransmit();
            try
            {
                post(infos, count);
            }
            catch (Exception error)
            {
                failure(error);
            }
            Perf.EndTransmit(count);
        });
    }

    public void Dispose() => function.RemoveHook(hook);
}
