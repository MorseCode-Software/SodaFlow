# SodaFlow.FSharp.Testing

Tests of SodaFlow code in F#. `ManualTimerSystem<'T>` is a timer system whose clock moves only when
the test calls `AdvanceTo`, and `Stream.record` and `Cell.record` keep each value of a stream or a
cell. Install it in a test project, with SodaFlow.FSharp.

```bash
dotnet add package SodaFlow.FSharp.Testing
```

## Documentation

- [Time and timers](https://morsecode-software.github.io/SodaFlow/docs/time.html)
- [Which package do I install?](https://morsecode-software.github.io/SodaFlow/docs/packages.html)
- [F# and the API reference](https://morsecode-software.github.io/SodaFlow/docs/fsharp-api.html)

The source is at <https://github.com/MorseCode-Software/SodaFlow>, under the BSD 3-Clause license.
