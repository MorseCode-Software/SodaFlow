open SodaFlow
open SodaFlow.FSharp

type Sensor = { Reading: Cell<float> }

let selection = sinkS<Sensor>()
let defaultSensor = { Reading = constantC 0.0 }
