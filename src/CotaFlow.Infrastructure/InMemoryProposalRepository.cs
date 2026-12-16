using CotaFlow.Application;
using CotaFlow.Domain;

namespace CotaFlow.Infrastructure;

public sealed class InMemoryProposalRepository : IProposalRepository
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, (Proposal Proposal, ProposalAuditEntry[] Audit)> _items = new();
    private readonly Dictionary<(string Subject, Guid Key), StoredCommand> _commands = new();

    public Task<CommandResult?> FindReplayAsync(CommandIdentity command, CancellationToken ct)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<CommandResult?>(Replay(command));
        }
    }

    public Task<CommandResult> CommitAsync(CommandIdentity command, Proposal? expected, Proposal next,
        ProposalAuditEntry audit, CancellationToken ct)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            if (Replay(command) is { } replay) return Task.FromResult(replay);
            audit.ValidateFor(expected, next);
            if (audit.ActorSubject != command.Subject) throw new ArgumentException("Ator incompatível.");
            ProposalAuditEntry[] entries;
            if (expected is null)
            {
                if (_items.ContainsKey(next.Id)) throw new ProposalConflictException();
                entries = [audit];
            }
            else
            {
                if (next.Id != expected.Id || next.Version != expected.Version + 1)
                    throw new ArgumentException("Snapshot incompatível.");
                if (!_items.TryGetValue(expected.Id, out var item) || !ReferenceEquals(item.Proposal, expected))
                    throw new ProposalConflictException();
                entries = [.. item.Audit, audit];
            }

            var snapshot = ProposalSnapshot.From(next);
            var stored = new StoredCommand(command.Fingerprint, snapshot);
            // All changes are visible together under this lock; no cancellation after commit begins.
            _items[next.Id] = (next, entries);
            _commands.Add((command.Subject, command.Key), stored);
            return Task.FromResult(new CommandResult(snapshot, false));
        }
    }

    private CommandResult? Replay(CommandIdentity command) =>
        _commands.TryGetValue((command.Subject, command.Key), out var stored) ? stored.Replay(command) : null;

    public Task<Proposal?> FindAsync(Guid id, CancellationToken ct)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<Proposal?>(_items.TryGetValue(id, out var item) ? item.Proposal : null);
        }
    }

    public Task<ProposalPage> ListAsync(ProposalStatus? status, int page, int size, CancellationToken ct)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = _items.Values.Select(x => x.Proposal)
                .Where(p => status is null || p.Status == status)
                .OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id).ToArray();
            return Task.FromResult(new ProposalPage(
                snapshot.Skip((page - 1) * size).Take(size).ToArray(),
                page, size, snapshot.Length));
        }
    }

    public Task<IReadOnlyList<ProposalAuditEntry>> ReadAuditAsync(Guid id, CancellationToken ct)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ProposalAuditEntry>>(
                _items.TryGetValue(id, out var item) ? item.Audit.ToArray() : []);
        }
    }
}
