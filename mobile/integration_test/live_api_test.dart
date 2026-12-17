import 'package:cotaflow_mobile/main.dart' as app;
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:integration_test/integration_test.dart';

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();

  testWidgets('Android consulta propostas de uma API CotaFlow real', (
    tester,
  ) async {
    const password = String.fromEnvironment('COTAFLOW_TEST_AUDITOR_PASSWORD');
    expect(
      password,
      isNotEmpty,
      reason: 'Use scripts/test-mobile.ps1 para preparar a API de teste.',
    );
    app.main();
    await tester.pumpAndSettle();

    Future<void> enter(String secret) async {
      await tester.enterText(
        find.byKey(const Key('login-username')),
        'auditor',
      );
      await tester.enterText(find.byKey(const Key('login-password')), secret);
      await tester.ensureVisible(find.byKey(const Key('login-submit')));
      await tester.tap(find.byKey(const Key('login-submit')));
    }

    await enter('senha-incorreta-de-teste');
    await _waitFor(tester, find.text('Usuário ou senha inválidos.'));
    await enter(password);
    await _waitFor(tester, find.text('LOAD-24'));
    expect(find.text('24 propostas'), findsOneWidget);

    await tester.tap(find.byTooltip('Próxima página'));
    await _waitFor(tester, find.text('Página 2'));
    expect(find.text('LOAD-4'), findsOneWidget);
    await tester.tap(find.byKey(const Key('proposal-filter')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Aprovada').last);
    await _waitFor(tester, find.text('LOAD-23'));
    expect(find.text('6 propostas'), findsOneWidget);
    expect(find.text('Página 1'), findsOneWidget);

    await tester.tap(find.text('LOAD-23'));
    await _waitFor(tester, find.text('Identificador'));
    expect(find.text('Detalhes da proposta'), findsOneWidget);
    expect(find.text('10000000-0000-4000-8000-000000000017'), findsOneWidget);
    expect(
      find.descendant(
        of: find.byKey(const Key('proposal-details-card')),
        matching: find.text('Aprovada'),
      ),
      findsOneWidget,
    );

    await tester.tap(find.byTooltip('Sair'));
    await _waitFor(tester, find.byKey(const Key('login-submit')));
    expect(find.text('LOAD-23'), findsNothing);
  });
}

Future<void> _waitFor(WidgetTester tester, Finder finder) async {
  // Network runs outside the widget scheduler. A perpetual progress indicator cannot settle it.
  for (var attempt = 0; attempt < 120; attempt++) {
    await tester.pump(const Duration(milliseconds: 100));
    if (finder.evaluate().isNotEmpty) return;
    await Future<void>.delayed(const Duration(milliseconds: 100));
  }
  expect(finder, findsOneWidget);
}
