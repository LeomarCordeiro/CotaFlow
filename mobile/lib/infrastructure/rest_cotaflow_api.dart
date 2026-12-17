import 'dart:async';
import 'dart:convert';

import 'package:http/http.dart' as http;

import '../application/cotaflow_api.dart';
import 'token_role.dart';

final class RestCotaFlowApi implements CotaFlowApi {
  RestCotaFlowApi(this._client, this._origin, {DateTime Function()? now})
    : _now = now ?? DateTime.now;

  final http.Client _client;
  final Uri _origin;
  final DateTime Function() _now;

  @override
  Future<Session> login(String username, String password) async {
    final started = _now();
    final result = _object(
      await _request(
        'POST',
        ['api', 'v1', 'auth', 'login'],
        body: {'username': username, 'password': password},
      ),
    );
    final token = result['accessToken'];
    final expires = result['expiresIn'];
    final type = result['tokenType'];
    if (token is! String ||
        token.isEmpty ||
        RegExp(r'\s').hasMatch(token) ||
        type is! String ||
        type.toLowerCase() != 'bearer' ||
        expires is! int ||
        expires <= 0 ||
        expires > 86400) {
      throw const ApiException(ApiFailure.invalidResponse);
    }
    return Session(
      username,
      token,
      started.add(Duration(seconds: expires)),
      role: tokenRole(token),
    );
  }

  @override
  Future<ProposalPage> list(
    Session session, {
    required int page,
    ProposalStatus? status,
  }) async {
    const size = 20;
    final result = _object(
      await _request(
        'GET',
        ['api', 'v1', 'proposals'],
        session: session,
        query: {
          'page': '$page',
          'size': '$size',
          if (status != null) 'status': status.apiValue,
        },
      ),
    );
    final items = result['items'];
    final total = result['total'];
    if (items is! List ||
        total is! int ||
        total < 0 ||
        result['page'] != page ||
        result['size'] != size ||
        items.length > size) {
      throw const ApiException(ApiFailure.invalidResponse);
    }
    return ProposalPage(
      List.unmodifiable(items.map(_proposal)),
      page,
      size,
      total,
    );
  }

  @override
  Future<Proposal> detail(Session session, String id) async {
    final result = _proposal(
      await _request('GET', ['api', 'v1', 'proposals', id], session: session),
    );
    if (result.id != id) throw const ApiException(ApiFailure.invalidResponse);
    return result;
  }

  @override
  Future<Proposal> execute(
    Session session,
    ProposalAction action,
    String idempotencyKey, {
    String? id,
    Map<String, String>? body,
  }) async {
    final result = _proposal(
      await _request(
        'POST',
        [
          'api',
          'v1',
          'proposals',
          if (action != ProposalAction.create) ...[id!, action.name],
        ],
        session: session,
        body: body,
        idempotencyKey: idempotencyKey,
      ),
    );
    if (id != null && result.id != id) {
      throw const ApiException(ApiFailure.invalidResponse);
    }
    return result;
  }

  @override
  Future<List<ProposalAuditEvent>> audit(Session session, String id) async {
    final result = await _request('GET', [
      'api',
      'v1',
      'proposals',
      id,
      'audit',
    ], session: session);
    if (result is! List) throw const ApiException(ApiFailure.invalidResponse);
    return [
      for (final entry in result)
        switch (_object(entry)) {
          {
            'proposalId': final String proposalId,
            'action': final String action,
            'actorSubject': final String actor,
            'actorRole': final String role,
            'proposalVersion': final int version,
            'occurredAt': final String timestamp,
          }
              when proposalId == id && DateTime.tryParse(timestamp) != null =>
            (
              action: action,
              actor: actor,
              role: role,
              version: version,
              occurredAt: DateTime.parse(timestamp),
            ),
          _ => throw const ApiException(ApiFailure.invalidResponse),
        },
    ];
  }

  Future<Object?> _request(
    String method,
    List<String> path, {
    Session? session,
    Map<String, String>? query,
    Map<String, String>? body,
    String? idempotencyKey,
  }) async {
    if (session != null && !session.expiresAt.isAfter(_now())) {
      throw const ApiException(ApiFailure.expired);
    }
    final request =
        http.Request(
            method,
            _origin.replace(pathSegments: path, queryParameters: query),
          )
          ..followRedirects = false
          ..headers['Accept'] = 'application/json';
    if (session != null) {
      request.headers['Authorization'] = 'Bearer ${session.token}';
    }
    if (idempotencyKey != null) {
      request.headers['Idempotency-Key'] = idempotencyKey;
    }
    if (body != null) {
      request.headers['Content-Type'] = 'application/json; charset=utf-8';
      request.body = jsonEncode(body);
    }
    final http.Response response;
    try {
      response = await _client
          .send(request)
          .then(http.Response.fromStream)
          .timeout(const Duration(seconds: 10));
    } on TimeoutException {
      throw const ApiException(ApiFailure.unavailable);
    } on http.ClientException {
      throw const ApiException(ApiFailure.unavailable);
    }
    final code = response.statusCode;
    if (code < 200 || code >= 300) {
      throw ApiException(switch (code) {
        401 => session == null ? ApiFailure.invalidLogin : ApiFailure.expired,
        400 => ApiFailure.invalidInput,
        403 => ApiFailure.forbidden,
        404 => ApiFailure.missing,
        409 => ApiFailure.conflict,
        422 => ApiFailure.groupUnavailable,
        429 => ApiFailure.throttled,
        >= 500 => ApiFailure.unavailable,
        _ => ApiFailure.invalidResponse,
      });
    }
    try {
      return jsonDecode(utf8.decode(response.bodyBytes));
    } on FormatException {
      throw const ApiException(ApiFailure.invalidResponse);
    }
  }

  static Map<String, dynamic> _object(Object? value) =>
      value is Map<String, dynamic>
      ? value
      : throw const ApiException(ApiFailure.invalidResponse);

  static Proposal _proposal(Object? json) {
    if (json is! Map<String, dynamic>) {
      throw const ApiException(ApiFailure.invalidResponse);
    }
    final id = json['id'];
    final group = json['groupCode'];
    final applicant = json['applicantCode'];
    final version = json['version'];
    final reason = json['rejectionReason'];
    final created = json['createdAt'];
    final updated = json['updatedAt'];
    if (id is! String ||
        !_uuid.hasMatch(id) ||
        group is! String ||
        applicant is! String ||
        version is! int ||
        version < 1 ||
        (reason != null && reason is! String) ||
        created is! String ||
        updated is! String) {
      throw const ApiException(ApiFailure.invalidResponse);
    }
    try {
      return Proposal(
        id: id,
        groupCode: group,
        applicantCode: applicant,
        status: ProposalStatus.parse(json['status']),
        createdAt: DateTime.parse(created),
        updatedAt: DateTime.parse(updated),
        version: version,
        rejectionReason: reason as String?,
      );
    } on FormatException {
      throw const ApiException(ApiFailure.invalidResponse);
    }
  }

  static final _uuid = RegExp(
    r'^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$',
    caseSensitive: false,
  );
}
