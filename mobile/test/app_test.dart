import 'package:cotaflow_mobile/application/cotaflow_api.dart';
import 'package:cotaflow_mobile/application/oidc_login.dart';
import 'package:cotaflow_mobile/presentation/app.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';

class FakeApi implements CotaFlowApi {
  bool expire = false;
  bool forbidden = false;
  final requests = <(int, ProposalStatus?)>[];
  final proposal = Proposal(
    id: 'synthetic-1',
    groupCode: 'GRP-TESTE',
    applicantCode: 'CAND-TESTE',
    status: ProposalStatus.approved,
    createdAt: DateTime.utc(2026),
    updatedAt: DateTime.utc(2026),
    version: 3,
  );

  @override
  Future<Session> login(String username, String password) async {
    if (password != 'secret') throw const ApiException(ApiFailure.invalidLogin);
    return Session(
      username,
      'test-token',
      DateTime.now().add(const Duration(minutes: 5)),
    );
  }

  @override
  Future<ProposalPage> list(
    Session session, {
    required int page,
    ProposalStatus? status,
  }) async {
    requests.add((page, status));
    if (expire) throw const ApiException(ApiFailure.expired);
    if (forbidden) throw const ApiException(ApiFailure.forbidden);
    return ProposalPage([proposal], page, 20, 35);
  }

  @override
  Future<Proposal> detail(Session session, String id) async => proposal;
}

Future<void> login(WidgetTester tester, {String password = 'secret'}) async {
  await tester.enterText(find.byKey(const Key('login-username')), 'reviewer');
  await tester.enterText(find.byKey(const Key('login-password')), password);
  await tester.tap(find.byKey(const Key('login-submit')));
  await tester.pumpAndSettle();
}

class FakeOidcLogin implements OidcLogin {
  bool cancelled = true;

  @override
  Future<Session> signIn() async {
    if (cancelled) throw const OidcLoginException('O login foi cancelado.');
    return Session(
      'oidc-auditor',
      'oidc-test-token',
      DateTime.now().add(const Duration(minutes: 5)),
    );
  }
}

void main() {
  testWidgets('OIDC usa o provedor, permite tentar novamente e encerra a sessão', (
    tester,
  ) async {
    final oidc = FakeOidcLogin();
    final api = FakeApi();
    await tester.pumpWidget(CotaFlowApp(api: api, oidc: oidc));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('login-password')), findsNothing);
    final button = find.byKey(const Key('login-submit'));
    await tester.tap(button);
    await tester.pumpAndSettle();
    expect(find.text('O login foi cancelado.'), findsOneWidget);
    oidc.cancelled = false;
    await tester.tap(button);
    await tester.pumpAndSettle();
    expect(find.text('Sessão de oidc-auditor'), findsOneWidget);
    expect(api.requests.single, (1, null));
    await tester.tap(find.byTooltip('Sair'));
    await tester.pumpAndSettle();
    expect(button, findsOneWidget);
  });

  testWidgets('login inválido, paginação, filtro, detalhes e logout', (
    tester,
  ) async {
    final api = FakeApi();
    await tester.pumpWidget(CotaFlowApp(api: api));
    await tester.pumpAndSettle();
    await login(tester, password: 'wrong');
    expect(find.text('Usuário ou senha inválidos.'), findsOneWidget);
    await login(tester);
    expect(find.text('Sessão de reviewer'), findsOneWidget);
    await tester.tap(find.byTooltip('Próxima página'));
    await tester.pumpAndSettle();
    expect(api.requests.last, (2, null));
    await tester.tap(find.byKey(const Key('proposal-filter')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Aprovada').last);
    await tester.pumpAndSettle();
    expect(api.requests.last, (1, ProposalStatus.approved));
    await tester.tap(find.byKey(const ValueKey('proposal-synthetic-1')));
    await tester.pumpAndSettle();
    expect(find.text('Detalhes da proposta'), findsOneWidget);
    expect(find.text('Identificador'), findsOneWidget);
    await tester.tap(find.byTooltip('Sair'));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('login-password')), findsOneWidget);
    expect(find.text('CAND-TESTE'), findsNothing);
  });

  testWidgets('403 mantém sessão, 401 volta ao login', (tester) async {
    final api = FakeApi()..forbidden = true;
    await tester.pumpWidget(CotaFlowApp(api: api));
    await tester.pumpAndSettle();
    await login(tester);
    expect(
      find.text('Sua conta não tem acesso a esta consulta.'),
      findsOneWidget,
    );
    expect(find.byTooltip('Sair'), findsOneWidget);
    api.expire = true;
    await tester.tap(find.text('Tentar novamente'));
    await tester.pumpAndSettle();
    expect(find.text('Sua sessão expirou. Entre novamente.'), findsOneWidget);
    expect(find.byKey(const Key('login-submit')), findsOneWidget);
  });
}
