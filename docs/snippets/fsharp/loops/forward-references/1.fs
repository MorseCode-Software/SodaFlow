open SodaFlow
open SodaFlow.FSharp

type Child(parent: Cell<Node>) = class end

and Node(child: Child) = class end
