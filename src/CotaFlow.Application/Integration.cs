namespace CotaFlow.Application;

// Outbound port for a fictitious group catalog maintained by another system.
public sealed record GroupCatalogEntry(string Code, bool AcceptsProposals);
public interface IGroupCatalog
{
    Task<GroupCatalogEntry?> FindAsync(string groupCode, CancellationToken ct);
}

public enum CatalogFailure { Unavailable, Timeout, BadResponse }
public sealed class CatalogException(CatalogFailure failure)
    : Exception("Não foi possível consultar o catálogo de grupos.")
{
    public CatalogFailure Failure { get; } = failure;
}
public sealed class GroupUnavailableException()
    : Exception("O grupo fictício não existe ou não está aberto para propostas.") { }
