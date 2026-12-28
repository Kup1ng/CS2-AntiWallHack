namespace AntiWallHack;

// What a recipient is not sent: the entities of the players hidden from it.
internal sealed partial class PlayerVisibility
{
    // A target's withheld entity indices, built once per pass. Upstream accepted a hidden target iff
    // Live(target) && !target.Entities.Any(e => !e.IsValid || e.Index == 0 || e.Index >= EntityLimit), for every recipient
    // it was hidden from, and then withheld (int)e.Index of every entity (guarded by e.IsValid, true for an accepted
    // bundle). IsValid and Index have one implementation (CEntityInstanceImpl) and are pure functions of the entity's
    // Address, SwiftlyS2's entity table and entity memory, none of which change within a pass (Withhold writes only the
    // transmit bitmaps), so the verdict is the same for every recipient, an entity repeating an earlier entity's
    // Address repeats its test result and index, and each index is read once.
    private bool Bundle(PlayerSnapshot target)
    {
        if (target.BundlePass == pass)
            return target.BundleOk;

        target.BundlePass = pass;
        target.BundleOk = false;
        target.BundleCount = 0;

        if (!Live(target))
            return false;

        var entities = target.Entities;

        if (bundleAddresses.Length < entities.Count)
            bundleAddresses = new nint[Math.Max(entities.Count, bundleAddresses.Length * 2)];

        if (target.BundleIndices.Length < entities.Count)
            target.BundleIndices = new int[Math.Max(entities.Count, target.BundleIndices.Length * 2)];

        int addresses = 0;

        for (int i = 0; i < entities.Count; i++)
        {
            var entity = entities[i];
            nint address = entity.Address;
            bool repeated = false;

            for (int j = 0; j < addresses && !repeated; j++)
                repeated = bundleAddresses[j] == address;

            if (repeated)
                continue;

            bundleAddresses[addresses++] = address;

            if (!entity.IsValid)
                return false;

            uint index = entity.Index;

            if (index == 0 || index >= TransmitMask.EntityLimit)
                return false;

            target.BundleIndices[target.BundleCount++] = (int)index;
        }

        target.BundleOk = true;
        return true;
    }

    // Build masks only after every recipient has had its ordinary evaluation. False where upstream's GetHidden returned
    // null; otherwise the entity indices to withhold from this recipient, each once (Withhold is idempotent per index
    // and commutes across indices, so the masks and the withheld count equal upstream's per-entity loop). The span is
    // valid until the next call.
    public bool TryGetHidden(int slot, int tick, out ReadOnlySpan<int> indices)
    {
        indices = default;
        var viewer = players[slot];

        if (!Eligible(viewer) || !evaluated[slot])
        {
            return false;
        }

        if (++stamp == 0)
        {
            Array.Clear(outStamp);
            stamp = 1;
        }

        int count = 0;

        for (int other = 0; other < 64; other++)
        {
            var target = players[other];

            if (target == null || !VisibilityRules.FilterTarget(slot, other, viewer!.Team, target.Team, filterSameTeam) || !pairs.Hidden(slot, other, tick) || !Bundle(target))
            {
                continue;
            }

            var bundle = target.BundleIndices;

            for (int i = 0; i < target.BundleCount; i++)
            {
                int index = bundle[i];

                if (outStamp[index] != stamp)
                {
                    outStamp[index] = stamp;
                    outIndices[count++] = index;
                }
            }

            HiddenPairs++;
            Perf.Count(PerfCounter.HiddenPairs);
        }

        indices = new ReadOnlySpan<int>(outIndices, 0, count);
        return true;
    }
}
