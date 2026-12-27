using System;
using System.Collections.Generic;
using SodaFlow;
using SodaFlow.Async;

Stream<SaveRequest> saveRequests = Stream.CreateSink<SaveRequest>();
StreamSink<SaveReceipt> saved = Stream.CreateSink<SaveReceipt>();
StreamSink<Exception> saveErrors = Stream.CreateSink<Exception>();
Stream<Batch> batches = Stream.CreateSink<Batch>();
StreamSink<BatchReceipt> batchesDone = Stream.CreateSink<BatchReceipt>();
StreamSink<Exception> batchErrors = Stream.CreateSink<Exception>();
