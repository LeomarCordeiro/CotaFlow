import 'package:flutter/foundation.dart';
import 'package:material_ui/material_ui.dart';
import 'package:http/http.dart' as http;

import 'infrastructure/rest_cotaflow_api.dart';
import 'infrastructure/oidc_client.dart';
import 'presentation/app.dart';

void main() {
  const mode = String.fromEnvironment(
    'COTAFLOW_AUTH',
    defaultValue: 'laboratory',
  );
  const configured = String.fromEnvironment('COTAFLOW_API_URL');
  final target = configured.isEmpty
      ? (kIsWeb
            ? Uri.parse(Uri.base.origin)
            : Uri.parse('http://10.0.2.2:5080'))
      : Uri.tryParse(configured);
  const labHosts = {'127.0.0.1', 'localhost', '10.0.2.2', '::1'};
  if (target == null ||
      target.host.isEmpty ||
      target.userInfo.isNotEmpty ||
      (target.path.isNotEmpty && target.path != '/') ||
      target.hasQuery ||
      target.hasFragment ||
      !(target.scheme == 'https' ||
          (target.scheme == 'http' &&
              labHosts.contains(target.host) &&
              (kIsWeb || !kReleaseMode)))) {
    runApp(
      const MaterialApp(
        home: Scaffold(
          body: Center(
            child: Text(
              'Configure COTAFLOW_API_URL com a origem HTTPS da API.',
            ),
          ),
        ),
      ),
    );
    return;
  }
  if (mode == 'laboratory') {
    runApp(CotaFlowApp(api: RestCotaFlowApi(http.Client(), target)));
    return;
  }
  final issuer = Uri.tryParse(
    const String.fromEnvironment('COTAFLOW_OIDC_AUTHORITY'),
  );
  const clientId = String.fromEnvironment('COTAFLOW_OIDC_CLIENT_ID');
  const scope = String.fromEnvironment('COTAFLOW_OIDC_SCOPE');
  if (mode != 'oidc' ||
      !isHttpsEndpoint(target) ||
      !isHttpsEndpoint(issuer) ||
      clientId.isEmpty ||
      scope.isEmpty ||
      RegExp(r'\s').hasMatch(scope) ||
      (kIsWeb
          ? Uri.base.scheme != 'https'
          : defaultTargetPlatform != TargetPlatform.android)) {
    runApp(
      const MaterialApp(
        home: Scaffold(
          body: Center(child: Text('Configuração de autenticação inválida.')),
        ),
      ),
    );
    return;
  }
  final oidc = MobileOidcClient(
    issuer: issuer!,
    clientId: clientId,
    scope: scope,
    callback: kIsWeb
        ? Uri.parse(Uri.base.origin).resolve('/auth-redirect.html')
        : Uri.parse('br.com.leomarcordeiro.cotaflow:/oauth2redirect'),
  );
  // Warm up discovery before the browser must open from a user gesture.
  oidc.prepare().ignore();
  runApp(CotaFlowApp(api: RestCotaFlowApi(http.Client(), target), oidc: oidc));
}
