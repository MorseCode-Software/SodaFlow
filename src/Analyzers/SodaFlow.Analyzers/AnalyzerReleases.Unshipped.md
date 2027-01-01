; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SF2002 | SodaFlow.Callbacks | Warning | Send is in a function that runs inside a transaction
SF2003 | SodaFlow.Callbacks | Warning | The handler of a listener is an async function
SF2004 | SodaFlow.Callbacks | Warning | The function of a transaction is an async function
