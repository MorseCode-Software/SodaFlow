// The public methods of a wrapper package, and the check of NoInlining on one method, for the rule
// that CONTRIBUTING.md gives. SodaFlow.Tests, SodaFlow.Collections.Tests, and
// SodaFlow.FSharp.Tests.Assertions each link this file. Thus, the C# check and the F# check read
// each package with the same methods.

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SodaFlow.Tests.Support;

internal static class WrapperMethods
{
    // Each public method that the source declares on a public type. A method that the compiler
    // made has no source to mark.
    internal static IEnumerable<MethodInfo> PublicMethods(Assembly assembly) =>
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
    internal static bool IsNotToBeInlined(MethodBase method) =>
        (method.MethodImplementationFlags & MethodImplAttributes.NoInlining) != 0;

    internal static string Name(MethodBase method) => method.DeclaringType?.FullName + "." + method.Name;
}
