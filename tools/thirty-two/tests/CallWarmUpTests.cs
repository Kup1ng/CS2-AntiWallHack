namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class CallWarmUpTests
{
    private interface IThing
    {
        int Size { get; }

        T Of<T>(T value);
    }

    private sealed class Thing : IThing
    {
        public int Size => Deeper();

        public T Of<T>(T value) => value;

        private static int Deeper() => 7;
    }

    // Every kind of operand between the calls, so that a wrong length would lose the ones after it.
    private static double Caller(IThing thing, int which)
    {
        double sum = which switch { 0 => 1.5, 1 => 2.5, 2 => 1e300, 3 => 7, 4 => 9, _ => 0 };
        long large = 1L << 40;

        for (int i = 0; i < 300 && sum < large; i++)
            sum += thing.Size;

        return sum + thing.Of("text").Length + Math.Sqrt(thing.Of(4));
    }

    [Fact]
    public void Finds_every_call_in_a_method()
    {
        var calls = CallWarmUp.CallsOf(typeof(CallWarmUpTests).GetMethod(nameof(Caller), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!);
        Assert.Equal(["get_Size", "Of", "get_Length", "Of", "Sqrt"], calls.Select(c => c.Name));
    }

    // As SwiftlyS2 gives the game its trace filter: a table that the class fills when it is first used.
    private static unsafe class Table
    {
        public static readonly delegate* unmanaged<int, int> Entry;

        static Table() => Entry = &Back;

        [System.Runtime.InteropServices.UnmanagedCallersOnly]
        private static int Back(int number) => number + Deep.Down;
    }

    private static class Deep
    {
        public static readonly int Down = Environment.TickCount;
    }

    private static unsafe nint Lend() => (nint)Table.Entry;

    [Fact]
    public unsafe void Finds_what_a_class_sets_up_for_others_to_call()
    {
        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var setUp = Assert.Single(CallWarmUp.CallsOf(typeof(CallWarmUpTests).GetMethod(nameof(Lend), Hidden)!));
        Assert.Equal(typeof(Table).TypeInitializer, setUp);
        Assert.Equal("Back", Assert.Single(CallWarmUp.CallsOf(setUp)).Name);

        // Compiling it ahead does it no harm.
        var own = typeof(CallWarmUpTests).Assembly;
        CallWarmUp.Run(own, own.GetName().Name!, default);
        Assert.Equal(Deep.Down + 4, ((delegate* unmanaged<int, int>)Lend())(4));
    }

    [Fact]
    public void Compiles_what_stands_behind_an_interface_and_what_that_calls()
    {
        var own = typeof(CallWarmUpTests).Assembly;
        Assert.True(CallWarmUp.Run(own, own.GetName().Name!, default) > 100);
        Assert.Equal(0, CallWarmUp.Run(own, "No such library", default));
        Assert.Throws<OperationCanceledException>(() => CallWarmUp.Run(own, own.GetName().Name!, new CancellationToken(true)));
    }
}
