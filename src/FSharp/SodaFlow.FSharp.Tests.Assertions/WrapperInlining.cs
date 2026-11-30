using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using JetBrains.Annotations;
using SodaFlow.Tests.Support;

namespace SodaFlow.Tests;

/// <summary>
///     The check of the rule for NoInlining on the public functions of an F#
///     package, which CONTRIBUTING.md states.
/// </summary>
/// <remarks>
///     <para>
///         The F# compiler can inline a function of a different assembly from its
///         optimization data. If the compiler inlines a function whose body reaches
///         a member that a caller cannot see, the caller calls that member. Then
///         the runtime throws MethodAccessException. The F# compiler of the .NET 10
///         SDK does not inline such a function, but the attribute is a guard for
///         each compiler. Thus, such a function keeps the attribute, and each other
///         public method has none.
///     </para>
///     <para>
///         The check reads the IL, and not the source. A lambda of an F# function
///         compiles to a closure class of the same assembly. An inline of the
///         function makes that closure again in the caller. Thus, the reads go into
///         each closure that a method makes.
///     </para>
///     <para>
///         Each F# test project calls this for its own package. The check is in C#,
///         because the reader of the IL is shorter in C#.
///     </para>
/// </remarks>
// Called only from F#, which inspectcode does not include in its analysis, thus each member here
// reads as dead.
[PublicAPI]
public static class WrapperInlining
{
    /// <summary>
    ///     Asserts that each public method of <paramref name="assembly" /> has
    ///     NoInlining if, and only if, it reaches a member that a caller in a
    ///     different assembly cannot see.
    /// </summary>
    /// <param name="assembly">The F# package to check.</param>
    /// <returns>
    ///     The task of the two assertions. The first names each method that must
    ///     have the attribute and has none. The second names each method that has
    ///     the attribute and must have none.
    /// </returns>
    public static async Task EachMethodHasNoInliningIfAndOnlyIfItReachesAHiddenMember(Assembly assembly)
    {
        List<string> missing = [];
        List<string> stray = [];

        foreach (MethodInfo method in WrapperMethods.PublicMethods(assembly))
        {
            bool reaches = ReachesAHiddenMemberOfAnotherAssembly(method);
            bool marked = WrapperMethods.IsNotToBeInlined(method);

            if (reaches && !marked)
            {
                missing.Add(WrapperMethods.Name(method));
            }
            else if (marked && !reaches)
            {
                stray.Add(WrapperMethods.Name(method));
            }
        }

        await Assert.That(string.Join(separator: "\n", values: missing)).IsEmpty();
        await Assert.That(string.Join(separator: "\n", values: stray)).IsEmpty();
    }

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
