import 'dart:convert';

import '../application/cotaflow_api.dart';

// The claim configures presentation only. The API authorizes every operation.
ProposalRole? tokenRole(String token) {
  try {
    final parts = token.split('.');
    if (parts.length != 3) return null;
    final claims = jsonDecode(
      utf8.decode(base64Url.decode(base64Url.normalize(parts[1]))),
    );
    if (claims is! Map<String, dynamic>) return null;
    final claim = claims['role'];
    final role = claim is List && claim.length == 1 ? claim.single : claim;
    for (final value in ProposalRole.values) {
      if (value.label == role) return value;
    }
  } on FormatException {
    return null;
  }
  return null;
}
