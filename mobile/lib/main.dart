import 'package:flutter/foundation.dart';
import 'package:material_ui/material_ui.dart';
import 'package:http/http.dart' as http;

import 'infrastructure/rest_cotaflow_api.dart';
import 'presentation/app.dart';

void main() {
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
  runApp(CotaFlowApp(api: RestCotaFlowApi(http.Client(), target)));
}
