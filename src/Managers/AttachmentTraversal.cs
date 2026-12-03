namespace AntiWallHack;

// Release 1.0.5: the scene nodes one player's attachment walk has visited, at most 128. Insert refuses address 0, a
// full table and a node already visited; each refusal ends the walk as incomplete. No allocation per walk.
internal sealed class AttachmentTraversal
{
    private readonly nint[] nodes = new nint[128];
    private int count;

    public void Reset()
    {
        Array.Clear(nodes, 0, count);
        count = 0;
    }

    public bool Insert(nint node)
    {
        if (node == 0 || count == nodes.Length || nodes.AsSpan(0, count).Contains(node))
            return false;

        nodes[count++] = node;
        return true;
    }
}
