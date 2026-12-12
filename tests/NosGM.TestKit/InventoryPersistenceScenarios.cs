using NosGm.DAL.DAO;
using NosGm.Data;

internal static class InventoryPersistenceScenarios
{
    internal static void Run()
    {
        foreach (var expected in Enum.GetValues<TradeCommitResult>())
        {
            var events = new List<string>();
            var actual = TradeTransaction.Run(
                () => { events.Add("work"); return expected; },
                () => events.Add("commit"),
                () => events.Add("rollback"));
            Check(actual == expected, "preserve result");
            bool commit = expected == TradeCommitResult.Success || expected == TradeCommitResult.AlreadyCommitted;
            Check(events.SequenceEqual(new[] {"work", commit ? "commit" : "rollback"}), "decision " + expected);
        }

        // Callback exception must escape so the actual DAO's using scope
        // disposes its uncommitted SQL transaction. No false success.
        var fault = new InvalidOperationException("simulated write fault");
        int commits = 0, rollbacks = 0;
        try
        {
            TradeTransaction.Run(() => throw fault, () => commits++, () => rollbacks++);
            throw new Exception("fault was swallowed");
        }
        catch (InvalidOperationException ex) when (ReferenceEquals(ex, fault)) { }
        Check(commits == 0 && rollbacks == 0, "no completion on write fault");
        try
        {
            TradeTransaction.Run(() => TradeCommitResult.Success, () => throw fault, () => rollbacks++);
            throw new Exception("commit fault was swallowed");
        }
        catch (InvalidOperationException ex) when (ReferenceEquals(ex, fault)) { }
        Check(rollbacks == 0, "commit fault escapes to DAO disposal");
        Console.WriteLine("[PASS] Inventory/persistence: all five production trade transaction outcomes and write/commit exception propagation.");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Inventory/persistence scenario failed: " + name);
    }
}
