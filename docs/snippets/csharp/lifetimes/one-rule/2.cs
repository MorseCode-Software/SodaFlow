using System.Collections.Generic;
using SodaFlow;

StreamSink<int> s = Stream.CreateSink<int>();
Stream<int> result = s.Map(x => x * 2);
List<int> @out = [];
