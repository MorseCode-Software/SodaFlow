using System;
using SodaFlow;
using SodaFlow.Async;

Stream<SaveRequest> saves = Stream.CreateSink<SaveRequest>();
StreamSink<SaveReceipt> saved = Stream.CreateSink<SaveReceipt>();
StreamSink<Exception> saveErrors = Stream.CreateSink<Exception>();
