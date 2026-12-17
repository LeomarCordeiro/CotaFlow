import 'cotaflow_api.dart';

abstract interface class OidcLogin {
  Future<Session> signIn();
}

final class OidcLoginException implements Exception {
  const OidcLoginException(this.message);

  final String message;
}
