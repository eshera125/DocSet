namespace DocSet.Application.Grid;

/// <summary>Rollback journal for synchronous grid replay, shared by cells and composite actions.</summary>
internal sealed class CellReplay
{
    [ThreadStatic] private static CellReplay? s_current;
    private readonly List<Action> _rollback = [];
    private readonly List<Action> _notifications = [];
    private bool _rollingBack;
    private int _coveredParts;

    public static bool IsActive => s_current is { _rollingBack: false };

    public static void Run(Action apply)
    {
        if (s_current is not null)
        {
            apply();
            return;
        }

        var replay = new CellReplay();
        s_current = replay;
        try
        {
            apply();
            for (int i = 0; i < replay._notifications.Count; i++)
                replay._notifications[i]();
        }
        catch (Exception error)
        {
            replay._rollingBack = true;
            var failures = new List<Exception>();
            for (int i = replay._rollback.Count - 1; i >= 0; i--)
            {
                try { replay._rollback[i](); }
                catch (Exception failure) { failures.Add(failure); }
            }
            if (failures.Count > 0)
                throw new AggregateException(error.Message, [error, .. failures]);
            throw;
        }
        finally
        {
            s_current = null;
        }
    }

    public static void OnRollback(Action rollback)
    {
        if (s_current is { _rollingBack: false } replay)
            replay._rollback.Add(rollback);
    }

    public static void Notify(Action notification)
    {
        if (s_current is null)
            notification();
        else if (!s_current._rollingBack)
            s_current._notifications.Add(notification);
    }

    // Older actions already provide an inverse. Cells register a checkpoint that can
    // restore their actual pre-replay state even if the historical inverse would fail.
    public static void CoverPart() => s_current!._coveredParts++;

    public static void ApplyPart(Action apply, Action inverse)
    {
        var replay = s_current!;
        int before = replay._coveredParts;
        apply();
        if (replay._coveredParts == before)
            OnRollback(inverse);
    }
}
