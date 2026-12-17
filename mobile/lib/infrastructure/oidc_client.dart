import 'package:oidc/oidc.dart';

import '../application/cotaflow_api.dart';
import '../application/oidc_login.dart';
import 'token_role.dart';

bool isHttpsEndpoint(Uri? uri) =>
    uri != null &&
    uri.scheme == 'https' &&
    uri.host.isNotEmpty &&
    uri.userInfo.isEmpty &&
    !uri.hasQuery &&
    !uri.hasFragment;

final class MobileOidcClient implements OidcLogin {
  MobileOidcClient({
    required Uri issuer,
    required String clientId,
    required String scope,
    required Uri callback,
  }) : _manager = OidcUserManager.lazy(
         discoveryDocumentUri: OidcUtils.getOpenIdConfigWellKnownUri(issuer),
         clientCredentials: OidcClientAuthentication.none(clientId: clientId),
         store: OidcMemoryStore(),
         settings: OidcUserManagerSettings(
           expectedIssuer: issuer,
           redirectUri: callback,
           scope: ['openid', 'profile', scope],
           prompt: ['login'],
           userInfoSettings: const OidcUserInfoSettings(
             sendUserInfoRequest: false,
             followDistributedClaims: false,
           ),
           options: const OidcPlatformSpecificOptions(
             web: OidcPlatformSpecificOptions_Web(flowTimeoutSeconds: 300),
             android: OidcNativeOptionsAndroid(flowTimeoutSeconds: 300),
           ),
         ),
       );

  final OidcUserManager _manager;
  Future<void>? _initialization;

  Future<void> prepare() => _initialization ??= _initialize();

  Future<void> _initialize() async {
    try {
      await _manager.init();
      final metadata = _manager.discoveryDocument;
      if (!isHttpsEndpoint(metadata.authorizationEndpoint) ||
          !isHttpsEndpoint(metadata.tokenEndpoint) ||
          !isHttpsEndpoint(metadata.jwksUri) ||
          (metadata.pushedAuthorizationRequestEndpoint != null &&
              !isHttpsEndpoint(metadata.pushedAuthorizationRequestEndpoint))) {
        throw const FormatException('Endpoints OIDC inválidos.');
      }
    } catch (_) {
      _initialization = null;
      throw const OidcLoginException(
        'Não foi possível acessar o provedor de identidade. Tente novamente.',
      );
    }
  }

  @override
  Future<Session> signIn() async {
    await prepare();
    try {
      final user = await _manager.loginAuthorizationCodeFlow();
      if (user == null) {
        throw const OidcLoginException('O login foi cancelado.');
      }
      final token = user.token.accessToken;
      final expiry = user.token.calculateExpiresAt();
      if (token == null ||
          token.isEmpty ||
          RegExp(r'\s').hasMatch(token) ||
          user.token.tokenType?.toLowerCase() != 'bearer' ||
          expiry == null ||
          !expiry.isAfter(DateTime.now())) {
        throw const FormatException('Token de acesso inválido.');
      }
      final displayName = user.aggregatedClaims['preferred_username'];
      return Session(
        displayName is String && displayName.isNotEmpty
            ? displayName
            : user.uidRequired,
        token,
        expiry,
        role: tokenRole(token),
      );
    } on OidcLoginException {
      rethrow;
    } catch (_) {
      throw const OidcLoginException(
        'Não foi possível concluir o login. Inicie uma nova tentativa.',
      );
    } finally {
      // The app session owns only the access token, until expiration or logout.
      await _manager.forgetUser();
    }
  }
}
