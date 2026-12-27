using System;
using System.Collections.Generic;
using SodaFlow;
using SodaFlow.Collections;

// The block declares its own AccountId, thus the items are of that type.
IEnumerable<Item<AccountId, AccountState>> initialAccounts = [];
Stream<Item<AccountId, AccountState>> opened = Stream.CreateSink<Item<AccountId, AccountState>>();
