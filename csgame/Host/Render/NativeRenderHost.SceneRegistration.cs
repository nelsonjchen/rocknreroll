// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public sealed partial class NativeRenderHost
{
    internal static IEnumerable<int> ReserveStagedDraws()
    {
        if (U.RenderHost.Current is not NativeRenderHost host || host.stagedDraws.Count == 0) yield break;
        // Keep live registration at component enable. Grow the two large
        // registries under the detached scene's preparation budget.
        int incoming = host.stagedDraws.Count;
        host.draws.EnsureCapacity(host.draws.Count + incoming);
        yield return 0;
        host.transformDraws.EnsureCapacity(host.transformDraws.Count + incoming);
        yield return 0;
    }
}
