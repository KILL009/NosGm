namespace NosGm.Authentication.Server.State;

public sealed class CommunicationCallbackRuntimeIdentity
{
    public CommunicationCallbackRuntimeIdentity(TimeProvider timeProvider, bool requireGeneration = false)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        RequireGeneration = requireGeneration;
        GenerationId = Guid.NewGuid();
        StartedAt = timeProvider.GetUtcNow();
    }

    public bool RequireGeneration { get; }

    // Legacy callers omit the field. A supplied generation must always match.
    public bool Accepts(string generation) => string.IsNullOrEmpty(generation)
        ? !RequireGeneration
        : generation.Length == 36 && Guid.TryParseExact(generation, "D", out Guid value) && value == GenerationId;

    public Guid GenerationId { get; }

    public DateTimeOffset StartedAt { get; }
}
