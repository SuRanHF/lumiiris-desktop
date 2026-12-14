using System;
using System.Threading;

namespace LumiIris.Desktop.Services;

public static class UiDispatch
{
    private static SynchronizationContext? _uiContext;

    public static void CaptureCurrentContext()
    {
        _uiContext = SynchronizationContext.Current;
    }

    public static void Reset() => _uiContext = null;

    public static void Post(Action action)
    {
        var ctx = _uiContext;
        if (ctx != null && SynchronizationContext.Current != ctx)
            ctx.Post(_ => action(), null);
        else
            action();
    }
}
