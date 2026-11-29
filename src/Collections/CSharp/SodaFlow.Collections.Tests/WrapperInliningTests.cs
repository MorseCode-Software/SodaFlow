using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

// The rule for MethodImplOptions.NoInlining on the public wrappers, which CONTRIBUTING.md states.
// The F# compiler can inline a function of a different assembly from its optimization data. If
// the compiler inlines a wrapper whose body reaches a member that a caller cannot see, the caller
// calls that member. Then the runtime throws MethodAccessException. The F# compiler of the .NET 10
// SDK does not inline such a wrapper, but the attribute is a guard for each compiler. Thus, such
// an F# wrapper keeps the attribute, and each other public method has none. The C# compiler never
// inlines, and the JIT checks access in the context of the method that it inlines. Thus, no C#
// wrapper has it.
//
// The tests read the IL, and not the source. A lambda of an F# function compiles to a closure
// class of the same assembly, and an inline of the function makes that closure again in the
// caller. Thus, the reads go into each closure that a method makes.
//
// This project references the two C# wrapper packages. It references the three F# packages with
// an alias, because their modules have the names of the C# classes. It loads each package by name.
public sealed class WrapperInliningTests
{
    private static readonly string[] CSharpPackages = ["SodaFlow", "SodaFlow.Collections"];

    private static readonly string[] FSharpPackages =
        ["SodaFlow.FSharp", "SodaFlow.FSharp.Collections", "SodaFlow.FSharp.Async"];

    [Test]
    public async Task NoPublicMethodOfTheCSharpPackagesStopsTheJitFromInliningIt()
    {
        List<string> marked =
        [
            .. CSharpPackages.SelectMany(static name => PublicMethods(Assembly.Load(new AssemblyName(name))))
                .Where(IsNotToBeInlined)
                .Select(Name)
        ];

        await Assert.That(string.Join(separator: "\n", values: marked)).IsEmpty();
    }

    [Test]
    public async Task AnFSharpMethodHasNoInliningIfAndOnlyIfItReachesAMemberThatACallerCannotSee()
    {
        List<string> missing = [];
        List<string> stray = [];

        foreach (string name in FSharpPackages)
        {
            foreach (MethodInfo method in PublicMethods(Assembly.Load(new AssemblyName(name))))
            {
                bool reaches = ReachesAHiddenMemberOfAnotherAssembly(method);
                bool marked = IsNotToBeInlined(method);

                if (reaches && !marked)
                {
                    missing.Add(Name(method));
                }
                else if (marked && !reaches)
                {
                    stray.Add(Name(method));
                }
            }
        }

        await Assert.That(string.Join(separator: "\n", values: missing)).IsEmpty();
        await Assert.That(string.Join(separator: "\n", values: stray)).IsEmpty();
    }

    // Each public method that the source declares on a public type. A method that the compiler
    // made has no source to mark.
    private static IEnumerable<MethodInfo> PublicMethods(Assembly assembly) =>
        assembly.GetTypes()
            .Where(static t => t.IsVisible)
            .SelectMany(static t =>
                t.GetMethods(
                    BindingFlags.Public
                    | BindingFlags.Static
                    | BindingFlags.Instance
                    | BindingFlags.DeclaredOnly))
            .Where(static m => !m.IsDefined(attributeType: typeof(CompilerGeneratedAttribute), inherit: false));

    // MethodImplAttributes holds flags, though it has no Flags attribute.
    // ReSharper disable once BitwiseOperatorOnEnumWithoutFlags
    private static bool IsNotToBeInlined(MethodBase method) =>
        (method.MethodImplementationFlags & MethodImplAttributes.NoInlining) != 0;

    private static string Name(MethodBase method) => method.DeclaringType?.FullName + "." + method.Name;

    private static bool ReachesAHiddenMemberOfAnotherAssembly(MethodBase method)
    {
        HashSet<Type> closures = [];
        Queue<MethodBase> bodies = new([method]);

        while (bodies.Count > 0)
        {
            MethodBase body = bodies.Dequeue();

            foreach (MemberInfo member in IlReader.ReferencedMembers(body))
            {
                Type? type = member as Type ?? member.DeclaringType;

                // A closure of the same assembly comes again in the caller with the inline. Thus,
                // what it reaches counts, and the closure itself does not.
                if (type is not null && type.Assembly == method.Module.Assembly && IsClosure(type))
                {
                    if (closures.Add(type))
                    {
                        foreach (MethodBase m in type.GetMethods(
                                         BindingFlags.Public
                                         | BindingFlags.NonPublic
                                         | BindingFlags.Static
                                         | BindingFlags.Instance
                                         | BindingFlags.DeclaredOnly)
                                     .Cast<MethodBase>()
                                     .Concat(type.GetConstructors(
                                         BindingFlags.Public
                                         | BindingFlags.NonPublic
                                         | BindingFlags.Instance
                                         | BindingFlags.DeclaredOnly)))
                        {
                            bodies.Enqueue(m);
                        }
                    }

                    continue;
                }

                if (member.Module.Assembly != method.Module.Assembly && !IsVisibleToACaller(member))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // F# names each closure class with an @ and the line of the lambda.
    private static bool IsClosure(MemberInfo type) => type.Name.Contains('@');

    private static bool IsVisibleToACaller(MemberInfo member) =>
        member switch
        {
            Type t => t.IsVisible,
            MethodBase m => m.IsPublic && (m.DeclaringType?.IsVisible ?? true),
            FieldInfo f => f.IsPublic && (f.DeclaringType?.IsVisible ?? true),
            _ => true
        };

    // Reads the operands of the IL of a method that name a type, a method, or a field.
    private static class IlReader
    {
        private static readonly OpCode[] OneByte = new OpCode[0x100];
        private static readonly OpCode[] TwoByte = new OpCode[0x100];

        static IlReader()
        {
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.GetValue(null) is not OpCode code)
                {
                    continue;
                }

                ushort value = unchecked((ushort)code.Value);

                if (value < 0x100)
                {
                    OneByte[value] = code;
                }
                else if ((value & 0xff00) == 0xfe00)
                {
                    TwoByte[value & 0xff] = code;
                }
            }
        }

        internal static IEnumerable<MemberInfo> ReferencedMembers(MethodBase method)
        {
            byte[]? il = method.GetMethodBody()?.GetILAsByteArray();

            if (il is null)
            {
                yield break;
            }

            Type[]? typeArguments =
                method.DeclaringType is { IsGenericType: true } t ? t.GetGenericArguments() : null;

            Type[]? methodArguments =
                method is MethodInfo { IsGenericMethod: true } m ? m.GetGenericArguments() : null;

            int position = 0;

            while (position < il.Length)
            {
                OpCode code = il[position] == 0xfe ? TwoByte[il[position + 1]] : OneByte[il[position]];
                position += code.Size;

                int size = OperandSize(type: code.OperandType, il: il, position: position);

                if (code.OperandType is OperandType.InlineMethod
                    or OperandType.InlineField
                    or OperandType.InlineType
                    or OperandType.InlineTok)
                {
                    int token = BitConverter.ToInt32(value: il, startIndex: position);

                    MemberInfo? member = Resolve(
                        module: method.Module,
                        token: token,
                        typeArguments: typeArguments,
                        methodArguments: methodArguments);

                    if (member is not null)
                    {
                        yield return member;
                    }
                }

                position += size;
            }
        }

        private static MemberInfo? Resolve(Module module, int token, Type[]? typeArguments, Type[]? methodArguments)
        {
            try
            {
                return module.ResolveMember(
                    metadataToken: token,
                    genericTypeArguments: typeArguments,
                    genericMethodArguments: methodArguments);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static int OperandSize(OperandType type, byte[] il, int position) =>
            type switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(value: il, startIndex: position),
                _ => 4
            };
    }
}
