enum ProposalStatus {
  draft('Draft', 'Rascunho'),
  submitted('Submitted', 'Em análise'),
  approved('Approved', 'Aprovada'),
  rejected('Rejected', 'Rejeitada');

  const ProposalStatus(this.apiValue, this.label);
  final String apiValue;
  final String label;

  static ProposalStatus parse(Object? value) => values.firstWhere(
    (status) => status.apiValue == value,
    orElse: () => throw const FormatException('Estado inválido.'),
  );
}

final class Proposal {
  const Proposal({
    required this.id,
    required this.groupCode,
    required this.applicantCode,
    required this.status,
    required this.createdAt,
    required this.updatedAt,
    required this.version,
    this.rejectionReason,
  });

  final String id;
  final String groupCode;
  final String applicantCode;
  final ProposalStatus status;
  final DateTime createdAt;
  final DateTime updatedAt;
  final int version;
  final String? rejectionReason;
}

final class ProposalPage {
  const ProposalPage(this.items, this.page, this.size, this.total);
  final List<Proposal> items;
  final int page;
  final int size;
  final int total;
  bool get hasNext => page < 10000 && page * size < total;
}

final class Session {
  const Session(this.username, this.token, this.expiresAt, {this.role});
  final String username;
  final String token;
  final DateTime expiresAt;
  final ProposalRole? role;
}

enum ProposalRole {
  operator('Operator'),
  reviewer('Reviewer'),
  auditor('Auditor');

  const ProposalRole(this.label);
  final String label;
}

enum ProposalAction {
  create('Criar proposta'),
  submit('Enviar para análise'),
  approve('Aprovar proposta'),
  reject('Rejeitar proposta');

  const ProposalAction(this.label);
  final String label;
}

typedef ProposalAuditEvent = ({
  String action,
  String actor,
  String role,
  int version,
  DateTime occurredAt,
});

enum ApiFailure {
  invalidLogin,
  expired,
  forbidden,
  missing,
  throttled,
  invalidInput,
  conflict,
  groupUnavailable,
  unavailable,
  invalidResponse,
}

final class ApiException implements Exception {
  const ApiException(this.failure);
  final ApiFailure failure;

  String get message => switch (failure) {
    ApiFailure.invalidLogin => 'Usuário ou senha inválidos.',
    ApiFailure.expired => 'Sua sessão expirou. Entre novamente.',
    ApiFailure.forbidden => 'Sua conta não tem acesso a esta operação.',
    ApiFailure.missing => 'A proposta não está disponível.',
    ApiFailure.throttled =>
      'Muitas tentativas. Aguarde um minuto e tente novamente.',
    ApiFailure.invalidInput => 'Confira os dados informados.',
    ApiFailure.conflict => 'A proposta mudou. Atualize e tente novamente.',
    ApiFailure.groupUnavailable =>
      'O grupo está indisponível para novas propostas.',
    ApiFailure.unavailable =>
      'Não foi possível conectar à API. Tente novamente.',
    ApiFailure.invalidResponse => 'A API retornou uma resposta inválida.',
  };
}

abstract interface class CotaFlowApi {
  Future<Session> login(String username, String password);
  Future<ProposalPage> list(
    Session session, {
    required int page,
    ProposalStatus? status,
  });
  Future<Proposal> detail(Session session, String id);
  Future<Proposal> execute(
    Session session,
    ProposalAction action,
    String idempotencyKey, {
    String? id,
    Map<String, String>? body,
  });
  Future<List<ProposalAuditEvent>> audit(Session session, String id);
}
