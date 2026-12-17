import 'dart:io';

import 'package:cotaflow_mobile/application/cotaflow_api.dart';
import 'package:cotaflow_mobile/infrastructure/rest_cotaflow_api.dart';
import 'package:http/http.dart' as http;

void check(bool condition, String message) {
  if (!condition) throw StateError(message);
}

Future<void> main() async {
  final port = int.tryParse(
    Platform.environment['COTAFLOW_TEST_API_PORT'] ?? '',
  );
  final password = Platform.environment['COTAFLOW_TEST_AUDITOR_PASSWORD'];
  if (port == null ||
      port < 1024 ||
      port > 65535 ||
      password == null ||
      password.isEmpty) {
    throw StateError('Execute scripts/test-mobile.ps1 -Rest.');
  }

  final client = http.Client();
  try {
    final api = RestCotaFlowApi(client, Uri.parse('http://127.0.0.1:$port'));
    try {
      await api.login('auditor', 'senha-incorreta-de-teste');
      throw StateError('A API aceitou a senha incorreta.');
    } on ApiException catch (error) {
      check(
        error.failure == ApiFailure.invalidLogin,
        'Falha de login inesperada.',
      );
    }

    final session = await api.login('auditor', password);
    final first = await api.list(session, page: 1);
    check(
      first.total == 24 &&
          first.items.first.applicantCode == 'LOAD-24' &&
          first.hasNext,
      'Primeira página inválida.',
    );
    final second = await api.list(session, page: 2);
    check(
      second.items.length == 4 &&
          second.items.first.applicantCode == 'LOAD-4' &&
          !second.hasNext,
      'Segunda página inválida.',
    );
    final filtered = await api.list(
      session,
      page: 1,
      status: ProposalStatus.approved,
    );
    check(
      filtered.total == 6 &&
          filtered.items.every(
            (item) => item.status == ProposalStatus.approved,
          ),
      'Filtro de propostas aprovadas inválido.',
    );
    final detail = await api.detail(session, filtered.items.first.id);
    check(
      detail.applicantCode == 'LOAD-23' &&
          detail.status == ProposalStatus.approved,
      'Detalhe da proposta inválido.',
    );
    stdout.writeln(
      'FLUTTER REST OK: login 401/200, Bearer, paginação, filtro e detalhe.',
    );
  } finally {
    client.close();
  }
}
