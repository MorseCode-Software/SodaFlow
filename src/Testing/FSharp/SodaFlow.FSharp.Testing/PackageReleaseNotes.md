1.0.0

Requires SodaFlow.FSharp 6.x.

Added: the first version of the package. ManualTimerSystem<'T> is a timer system for tests, whose clock moves only at
AdvanceTo. AdvanceTo fires each alarm on the way in its own transaction, at its own time. Stream.record and Cell.record
give a Recording<'T> of the values of a stream or a cell, which holds its listener.
