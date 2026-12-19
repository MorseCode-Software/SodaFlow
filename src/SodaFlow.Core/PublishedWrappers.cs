namespace SodaFlow;

// The published SodaFlow 6.0.0 and SodaFlow.FSharp 6.0.0 call some internal overloads that the current wrappers do
// not call. See "Why a wrapper and its core move together" in CONTRIBUTING.md.
internal static class PublishedWrappers
{
    // The message of the Obsolete attribute on each such overload. The attribute does not change the published
    // wrappers. It makes a new call in this repository a build error, because each build treats warnings as errors.
    internal const string ObsoleteOverloadMessage =
        "Give paramName. SodaFlow 6.0.0 and SodaFlow.FSharp 6.0.0 call this overload. "
        + "The next major version removes it.";
}
