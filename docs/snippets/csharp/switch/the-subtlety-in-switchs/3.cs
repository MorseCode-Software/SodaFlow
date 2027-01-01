using SodaFlow;

CellSink<Cell<int>> sourceCellSink = Cell.CreateSink(Cell.Constant(1));
Cell<int> shownCell = sourceCellSink.SwitchC();
CellSink<Stream<int>> loggedStreamCellSink = Cell.CreateSink(shownCell.Updates());
Stream<int> loggedStream = loggedStreamCellSink.SwitchS();
Cell<int> lastLoggedCell = loggedStream.Hold(0);
StreamSink<int> clicksStreamSink = Stream.CreateSink<int>();
