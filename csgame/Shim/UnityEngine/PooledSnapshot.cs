// SPDX-License-Identifier: MIT
using System;
using System.Buffers;
using System.Collections.Generic;

namespace UnityEngine;

// Callbacks may add/remove entries or recursively run another phase. Each
// scope owns a separate frozen copy, just like ToArray, and releases references
// in finally via using. Public APIs continue returning independently owned arrays.
internal readonly ref struct PooledSnapshot<T>
{
    readonly T[] items;
    readonly int count;
    internal PooledSnapshot(List<T> source)
    {
        count=source.Count;
        items=count==0 ? null : ArrayPool<T>.Shared.Rent(count);
        if(items!=null) source.CopyTo(items,0);
    }
    public ReadOnlySpan<T>.Enumerator GetEnumerator() => new ReadOnlySpan<T>(items,0,count).GetEnumerator();
    public void Dispose() { if(items!=null) ArrayPool<T>.Shared.Return(items,clearArray:true); }
}
