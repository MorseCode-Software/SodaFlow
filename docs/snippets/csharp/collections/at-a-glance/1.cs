using System;
using SodaFlow;
using SodaFlow.Collections;
using SodaFlow.Functional;

Stream<(Guid Key, Func<AccountState, AccountState> Transform)> deposits =
    Stream.CreateSink<(Guid Key, Func<AccountState, AccountState> Transform)>();
Guid someKey = Guid.Empty;
