export type Permission = number;

/** المبالغ تُخزَّن بالوحدة الصغرى (قرش/فلس) وتُعرض بالوحدة الكبرى. */
export const money = (minor: number): string => (minor / 100).toLocaleString('ar-EG', { maximumFractionDigits: 2 });
export const toMinor = (value: string): number => Math.round(Number(value) * 100);

export const P = {
  ViewAccounting: 1,
  PostDocuments: 2,
  CancelDocuments: 4,
  ManageMasterData: 8,
  ManageUsers: 16,
  ViewAuditLog: 32,
  ApproveDocuments: 64,
} as const;

export type Me = {
  displayName: string; permissions: Permission; userId: string; companyId: string;
  mustChangePassword?: boolean;
};
export type SetupState = { isComplete: boolean; companyName: string | null };
export type RoleSummary = { id: string; name: string; permissions: Permission; isSystem: boolean };
export type UserSummary = {
  id: string; userName: string; displayName: string; roleName: string;
  permissions: Permission; isActive: boolean; isLocked: boolean; lastSignInUtc: string | null;
};
export type AuditEntry = {
  id: string; occurredAtUtc: string; userName: string; action: number;
  entityType: string; entityId: string | null; details: string;
};
export type CertificateLine = {
  id: string; sortOrder: number; description: string; unit: string;
  quantity: number; unitPrice: number; amount: number;
};

export type Certificate = {
  id: string; kind: number; payeeName: string;
  projectId: string; projectCode: string; projectName: string;
  year: number; number: number; periodFrom: string; periodTo: string; status: number;
  grossValue: number; retentionValue: number; advanceValue: number; netValue: number;
  lineCount: number; documentId: string | null;
};

export type CertificateDetail = Certificate & {
  retentionBasisPoints: number; advanceBasisPoints: number; notes: string | null;
  lines: CertificateLine[];
};

export type CertificateLineInput = { description: string; unit: string; quantity: number; unitPrice: number };

export const CERTIFICATE_STATUS = ['مسودة', 'معتمد', 'مُرحَّل', 'ملغى'];

export const CERTIFICATE_KINDS = ['مستخلص عميل', 'مستخلص مقاول فرعي', 'مستخلص عمالة'];

export function certificateKindName(kind: number): string {
  return CERTIFICATE_KINDS[kind] ?? String(kind);
}

export function certificateStatusName(status: number): string {
  return CERTIFICATE_STATUS[status] ?? String(status);
}

export type MovementType = 0 | 1 | 2 | 3;

export const MOVEMENT_NAMES = [
  'دفعة مقدمة من العميل',
  'دفعة مقدمة لمقاول',
  'محتجز محصّل من العميل',
  'محتجز مردود لمقاول',
];

export type FinanceMovement = {
  id: string; projectId: string; projectCode: string; projectName: string;
  type: MovementType; partyName: string; movementDate: string; amount: number;
  notes: string | null; documentId: string;
};

export type MovementBalance = {
  projectId: string; projectCode: string; partyName: string; type: MovementType;
  total: number; count: number;
};

export type FiscalPeriod = { year: number; month: number; isClosed: boolean };
export type OpeningBalance = { accountId: string; code: string; name: string; balance: number };

export type TrialBalanceRow = { accountId: string; code: string; name: string; debit: number; credit: number; balance: number };
export type LedgerRow = { entryDate: string; docType: string; docNumber: number; description: string; debit: number; credit: number; runningBalance: number };
export type AccountBalanceRow = { accountId: string; code: string; name: string; balance: number };
export type ProjectMovementRow = { group: string; debit: number; credit: number; balance: number };
export type AgeingRow = { partyName: string; kind: string; current: number; days30: number; days60: number; days90: number; older: number };

export type Cheque = {
  id: string; kind: number; status: number; partyName: string; chequeNumber: string; bankName: string;
  dueDate: string; amount: number; projectId: string | null; projectCode: string | null;
  registerDocumentId: string; settleDocumentId: string | null;
};

export type ChequeTotal = { kind: number; status: number; total: number; count: number };

export const CHEQUE_KINDS = ['شيك وارد', 'شيك صادر'];
export const CHEQUE_STATUS = ['في المحفظة', 'محصَّل/مدفوع', 'مرتجع', 'ملغى'];

export type Employee = { id: string; code: string; name: string; job: string; monthlySalary: number; isActive: boolean };

export type PayrollRun = {
  id: string; year: number; month: number; status: number; grossTotal: number;
  deductionsTotal: number; netTotal: number; lineCount: number; documentId: string | null;
};

export const PAYROLL_STATUS = ['مسودة', 'مُرحَّل'];

export type Equipment = { id: string; code: string; name: string; isRented: boolean; hourlyRate: number; isActive: boolean };

export type EquipmentUsage = {
  id: string; equipmentId: string; equipmentName: string; projectId: string; projectCode: string;
  usageDate: string; hours: number; hourlyRate: number; amount: number; documentId: string;
};

export type EquipmentTotal = { projectId: string; projectCode: string; total: number; hours: number };

export type Expense = {
  id: string; projectId: string | null; projectCode: string | null; category: number;
  expenseDate: string; description: string; amount: number; method: number;
  reference: string | null; documentId: string;
};

export type ExpenseTotal = { category: number; total: number; count: number };

export const EXPENSE_CATEGORIES = ['مواد', 'أجور عمالة', 'معدات', 'إداري', 'أخرى'];

export type Payment = {
  id: string; partyName: string; projectId: string | null; projectCode: string | null;
  paymentDate: string; amount: number; method: number; reference: string | null; documentId: string;
};

export type PayeeBalance = {
  partyName: string; purchases: number; certificatesNet: number; paid: number;
  outstanding: number; retentionHeld: number;
};

export type StoreItem = {
  id: string; code: string; name: string; unit: string; quantityOnHand: number; averageCost: number; isActive: boolean;
};

export type StoreDocument = {
  id: string; kind: number; projectId: string | null; projectCode: string | null;
  documentDate: string; status: number; total: number; lineCount: number; documentId: string | null;
};

export const STORE_KINDS = ['توريد', 'صرف على مشروع'];
export const STORE_STATUS = ['مسودة', 'مُرحَّلة'];

export type Supplier = { id: string; code: string; name: string; phone: string | null; taxNumber: string | null; isActive: boolean };

export type PurchaseInvoice = {
  id: string; projectId: string; projectCode: string; supplierName: string; invoiceDate: string;
  status: number; total: number; lineCount: number; documentId: string | null;
};

export const PURCHASE_STATUS = ['مسودة', 'مُرحَّلة', 'ملغاة', 'معتمدة'];

export type ProjectProfit = {
  projectId: string; projectCode: string; projectName: string; status: number;
  contractValue: number; certifiedRevenue: number; subcontractorCost: number; labourCost: number;
  totalCost: number; grossMargin: number; certifiedCount: number;
  materialsCost: number; equipmentCost: number; otherCost: number;
  retentionHeldByClient: number; advancesReceivedFromClient: number; advancesPaidToPayees: number;
};

export type Project = {
  id: string; code: string; name: string; clientName: string; contractNumber: string;
  contractValue: number; status: number; startDate: string | null; plannedEndDate: string | null;
  documentCount: number;
};

export type Account = { id: string; code: string; name: string; isPostable: boolean };

export type SaveAccount = { code: string; name: string; isPostable: boolean };

export type ApprovalPolicy = {
  purchasesRequireApproval: boolean; purchaseThreshold: number;
  certificatesRequireApproval: boolean; certificateThreshold: number;
  preventSelfApproval: boolean;
};

export type AttachmentView = {
  id: string; entityType: string; entityId: string; fileName: string;
  contentType: string; byteSize: number; notes: string | null; uploadedAtUtc: string;
};

export type PaymentAllocationView = {
  id: string; paymentId: string; documentId: string; kind: number;
  reference: string; amount: number; documentTotal: number; documentAllocatedTotal: number;
};

export type OpenDocument = {
  documentId: string; kind: number; reference: string; date: string;
  total: number; allocated: number; remaining: number;
};

export type PaymentAllocationInput = { documentId: string; kind: number; amount: number };

export type VatReportLine = { accountCode: string; accountName: string; debit: number; credit: number; net: number };

export type VatReport = {
  from: string | null; to: string | null; outputVat: number; inputVat: number; netDue: number;
  lines: VatReportLine[];
};

export type Party = {
  id: string; kind: number; code: string; name: string;
  phone: string | null; taxNumber: string | null; address: string | null; isActive: boolean;
};

export type PartyStatementLine = {
  date: string; document: string; reference: string; debit: number; credit: number; balance: number;
};

export type PartyAccountBalance = {
  code: string; name: string; debit: number; credit: number; balance: number;
};

export type PartyStatement = {
  partyId: string; kind: number; code: string; name: string;
  closingBalance: number; lines: PartyStatementLine[]; note: string;
  accounts: PartyAccountBalance[]; netPosition: number;
};

export type PostPartyOpening = {
  partyId: string; amount: number; date: string; counterAccountId: string; notes?: string | null;
};

export type PartyOpeningLine = { accountCode: string; accountName: string; debit: number; credit: number };

export type PartyOpeningPreview = {
  partyId: string; partyCode: string; partyName: string; kind: number; date: string; amount: number;
  lines: PartyOpeningLine[]; totalDebit: number; totalCredit: number; summary: string;
};

export type ImportResult = { rowsRead: number; created: number; errors: string[] };

export type SaveParty = {
  kind: number; code: string; name: string;
  phone: string | null; taxNumber: string | null; address: string | null;
};

export const PARTY_KINDS = ['عميل', 'مقاول باطن'];

export type BackupFile = { fileName: string; fullPath: string; sizeBytes: number; createdAtUtc: string };

export type BackupVerification = {
  ok: boolean; message: string; documents: number; journalEntries: number; sizeBytes: number; fullPath: string;
};

const STATUS_NAMES = ['مخطط', 'جاري', 'متوقف', 'مغلق'];

export function statusName(status: number): string {
  return STATUS_NAMES[status] ?? String(status);
}

/** معرّف عملية جديد (UUID v4) لكل إجراء يغيّر البيانات. */
function newOperationId(): string {
  const source = globalThis.crypto as Crypto | undefined;
  if (source && typeof source.randomUUID === 'function') return source.randomUUID();

  const bytes = new Uint8Array(16);
  if (source && typeof source.getRandomValues === 'function') source.getRandomValues(bytes);
  else for (let i = 0; i < 16; i++) bytes[i] = Math.floor(Math.random() * 256);

  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

function withOperationId(path: string, operationId: string): string {
  return `${path}${path.includes('?') ? '&' : '?'}operationId=${encodeURIComponent(operationId)}`;
}

/** إعادة المحاولة التلقائية: نفس المعرّف، فلا تتكرر الدفعة أو المصروف على الخادم. */
const RETRY_DELAYS_MS = [250, 750];

async function send<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, {
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json' },
    ...init,
  });

  const text = await response.text();
  const body = text ? JSON.parse(text) : null;

  if (response.status === 401) {
    throw new ApiError('NotAuthenticated', body?.message ?? 'يجب تسجيل الدخول أولًا.', 401);
  }

  if (!response.ok) {
    throw new ApiError(body?.error ?? 'Error', body?.message ?? 'تعذّر تنفيذ الطلب.', response.status);
  }

  return body as T;
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const method = (init?.method ?? 'GET').toUpperCase();
  const mutating = method !== 'GET' && method !== 'HEAD';

  // معرّف واحد للعملية يُثبَّت قبل أول محاولة ويُستخدم في كل إعادة محاولة،
  // فالخادم يتعرّف على الطلب المكرر ولا ينشئ مستندًا ثانيًا.
  const operationId = mutating ? newOperationId() : null;
  const target = operationId ? withOperationId(path, operationId) : path;

  for (let attempt = 0; ; attempt += 1) {
    try {
      return await send<T>(target, init);
    } catch (error) {
      const retryable = error instanceof ApiError ? error.status >= 500 : error instanceof TypeError;
      if (!operationId || !retryable || attempt >= RETRY_DELAYS_MS.length) throw error;
      await new Promise((resolve) => setTimeout(resolve, RETRY_DELAYS_MS[attempt]));
    }
  }
}

export class ApiError extends Error {
  constructor(public code: string, message: string, public status: number) {
    super(message);
  }
}

export const api = {
  setupState: () => request<SetupState>('/api/setup/state'),
  setup: (body: unknown) => request<{ companyId: string }>('/api/setup', { method: 'POST', body: JSON.stringify(body) }),
  me: () => request<Me>('/api/auth/me'),
  login: (userName: string, password: string) =>
    request<{ displayName: string; permissions: Permission }>('/api/auth/login', {
      method: 'POST', body: JSON.stringify({ userName, password }),
    }),
  logout: () => request<{ signedOut: boolean }>('/api/auth/logout', { method: 'POST' }),
  changePassword: (currentPassword: string, newPassword: string) =>
    request<{ changed: boolean }>('/api/auth/change-password', {
      method: 'POST', body: JSON.stringify({ currentPassword, newPassword }),
    }),

  users: () => request<UserSummary[]>('/api/users'),
  roles: () => request<RoleSummary[]>('/api/roles'),
  createUser: (body: { userName: string; displayName: string; password: string; roleId: string }) =>
    request<UserSummary>('/api/users', { method: 'POST', body: JSON.stringify(body) }),
  setActive: (id: string, isActive: boolean) =>
    request<{ updated: boolean }>(`/api/users/${id}/active?isActive=${isActive}`, { method: 'POST' }),
  setRole: (id: string, roleId: string) =>
    request<{ updated: boolean }>(`/api/users/${id}/role?roleId=${roleId}`, { method: 'POST' }),
  resetPassword: (id: string, newPassword: string) =>
    request<{ updated: boolean }>(`/api/users/${id}/password`, {
      method: 'POST', body: JSON.stringify({ userId: id, newPassword }),
    }),

  createRole: (body: { name: string; permissions: Permission }) =>
    request<RoleSummary>('/api/roles', { method: 'POST', body: JSON.stringify(body) }),
  updateRole: (id: string, permissions: Permission) =>
    request<{ updated: boolean }>(`/api/roles/${id}?permissions=${permissions}`, { method: 'PUT' }),
  deleteRole: (id: string) => request<{ deleted: boolean }>(`/api/roles/${id}`, { method: 'DELETE' }),

  audit: (userName?: string) =>
    request<AuditEntry[]>(`/api/audit${userName ? `?userName=${encodeURIComponent(userName)}` : ''}`),

  certificates: (projectId?: string, kind?: number) => {
    const query = new URLSearchParams();
    if (projectId) query.set('projectId', projectId);
    if (kind !== undefined) query.set('kind', String(kind));
    const suffix = query.toString();
    return request<Certificate[]>(`/api/certificates${suffix ? `?${suffix}` : ''}`);
  },
  certificate: (id: string) => request<CertificateDetail>(`/api/certificates/${id}`),
  createCertificate: (body: unknown) =>
    request<CertificateDetail>('/api/certificates', { method: 'POST', body: JSON.stringify(body) }),
  cancelCertificate: (id: string, body: { reversalDate: string; reason: string }) =>
    request<CertificateDetail>(`/api/certificates/${id}/cancel`, { method: 'POST', body: JSON.stringify(body) }),
  cancelPurchase: (id: string, body: { reversalDate: string; reason: string }) =>
    request<unknown>(`/api/purchases/${id}/cancel`, { method: 'POST', body: JSON.stringify(body) }),
  approveCertificate: (id: string) =>
    request<CertificateDetail>(`/api/certificates/${id}/approve`, { method: 'POST' }),
  postCertificate: (id: string) =>
    request<CertificateDetail>(`/api/certificates/${id}/post`, { method: 'POST' }),

  movements: () => request<FinanceMovement[]>('/api/movements'),
  movementBalances: () => request<MovementBalance[]>('/api/movements/balances'),
  createMovement: (body: unknown) =>
    request<FinanceMovement>('/api/movements', { method: 'POST', body: JSON.stringify(body) }),

  approvalPolicy: () => request<ApprovalPolicy>('/api/approvals/policy'),
  saveApprovalPolicy: (body: ApprovalPolicy) =>
    request<ApprovalPolicy>('/api/approvals/policy', { method: 'PUT', body: JSON.stringify(body) }),
  approvePurchase: (id: string) => request<unknown>(`/api/purchases/${id}/approve`, { method: 'POST' }),
  rejectPurchase: (id: string, reason: string) =>
    request<unknown>(`/api/purchases/${id}/reject`, { method: 'POST', body: JSON.stringify({ reason }) }),

  attachments: (entityType: string, entityId: string) =>
    request<{ folder: string; files: AttachmentView[] }>(
      `/api/attachments?entityType=${entityType}&entityId=${entityId}`),
  uploadAttachment: async (entityType: string, entityId: string, file: File) => {
    const form = new FormData();
    form.append('entityType', entityType);
    form.append('entityId', entityId);
    form.append('file', file);
    // معرّف ثابت للرفعة: إعادة المحاولة لا تُنشئ مرفقًا ثانيًا.
    form.append('operationId', newOperationId());
    const response = await fetch('/api/attachments', { method: 'POST', body: form, credentials: 'same-origin' });
    const text = await response.text();
    const body = text ? JSON.parse(text) : null;
    if (!response.ok) throw new ApiError(body?.error ?? 'Error', body?.message ?? 'تعذّر رفع الملف.', response.status);
    return body as AttachmentView;
  },
  deleteAttachment: (id: string) =>
    request<{ deleted: boolean }>(`/api/attachments/${id}`, { method: 'DELETE' }),

  accounts: () => request<Account[]>('/api/accounts'),
  createAccount: (body: SaveAccount) => request<Account>('/api/accounts', { method: 'POST', body: JSON.stringify(body) }),
  updateAccount: (id: string, body: SaveAccount) =>
    request<Account>(`/api/accounts/${id}`, { method: 'PUT', body: JSON.stringify(body) }),

  parties: (kind?: number) => request<Party[]>(`/api/parties${kind === undefined ? '' : `?kind=${kind}`}`),
  previewPartyOpening: (body: PostPartyOpening) =>
    request<PartyOpeningPreview>('/api/parties/openings/preview', { method: 'POST', body: JSON.stringify(body) }),
  postPartyOpening: (body: PostPartyOpening) =>
    request<PartyOpeningPreview>('/api/parties/openings', { method: 'POST', body: JSON.stringify(body) }),

  partyStatement: (id: string) => request<PartyStatement>(`/api/parties/${id}/statement`),
  importParties: async (file: File) => {
    const form = new FormData();
    form.append('file', file);
    const response = await fetch('/api/parties/import', { method: 'POST', body: form, credentials: 'same-origin' });
    const text = await response.text();
    const body = text ? JSON.parse(text) : null;
    if (!response.ok) {
      const details = body?.result?.errors?.join(' | ') ?? body?.message ?? 'تعذّر الاستيراد.';
      throw new ApiError(body?.error ?? 'Error', details, response.status);
    }
    return body as ImportResult;
  },
  createParty: (body: SaveParty) => request<Party>('/api/parties', { method: 'POST', body: JSON.stringify(body) }),
  updateParty: (id: string, body: SaveParty) =>
    request<Party>(`/api/parties/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  setPartyActive: (id: string, active: boolean) =>
    request<Party>(`/api/parties/${id}/active`, { method: 'POST', body: JSON.stringify({ active }) }),

  backups: () => request<{ folder: string; files: BackupFile[] }>('/api/backup'),
  createBackup: () => request<BackupFile>('/api/backup', { method: 'POST' }),
  verifyBackup: (fileName: string) =>
    request<BackupVerification>('/api/backup/verify', { method: 'POST', body: JSON.stringify({ fileName }) }),
  restoreBackup: (fileName: string) =>
    request<BackupVerification>('/api/backup/restore', { method: 'POST', body: JSON.stringify({ fileName }) }),

  closingPeriods: (year: number) => request<FiscalPeriod[]>(`/api/closing/periods?year=${year}`),
  closeMonth: (year: number, month: number) =>
    request<{ closed: boolean }>(`/api/closing/months/${year}/${month}/close`, { method: 'POST' }),
  reopenMonth: (year: number, month: number) =>
    request<{ reopened: boolean }>(`/api/closing/months/${year}/${month}/reopen`, { method: 'POST' }),
  closeYear: (year: number) => request<FiscalPeriod[]>(`/api/closing/years/${year}/close`, { method: 'POST' }),
  openingBalances: (year: number) => request<OpeningBalance[]>(`/api/closing/opening-balances?year=${year}`),

  vat: (from?: string, to?: string) =>
    request<VatReport>(`/api/reports/vat${from || to ? `?from=${from ?? ''}&to=${to ?? ''}` : ''}`),
  trialBalance: () => request<TrialBalanceRow[]>('/api/reports/trial-balance'),
  ledger: (accountId: string) => request<LedgerRow[]>(`/api/reports/ledger/${accountId}`),
  cashBank: () => request<AccountBalanceRow[]>('/api/reports/cash-bank'),
  projectMovement: (projectId: string) => request<ProjectMovementRow[]>(`/api/reports/project-movement/${projectId}`),
  ageing: () => request<AgeingRow[]>('/api/reports/ageing'),

  cheques: () => request<Cheque[]>('/api/cheques'),
  chequeTotals: () => request<ChequeTotal[]>('/api/cheques/totals'),
  registerCheque: (body: unknown) => request<Cheque>('/api/cheques', { method: 'POST', body: JSON.stringify(body) }),
  collectCheque: (id: string) => request<Cheque>(`/api/cheques/${id}/collect`, { method: 'POST' }),
  bounceCheque: (id: string) => request<Cheque>(`/api/cheques/${id}/bounce`, { method: 'POST' }),
  cancelCheque: (id: string) => request<Cheque>(`/api/cheques/${id}/cancel`, { method: 'POST' }),

  employees: () => request<Employee[]>('/api/employees'),
  createEmployee: (body: unknown) => request<Employee>('/api/employees', { method: 'POST', body: JSON.stringify(body) }),
  payrollRuns: () => request<PayrollRun[]>('/api/payroll'),
  createPayroll: (body: unknown) => request<PayrollRun>('/api/payroll', { method: 'POST', body: JSON.stringify(body) }),
  postPayroll: (id: string) => request<PayrollRun>(`/api/payroll/${id}/post`, { method: 'POST' }),

  equipment: () => request<Equipment[]>('/api/equipment'),
  createEquipment: (body: unknown) => request<Equipment>('/api/equipment', { method: 'POST', body: JSON.stringify(body) }),
  equipmentUsage: () => request<EquipmentUsage[]>('/api/equipment/usage'),
  equipmentTotals: () => request<EquipmentTotal[]>('/api/equipment/totals'),
  recordEquipmentUsage: (body: unknown) =>
    request<EquipmentUsage>('/api/equipment/usage', { method: 'POST', body: JSON.stringify(body) }),

  expenses: () => request<Expense[]>('/api/expenses'),
  expenseTotals: () => request<ExpenseTotal[]>('/api/expenses/totals'),
  createExpense: (body: unknown) => request<Expense>('/api/expenses', { method: 'POST', body: JSON.stringify(body) }),

  payments: () => request<Payment[]>('/api/payments'),
  allocations: (paymentId: string) => request<PaymentAllocationView[]>(`/api/payments/${paymentId}/allocations`),
  updateAllocation: (id: string, amount: number) =>
    request<PaymentAllocationView>(`/api/payments/allocations/${id}`, { method: 'PUT', body: JSON.stringify({ amount }) }),
  releaseAllocation: (id: string) =>
    request<{ released: boolean }>(`/api/payments/allocations/${id}`, { method: 'DELETE' }),
  openDocuments: (partyName: string) =>
    request<OpenDocument[]>(`/api/payments/open-documents?partyName=${encodeURIComponent(partyName)}`),
  paymentBalances: () => request<PayeeBalance[]>('/api/payments/balances'),
  createPayment: (body: unknown) => request<Payment>('/api/payments', { method: 'POST', body: JSON.stringify(body) }),

  storeItems: () => request<StoreItem[]>('/api/store/items'),
  createStoreItem: (body: unknown) => request<StoreItem>('/api/store/items', { method: 'POST', body: JSON.stringify(body) }),
  storeDocuments: () => request<StoreDocument[]>('/api/store/documents'),
  createStoreDocument: (body: unknown) => request<StoreDocument>('/api/store/documents', { method: 'POST', body: JSON.stringify(body) }),
  postStoreDocument: (id: string) => request<StoreDocument>(`/api/store/documents/${id}/post`, { method: 'POST' }),

  suppliers: () => request<Supplier[]>('/api/suppliers'),
  createSupplier: (body: unknown) => request<Supplier>('/api/suppliers', { method: 'POST', body: JSON.stringify(body) }),
  purchases: () => request<PurchaseInvoice[]>('/api/purchases'),
  createPurchase: (body: unknown) => request<PurchaseInvoice>('/api/purchases', { method: 'POST', body: JSON.stringify(body) }),
  postPurchase: (id: string) => request<PurchaseInvoice>(`/api/purchases/${id}/post`, { method: 'POST' }),

  projectReport: () => request<ProjectProfit[]>('/api/reports/projects'),

  projects: () => request<Project[]>('/api/projects'),
  createProject: (body: unknown) => request<Project>('/api/projects', { method: 'POST', body: JSON.stringify(body) }),
  setProjectStatus: (id: string, status: number) =>
    request<{ updated: boolean }>(`/api/projects/${id}/status?status=${status}`, { method: 'POST' }),
};
