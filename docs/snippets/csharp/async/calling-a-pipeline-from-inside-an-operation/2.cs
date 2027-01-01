using SodaFlow;
using SodaFlow.Async;

AsyncMapStatus<SaveRequest, SaveReceipt> saver = null!;
Cell<SaveRequest> currentRequest = Cell.Constant(new SaveRequest(1));
