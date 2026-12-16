export const roles = ['Operator', 'Reviewer', 'Auditor'] as const
export type Role = (typeof roles)[number]

export interface Session {
  readonly subject: string
  readonly role: Role
  readonly expiresAt: number
}

export interface Credentials {
  username: string
  password: string
}

export const permissionsByRole: Record<Role, readonly string[]> = {
  Operator: ['Consultar propostas', 'Criar e enviar propostas para análise'],
  Reviewer: ['Consultar propostas', 'Aprovar e rejeitar propostas'],
  Auditor: ['Consultar propostas', 'Consultar a trilha de auditoria'],
}
