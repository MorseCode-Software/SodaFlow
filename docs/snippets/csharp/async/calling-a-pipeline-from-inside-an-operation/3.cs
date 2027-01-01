using SodaFlow;
using SodaFlow.Async;
using SodaFlow.Functional;

AsyncMapStatus<SaveRequest, SaveReceipt> saver = null!;
Cell<Maybe<SaveRequest>> pendingRequest = Cell.Constant(Maybe<SaveRequest>.None);
