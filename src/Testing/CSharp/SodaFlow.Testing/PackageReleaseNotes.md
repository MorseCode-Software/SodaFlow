1.0.0

Requires SodaFlow 6.x and SodaFlow.Functional 4.x.

Added: the first version of the package. ManualTimerSystem<T> is a timer system for tests, whose clock moves only at
AdvanceTo. AdvanceTo fires each alarm on the way in its own transaction, at its own time. Record gives a Recording<T> of
the values of a stream or a cell, which holds its listener.
