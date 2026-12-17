import 'dart:math';

import 'package:material_ui/material_ui.dart';

import '../application/cotaflow_api.dart';

class ProposalActionDialog extends StatefulWidget {
  const ProposalActionDialog({
    super.key,
    required this.action,
    required this.execute,
  });

  final ProposalAction action;
  final Future<Proposal> Function(String key, Map<String, String>? body)
  execute;

  @override
  State<ProposalActionDialog> createState() => _ProposalActionDialogState();
}

class _ProposalActionDialogState extends State<ProposalActionDialog> {
  final _form = GlobalKey<FormState>();
  final _values = <String, String>{};
  String? _key;
  String? _error;
  bool _busy = false;

  Future<void> _confirm() async {
    if (_busy || !_form.currentState!.validate()) return;
    final key = _key ??= _newKey();
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final result = await widget.execute(
        key,
        _values.isEmpty ? null : Map.of(_values),
      );
      if (mounted) Navigator.pop(context, result);
    } on ApiException catch (error) {
      if (!mounted) return;
      if (error.failure == ApiFailure.expired) {
        Navigator.pop(context, error.failure);
        return;
      }
      setState(() {
        _busy = false;
        if (error.failure != ApiFailure.unavailable &&
            error.failure != ApiFailure.invalidResponse) {
          _key = null;
        }
        _error = _key == null
            ? error.message
            : 'O resultado ainda não foi confirmado. Tente novamente.';
      });
    }
  }

  static String _newKey() {
    final random = Random.secure();
    final bytes = List.generate(16, (_) => random.nextInt(256));
    bytes[6] = (bytes[6] & 15) | 64;
    bytes[8] = (bytes[8] & 63) | 128;
    final hex = bytes
        .map((value) => value.toRadixString(16).padLeft(2, '0'))
        .join();
    return '${hex.substring(0, 8)}-${hex.substring(8, 12)}-${hex.substring(12, 16)}-${hex.substring(16, 20)}-${hex.substring(20)}';
  }

  Widget _field(String key, String label) => Padding(
    padding: const EdgeInsets.only(bottom: 12),
    child: TextFormField(
      enabled: _key == null,
      decoration: InputDecoration(labelText: label),
      onChanged: (value) => _values[key] = value.trim(),
      validator: (value) =>
          value == null || value.trim().isEmpty ? 'Preencha este campo.' : null,
    ),
  );

  @override
  Widget build(BuildContext context) => PopScope(
    canPop: !_busy,
    child: AlertDialog(
      title: Text(widget.action.label),
      scrollable: true,
      content: Form(
        key: _form,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            if (widget.action == ProposalAction.create) ...[
              _field('groupCode', 'Código do grupo'),
              _field('applicantCode', 'Código do candidato'),
            ] else if (widget.action == ProposalAction.reject)
              _field('reason', 'Motivo da rejeição')
            else
              const Text('Confirma a alteração de situação desta proposta?'),
            if (_error case final error?)
              Semantics(liveRegion: true, child: Text(error)),
          ],
        ),
      ),
      actions: [
        TextButton(
          onPressed: _busy ? null : () => Navigator.pop(context),
          child: const Text('Fechar'),
        ),
        FilledButton(
          onPressed: _busy ? null : _confirm,
          child: Text(
            _busy
                ? 'Enviando…'
                : _key != null
                ? 'Tentar novamente'
                : 'Confirmar',
          ),
        ),
      ],
    ),
  );
}
