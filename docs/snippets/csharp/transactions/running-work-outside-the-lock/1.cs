using System.Collections.Generic;
using System.Threading;
using SodaFlow;

Stream<decimal> prices = Stream.CreateSink<decimal>();
List<decimal> chart = [];
