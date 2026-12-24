// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// An application's handler of an event, as long as it is registered. Uno raises an event from a copy of its handlers, so one that another
// handler has just removed is still called. Its delegate may be gone then: a .NET Native application ends itself when a collected delegate is
// called (Media Player, when a page's behaviors take their handlers off in Unloaded). Such a handler is not called any more.
namespace XamlShim.Abi;

sealed class HeldHandler
{
    readonly IntPtr native;
    bool removed;

    public HeldHandler(IntPtr handler)
    {
        native = handler;
        Ccw.ComAddRef(handler);
    }

    /* the handler with a reference for one call, or zero when it is not registered any more */
    public IntPtr Take()
    {
        lock (this)
        {
            if (removed) return IntPtr.Zero;
            Ccw.ComAddRef(native);
            return native;
        }
    }

    public void Remove()
    {
        lock (this)
        {
            if (removed) return;
            removed = true;
        }
        Ccw.ComRelease(native);
    }
}
