namespace NosGm.Data
{
    public enum TradeCommitResult
    {
        Success = 0,
        AlreadyCommitted = 1,
        Conflict = 2,
        MissingSchema = 3,
        Error = 4
    }
}
