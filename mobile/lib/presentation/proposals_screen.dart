import 'package:material_ui/material_ui.dart';

import '../application/cotaflow_api.dart';
import 'proposal_action_dialog.dart';

final class ProposalsScreen extends StatefulWidget {
  const ProposalsScreen({
    super.key,
    required this.api,
    required this.session,
    required this.onLogout,
    required this.onExpired,
  });
  final CotaFlowApi api;
  final Session session;
  final VoidCallback onLogout;
  final VoidCallback onExpired;

  @override
  State<ProposalsScreen> createState() => _ProposalsScreenState();
}

class _ProposalsScreenState extends State<ProposalsScreen> {
  ProposalStatus? _filter;
  ProposalPage? _results;
  int _page = 1;
  String? _selected;
  Proposal? _detail;
  List<ProposalAuditEvent>? _audit;
  String? _error;
  bool _loading = true;
  int _request = 0;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final revision = ++_request;
    final selected = _selected;
    setState(() {
      _loading = true;
      _error = null;
      _audit = null;
    });
    try {
      if (selected == null) {
        final data = await widget.api.list(
          widget.session,
          page: _page,
          status: _filter,
        );
        if (mounted && revision == _request) setState(() => _results = data);
      } else {
        final data = await widget.api.detail(widget.session, selected);
        final audit = widget.session.role == ProposalRole.auditor
            ? await widget.api.audit(widget.session, selected)
            : null;
        if (mounted && revision == _request) {
          setState(() {
            _detail = data;
            _audit = audit;
          });
        }
      }
    } on ApiException catch (error) {
      if (!mounted || revision != _request) return;
      if (error.failure == ApiFailure.expired) {
        widget.onExpired();
      } else {
        setState(() => _error = error.message);
      }
    } finally {
      if (mounted && revision == _request) setState(() => _loading = false);
    }
  }

  void _open(String id) {
    _selected = id;
    _detail = null;
    _load();
  }

  void _back() {
    _selected = null;
    _detail = null;
    _load();
  }

  void _changePage(int page) {
    _page = page;
    _load();
  }

  Future<void> _act(ProposalAction action, {String? id}) async {
    final result = await showDialog<Object>(
      context: context,
      barrierDismissible: false,
      builder: (_) => ProposalActionDialog(
        action: action,
        execute: (key, body) =>
            widget.api.execute(widget.session, action, key, id: id, body: body),
      ),
    );
    if (!mounted) return;
    if (result == ApiFailure.expired) widget.onExpired();
    if (result is Proposal) _open(result.id);
  }

  @override
  Widget build(BuildContext context) {
    final details = _selected != null;
    return PopScope(
      canPop: !details,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop && details) _back();
      },
      child: Scaffold(
        appBar: AppBar(
          backgroundColor: Theme.of(context).scaffoldBackgroundColor,
          title: Text(details ? 'Detalhes da proposta' : 'CotaFlow'),
          leading: details ? BackButton(onPressed: _back) : null,
          actions: [
            IconButton(
              tooltip: 'Atualizar',
              onPressed: _loading ? null : _load,
              icon: const Icon(Icons.refresh),
            ),
            IconButton(
              tooltip: 'Sair',
              onPressed: widget.onLogout,
              icon: const Icon(Icons.logout),
            ),
            const SizedBox(width: 8),
          ],
        ),
        body: SafeArea(
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 780),
              child: details ? _buildDetails(context) : _buildList(context),
            ),
          ),
        ),
      ),
    );
  }

  Widget _buildList(BuildContext context) {
    final theme = Theme.of(context);
    final results = _results;
    final items = results?.items ?? [];
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(20, 14, 20, 14),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text(
                'Propostas',
                key: const Key('proposals-title'),
                style: theme.textTheme.headlineMedium!.copyWith(
                  fontWeight: FontWeight.w800,
                ),
              ),
              const SizedBox(height: 4),
              Text(
                'Sessão de ${widget.session.username}',
                style: theme.textTheme.bodyMedium,
              ),
              if (widget.session.role case final role?)
                Text(
                  'Papel: ${role.label}',
                  style: theme.textTheme.labelMedium,
                ),
              if (widget.session.role == ProposalRole.operator)
                Align(
                  alignment: Alignment.centerLeft,
                  child: FilledButton.icon(
                    onPressed: () => _act(ProposalAction.create),
                    icon: const Icon(Icons.add),
                    label: const Text('Nova proposta'),
                  ),
                ),
              const SizedBox(height: 18),
              InputDecorator(
                decoration: const InputDecoration(
                  labelText: 'Filtrar por situação',
                  prefixIcon: Icon(Icons.tune),
                ),
                child: DropdownButtonHideUnderline(
                  child: DropdownButton<ProposalStatus?>(
                    key: const Key('proposal-filter'),
                    isDense: true,
                    isExpanded: true,
                    value: _filter,
                    hint: const Text('Todas as situações'),
                    items: [
                      const DropdownMenuItem(child: Text('Todas as situações')),
                      for (final status in ProposalStatus.values)
                        DropdownMenuItem(
                          value: status,
                          child: Text(status.label),
                        ),
                    ],
                    onChanged: (value) {
                      _filter = value;
                      _changePage(1);
                    },
                  ),
                ),
              ),
            ],
          ),
        ),
        Expanded(
          child: _loading || _error != null
              ? _feedback()
              : items.isEmpty
              ? const Center(child: Text('Nenhuma proposta nesta página.'))
              : ListView.separated(
                  padding: const EdgeInsets.symmetric(
                    horizontal: 20,
                    vertical: 4,
                  ),
                  itemCount: items.length,
                  separatorBuilder: (_, _) => const SizedBox(height: 9),
                  itemBuilder: (context, index) => _ProposalTile(
                    proposal: items[index],
                    onTap: () => _open(items[index].id),
                  ),
                ),
        ),
        if (!_loading && _error == null && results != null)
          Padding(
            padding: const EdgeInsets.fromLTRB(20, 6, 20, 12),
            child: Row(
              mainAxisAlignment: MainAxisAlignment.spaceBetween,
              children: [
                Flexible(
                  child: Text(
                    '${results.total} ${results.total == 1 ? 'proposta' : 'propostas'}',
                  ),
                ),
                IconButton(
                  tooltip: 'Página anterior',
                  onPressed: _page > 1 ? () => _changePage(_page - 1) : null,
                  icon: const Icon(Icons.chevron_left),
                ),
                Text('Página ${results.page}'),
                IconButton(
                  tooltip: 'Próxima página',
                  onPressed: results.hasNext
                      ? () => _changePage(_page + 1)
                      : null,
                  icon: const Icon(Icons.chevron_right),
                ),
              ],
            ),
          ),
      ],
    );
  }

  Widget _feedback() {
    final error = _error;
    return Center(
      child: error == null
          ? const CircularProgressIndicator(
              semanticsLabel: 'Carregando propostas',
            )
          : Padding(
              padding: const EdgeInsets.all(20),
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  Semantics(
                    liveRegion: true,
                    child: Text(error, textAlign: TextAlign.center),
                  ),
                  const SizedBox(height: 12),
                  OutlinedButton(
                    onPressed: _load,
                    child: const Text('Tentar novamente'),
                  ),
                ],
              ),
            ),
    );
  }

  Widget _buildDetails(BuildContext context) {
    final proposal = _detail;
    if (_loading || _error != null || proposal == null) return _feedback();
    final theme = Theme.of(context);
    final localizations = MaterialLocalizations.of(context);
    final actions = switch ((widget.session.role, proposal.status)) {
      (ProposalRole.operator, ProposalStatus.draft) => [ProposalAction.submit],
      (ProposalRole.reviewer, ProposalStatus.submitted) => [
        ProposalAction.approve,
        ProposalAction.reject,
      ],
      _ => <ProposalAction>[],
    };
    return ListView(
      padding: const EdgeInsets.all(20),
      children: [
        Card(
          key: const Key('proposal-details-card'),
          margin: EdgeInsets.zero,
          color: Colors.white,
          child: Padding(
            padding: const EdgeInsets.all(20),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                _StatusLabel(proposal.status),
                const SizedBox(height: 12),
                Text(
                  proposal.applicantCode,
                  style: theme.textTheme.headlineSmall!.copyWith(
                    fontWeight: FontWeight.w800,
                  ),
                ),
                const SizedBox(height: 20),
                _Field('Grupo', proposal.groupCode),
                _Field('Identificador', proposal.id),
                _Field('Versão', '${proposal.version}'),
                _Field(
                  'Criada em',
                  localizations.formatCompactDate(proposal.createdAt.toLocal()),
                ),
                _Field(
                  'Atualizada em',
                  localizations.formatCompactDate(proposal.updatedAt.toLocal()),
                ),
                if (proposal.rejectionReason case final reason?)
                  _Field('Motivo da rejeição', reason),
                if (actions.isNotEmpty)
                  Wrap(
                    spacing: 8,
                    runSpacing: 8,
                    children: [
                      for (final action in actions)
                        FilledButton(
                          onPressed: () => _act(action, id: proposal.id),
                          child: Text(action.label),
                        ),
                    ],
                  ),
              ],
            ),
          ),
        ),
        if (_audit case final audit?)
          Padding(
            padding: const EdgeInsets.only(top: 20),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('Trilha de auditoria', style: theme.textTheme.titleLarge),
                if (audit.isEmpty) const Text('Nenhum evento registrado.'),
                for (final event in audit)
                  ListTile(
                    title: Text(
                      '${_eventLabel(event.action)} · versão ${event.version}',
                    ),
                    subtitle: Text(
                      '${event.role} · ${event.actor}\n${localizations.formatCompactDate(event.occurredAt.toLocal())} ${localizations.formatTimeOfDay(TimeOfDay.fromDateTime(event.occurredAt.toLocal()))}',
                    ),
                  ),
              ],
            ),
          ),
      ],
    );
  }

  static String _eventLabel(String action) => switch (action) {
    'Created' => 'Criada',
    'Submitted' => 'Enviada para análise',
    'Approved' => 'Aprovada',
    'Rejected' => 'Rejeitada',
    _ => action,
  };
}

class _ProposalTile extends StatelessWidget {
  const _ProposalTile({required this.proposal, required this.onTap});
  final Proposal proposal;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => Card(
    color: Colors.white,
    margin: EdgeInsets.zero,
    child: ListTile(
      key: ValueKey('proposal-${proposal.id}'),
      contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
      leading: const Icon(Icons.description_outlined),
      title: Text(
        proposal.applicantCode,
        style: const TextStyle(fontWeight: FontWeight.w700),
      ),
      subtitle: Padding(
        padding: const EdgeInsets.only(top: 5),
        child: Wrap(
          spacing: 10,
          runSpacing: 4,
          crossAxisAlignment: WrapCrossAlignment.center,
          children: [Text(proposal.groupCode), _StatusLabel(proposal.status)],
        ),
      ),
      trailing: const Icon(Icons.chevron_right),
      onTap: onTap,
    ),
  );
}

class _StatusLabel extends StatelessWidget {
  const _StatusLabel(this.status);
  final ProposalStatus status;

  @override
  Widget build(BuildContext context) {
    final (background, foreground) = switch (status) {
      ProposalStatus.draft => (
        const Color(0xffecf0ee),
        const Color(0xff3e534b),
      ),
      ProposalStatus.submitted => (
        const Color(0xffffedcb),
        const Color(0xff69470d),
      ),
      ProposalStatus.approved => (
        const Color(0xffd6efe1),
        const Color(0xff165846),
      ),
      ProposalStatus.rejected => (
        const Color(0xffffe5e4),
        const Color(0xff812b29),
      ),
    };
    return DecoratedBox(
      decoration: BoxDecoration(
        color: background,
        borderRadius: BorderRadius.circular(12),
      ),
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 4),
        child: Text(
          status.label,
          style: TextStyle(
            color: foreground,
            fontSize: 12,
            fontWeight: FontWeight.w600,
          ),
        ),
      ),
    );
  }
}

class _Field extends StatelessWidget {
  const _Field(this.label, this.value);
  final String label;
  final String value;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.only(bottom: 13),
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(label, style: Theme.of(context).textTheme.labelMedium),
        SelectableText(value),
      ],
    ),
  );
}
