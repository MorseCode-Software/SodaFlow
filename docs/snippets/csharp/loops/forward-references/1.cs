using SodaFlow;

internal sealed class Child
{
    public Child(Cell<Node> parent)
    {
    }
}

internal sealed class Node
{
    public Node(Child child)
    {
    }
}
