import 'dart:convert';

import 'package:cotaflow_mobile/application/cotaflow_api.dart';
import 'package:cotaflow_mobile/infrastructure/rest_cotaflow_api.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';

const proposalId = '10000000-0000-4000-8000-000000000001';
final now = DateTime.utc(2026, 12, 17);
final origin = Uri.parse('https://cotaflow.test');
final session = Session(
  'auditor',
  'lab-token',
  now.add(const Duration(minutes: 2)),
);
const proposal = {
  'id': proposalId,
  'groupCode': 'G1',
  'applicantCode': 'C1',
  'status': 'Rejected',
  'createdAt': '2026-12-17T12:00:00Z',
  'updatedAt': '2026-12-17T12:01:00Z',
  'rejectionReason': 'Pendência fictícia',
  'version': 3,
};

void main() {
  test('comando envia a chave idempotente e auditoria lê a trilha', () async {
    final api = RestCotaFlowApi(
      MockClient((request) async {
        expect(request.headers['Authorization'], 'Bearer lab-token');
        if (request.method == 'POST') {
          expect(request.url.path, '/api/v1/proposals/$proposalId/reject');
          expect(request.headers['Idempotency-Key'], proposalId);
          expect(jsonDecode(request.body), {'reason': 'Pendência fictícia'});
            return http.Response.bytes(utf8.encode(jsonEncode(proposal)), 200);
        }
        expect(request.url.path, '/api/v1/proposals/$proposalId/audit');
        return http.Response(
          jsonEncode([
            {
              'proposalId': proposalId,
              'action': 'Rejected',
              'actorSubject': 'reviewer',
              'actorRole': 'Reviewer',
              'proposalVersion': 3,
              'occurredAt': '2026-12-17T12:01:00Z',
            },
          ]),
          200,
        );
      }),
      origin,
      now: () => now,
    );
    final rejected = await api.execute(
      session,
      ProposalAction.reject,
      proposalId,
      id: proposalId,
      body: {'reason': 'Pendência fictícia'},
    );
    expect(rejected.status, ProposalStatus.rejected);
    final audit = await api.audit(session, proposalId);
    expect(audit.single.actor, 'reviewer');
    expect(audit.single.action, 'Rejected');
  });

  test('login envia JSON e define a expiração sem armazenar a senha', () async {
    final claims = base64Url.encode(
      utf8.encode(jsonEncode({'role': 'Auditor'})),
    );
    final token = 'header.$claims.signature';
    final api = RestCotaFlowApi(
      MockClient((request) async {
        expect(request.url.path, '/api/v1/auth/login');
        expect(request.method, 'POST');
        expect(request.followRedirects, isFalse);
        expect(request.headers['Authorization'], isNull);
        expect(jsonDecode(request.body), {
          'username': 'auditor',
          'password': 'laboratório',
        });
        return http.Response(
          jsonEncode({
            'accessToken': token,
            'tokenType': 'Bearer',
            'expiresIn': 90,
          }),
          200,
        );
      }),
      origin,
      now: () => now,
    );
    final result = await api.login('auditor', 'laboratório');
    expect(result.token, token);
    expect(result.role, ProposalRole.auditor);
    expect(result.expiresAt, now.add(const Duration(seconds: 90)));
  });

  test(
    'listagem e detalhe enviam Bearer, filtro e paginação do contrato',
    () async {
      final api = RestCotaFlowApi(
        MockClient((request) async {
          expect(request.headers['Authorization'], 'Bearer lab-token');
          final detailed = request.url.path.endsWith(proposalId);
          if (!detailed) {
            expect(request.url.queryParameters, {
              'page': '2',
              'size': '20',
              'status': 'Rejected',
            });
          }
          return http.Response(
            jsonEncode(
              detailed
                  ? proposal
                  : {
                      'items': [proposal],
                      'page': 2,
                      'size': 20,
                      'total': 41,
                    },
            ),
            200,
            headers: {'content-type': 'application/json; charset=utf-8'},
          );
        }),
        origin,
        now: () => now,
      );
      final page = await api.list(
        session,
        page: 2,
        status: ProposalStatus.rejected,
      );
      expect(page.hasNext, isTrue);
      expect(page.items.single.id, proposalId);
      final detail = await api.detail(session, proposalId);
      expect(detail.rejectionReason, 'Pendência fictícia');
      expect(detail.status, ProposalStatus.rejected);
    },
  );

  test('401 encerra sessão, 403 preserva a distinção de autorização e 429 é explícito', () async {
    for (final (code, expected) in [
      (401, ApiFailure.expired),
      (403, ApiFailure.forbidden),
      (429, ApiFailure.throttled),
      (503, ApiFailure.unavailable),
    ]) {
      final api = RestCotaFlowApi(
        MockClient((_) async => http.Response('{}', code)),
        origin,
        now: () => now,
      );
      await expectLater(
        api.list(session, page: 1),
        throwsA(
          isA<ApiException>().having(
            (error) => error.failure,
            'falha',
            expected,
          ),
        ),
      );
    }
    final login = RestCotaFlowApi(
      MockClient((_) async => http.Response('{}', 401)),
      origin,
    );
    await expectLater(
      login.login('auditor', 'inválida'),
      throwsA(
        isA<ApiException>().having(
          (error) => error.failure,
          'falha',
          ApiFailure.invalidLogin,
        ),
      ),
    );
  });

  test(
    'sessão expirada não envia token e resposta inválida não vira proposta',
    () async {
      final expired = RestCotaFlowApi(
        MockClient((_) async => throw StateError('rede acionada')),
        origin,
        now: () => session.expiresAt,
      );
      await expectLater(
        expired.list(session, page: 1),
        throwsA(
          isA<ApiException>().having(
            (error) => error.failure,
            'falha',
            ApiFailure.expired,
          ),
        ),
      );
      final bad = RestCotaFlowApi(
        MockClient((_) async => http.Response('{"id":"malformado"}', 200)),
        origin,
        now: () => now,
      );
      await expectLater(
        bad.detail(session, proposalId),
        throwsA(
          isA<ApiException>().having(
            (error) => error.failure,
            'falha',
            ApiFailure.invalidResponse,
          ),
        ),
      );
    },
  );
}
