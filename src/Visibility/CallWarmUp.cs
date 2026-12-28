using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace AntiWallHack;

/// <summary>
/// Compiles what the plugin's own methods call in another library, and what those call there in turn. The plugin reads
/// players, weapons and smokes through hundreds of small getters of SwiftlyS2, each compiled at its first call: on the
/// game's thread that made a tick of 20 ms when the first players came to life, and with this it is below 10. It runs on the
/// loader's thread and calls none of these methods. What a class sets up when it is first used counts as called: there stands
/// what the game itself calls back, such as the filter of a trace, which took 2.7 ms on the first line that met a thing.
/// </summary>
internal static class CallWarmUp
{
    private const BindingFlags Own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    // How far calls are followed inside the library, and for how many of its methods.
    private const int Depth = 5, Most = 6000;

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => field.GetValue(null)).OfType<OpCode>().ToDictionary(code => code.Value);

    /// <summary>Compiles the methods of assemblies whose name starts with <paramref name="library"/> that <paramref name="own"/> leads to; answers how many.</summary>
    public static int Run(Assembly own, string library, CancellationToken token)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => Belongs(a, library)).ToArray();
        var types = assemblies.SelectMany(TypesOf).Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }).ToArray();
        var byName = types.GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First());
        var bodies = new Dictionary<Type, Type?>();
        var seen = new HashSet<MethodBase>();
        var open = new Queue<(MethodBase Method, int Depth)>();
        int compiled = 0;

        foreach (var type in TypesOf(own).Where(t => !t.ContainsGenericParameters))
            foreach (var method in type.GetMethods(Own).Cast<MethodBase>().Concat(type.GetConstructors(Own)))
                open.Enqueue((method, 0));

        while (compiled < Most && open.TryDequeue(out var next))
        {
            token.ThrowIfCancellationRequested();

            foreach (var called in CallsOf(next.Method).SelectMany(WithSetUp))
            {
                if (called.DeclaringType is not { } type || !Belongs(type.Assembly, library) || Body(called, type, types, byName, bodies) is not { } target || !seen.Add(target))
                    continue;

                compiled += Compile(target) ? 1 : 0;

                if (next.Depth < Depth)
                    open.Enqueue((target, next.Depth + 1));
            }
        }

        return compiled;
    }

    // A method, and what its class does before the first of them runs.
    private static IEnumerable<MethodBase> WithSetUp(MethodBase called)
    {
        yield return called;

        if (called.DeclaringType is { IsInterface: false, ContainsGenericParameters: false, TypeInitializer: { } setUp } && setUp != called)
            yield return setUp;
    }

    private static bool Belongs(Assembly assembly, string library) => assembly.GetName().Name?.StartsWith(library, StringComparison.Ordinal) == true;

    private static Type[] TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException partly)
        {
            return [.. partly.Types.OfType<Type>()];
        }
    }

    // The method that runs when this one is called: for one of an interface, that of the class that stands behind it.
    private static MethodBase? Body(MethodBase called, Type type, Type[] types, Dictionary<string, Type> byName, Dictionary<Type, Type?> bodies)
    {
        if (!type.IsInterface)
            return called.IsAbstract ? null : called;

        if (!bodies.TryGetValue(type, out var body))
        {
            body = byName.GetValueOrDefault(type.Name + "Impl") is { } named && type.IsAssignableFrom(named) ? named : types.FirstOrDefault(type.IsAssignableFrom);
            bodies[type] = body;
        }

        if (body == null || called is not MethodInfo { IsStatic: false } wanted)
            return null;

        try
        {
            var open = wanted.IsGenericMethod ? wanted.GetGenericMethodDefinition() : wanted;
            var map = body.GetInterfaceMap(type);
            int at = Array.IndexOf(map.InterfaceMethods, open);
            var target = at < 0 ? null : map.TargetMethods[at];
            return target is { IsGenericMethodDefinition: true } ? target.MakeGenericMethod(wanted.GetGenericArguments()) : target;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool Compile(MethodBase method)
    {
        if (method.IsAbstract || method.ContainsGenericParameters || (method.Attributes & MethodAttributes.PinvokeImpl) != 0)
            return false;

        try
        {
            RuntimeTypeHandle[] arguments = [.. (method.DeclaringType!.GetGenericArguments()).Concat(method.IsGenericMethod ? method.GetGenericArguments() : []).Select(t => t.TypeHandle)];
            RuntimeHelpers.PrepareMethod(method.MethodHandle, arguments);
            return true;
        }
        catch (Exception)
        {
            // It will be compiled when it is called.
            return false;
        }
    }

    /// <summary>The methods whose calls stand in this one's code, and the set-up of the classes whose static fields do.</summary>
    public static List<MethodBase> CallsOf(MethodBase method)
    {
        var calls = new List<MethodBase>();
        byte[]? code;

        try
        {
            code = method.GetMethodBody()?.GetILAsByteArray();
        }
        catch (Exception)
        {
            return calls;
        }

        if (code == null)
            return calls;

        Type[]? ofType = method.DeclaringType is { IsGenericType: true } type ? type.GetGenericArguments() : null, ofMethod = method.IsGenericMethod ? method.GetGenericArguments() : null;

        for (int i = 0; i < code.Length;)
        {
            short value = code[i++];

            if (value == 0xFE && i < code.Length)
                value = (short)(0xFE00 | code[i++]);

            if (!Codes.TryGetValue(value, out var instruction))
                return calls;

            if (instruction.OperandType is OperandType.InlineMethod or OperandType.InlineField)
            {
                try
                {
                    int token = BitConverter.ToInt32(code, i);
                    var called = instruction.OperandType == OperandType.InlineMethod ? method.Module.ResolveMethod(token, ofType, ofMethod)
                        : method.Module.ResolveField(token, ofType, ofMethod) is { IsStatic: true, IsLiteral: false, DeclaringType: { ContainsGenericParameters: false } home } ? home.TypeInitializer : null;

                    if (called != null && called != method)
                        calls.Add(called);
                }
                catch (Exception)
                {
                    // Of a library this machine does not have.
                }
            }

            i += instruction.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(code, i),
                _ => 4,
            };
        }

        return calls;
    }
}
