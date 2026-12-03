// Reference copy for the awh_compare harness (a fork test tool): ZusDev's IgnoredEntityAddresses from the author's newer
// 1.0.5 build (2026-12-03, not published), ported from its DLL decompiled with ilspycmd. Edits: this header and the
// namespace line (AntiWallHack.Reference). The fork's own LineOfSight answers the same question without it.

using SwiftlyS2.Shared.Natives;

namespace AntiWallHack.Reference;

internal sealed class IgnoredEntityAddresses
{
    private readonly HashSet<nint> addresses = new(64);

    public void Clear()
    {
        addresses.Clear();
    }

    public void Rebuild(IReadOnlyList<INativeHandle> entities)
    {
        addresses.Clear();

        for (int i = 0; i < entities.Count; i++)
        {
            addresses.Add(entities[i].Address);
        }
    }

    public bool Contains(nint address)
    {
        return addresses.Contains(address);
    }
}
