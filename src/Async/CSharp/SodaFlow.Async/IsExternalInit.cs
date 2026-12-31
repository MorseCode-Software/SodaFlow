// The compiler needs this type for an init accessor, and finds it by its name. .NET Framework and
// .NET Standard 2.0 do not have it.

#if !NET5_0_OR_GREATER
using JetBrains.Annotations;

// ReSharper disable once CheckNamespace - The compiler finds the type in this namespace only.
namespace System.Runtime.CompilerServices;

[UsedImplicitly]
internal static class IsExternalInit;
#endif
