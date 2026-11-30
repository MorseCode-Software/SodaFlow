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
///         The first rule reads only the public methods that the source declares on
///         a public type. Other methods also reach a hidden member with no
///         attribute: constructors, and methods that a caller cannot name. An F#
///         interface implementation is a private method in the IL, thus it is one of
///         those methods. Thus, the second rule reads each method and each
///         constructor of the package, of each visibility. Each method that reaches a
///         hidden member and has no attribute must be a constructor or a method that
///         a caller cannot name. A test used the F# compilers of the .NET 10 SDK and
///         the .NET 11 SDK. It showed that the two do not inline a constructor into
///         a caller.
///     </para>
///     <para>
///         The check also asserts that it finds a method of the package that reaches
///         a hidden member. Each package that wraps a core has one. Without that
///         assertion, a reader that reads nothing makes each rule pass.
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
    ///     different assembly cannot see. Also asserts that each other method that
    ///     reaches such a member with no attribute is one that a caller cannot
    ///     inline.
    /// </summary>
    /// <param name="assembly">The F# package to check.</param>
    /// <returns>
    ///     The task of the four assertions. The first fails when no method of the
    ///     package reaches a hidden member. The second names each public method
    ///     that must have the attribute and has none. The third names each public
    ///     method that has the attribute and must have none. The fourth names each
    ///     method that reaches a hidden member, has no attribute, and is not a
    ///     method that a caller cannot inline.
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

        List<string> unexplained = [];
        int reaching = 0;

        foreach (MethodBase method in EachMethodWithABody(assembly).Where(ReachesAHiddenMemberOfAnotherAssembly))
        {
            reaching++;

            if (!WrapperMethods.IsNotToBeInlined(method) && !IsNotInlinedIntoACaller(method))
            {
                unexplained.Add(WrapperMethods.Name(method));
            }
        }

        await Assert.That(reaching)
            .IsGreaterThan(0)
            .Because("the reader must find the members of the core that the package reaches");

        await Assert.That(string.Join(separator: "\n", values: missing)).IsEmpty();
        await Assert.That(string.Join(separator: "\n", values: stray)).IsEmpty();
        await Assert.That(string.Join(separator: "\n", values: unexplained)).IsEmpty();
    }

    // Each method and each constructor of each type of the package, of each visibility, that has a
    // body. A closure is not one: its methods count in the method that makes it.
    private static IEnumerable<MethodBase> EachMethodWithABody(Assembly assembly)
    {
        const BindingFlags each =
            BindingFlags.Public
            | BindingFlags.NonPublic
            | BindingFlags.Static
            | BindingFlags.Instance
            | BindingFlags.DeclaredOnly;

        return assembly.GetTypes()
            .Where(static t => !IsClosure(t))
            .SelectMany(static t => t.GetMethods(each).Cast<MethodBase>().Concat(t.GetConstructors(each)))
            .Where(static m => !m.IsAbstract);
    }

    // A constructor or a static constructor. Also a method that a caller in a different assembly
    // cannot name. That is a method that is not public and not protected, or a method of a type
    // that is not visible.
    // An F# interface implementation is a private method, thus it is one of these.
    private static bool IsNotInlinedIntoACaller(MethodBase method) =>
        method is ConstructorInfo
        || !(method.DeclaringType?.IsVisible ?? false)
        || !(method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly);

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
