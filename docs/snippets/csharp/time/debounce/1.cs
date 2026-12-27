using System;
using SodaFlow;
using SodaFlow.Time;

ITimerSystem<DateTime> timers = null!;
Cell<string> query = Cell.Constant(string.Empty);
