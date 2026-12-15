/** Wire types (camelCase JSON, snake_case enums, money as strings). */
export type Edition = "trial" | "personal" | "business" | "pro";
export type OrgType = "company" | "firm" | "professional" | "individual";
export type VatType = "general_401" | "mixed_403" | "small" | "exempt";
export type ChartTemplate = "company" | "freelancer";

export interface SetupStatus {
  needsAdmin: boolean;
  hasCompany: boolean;
  edition: Edition;
}

export interface UserSummary {
  id: string;
  username: string;
  displayName: string;
}

export interface SignedIn {
  status: "ok";
  accessToken: string;
  accessExpiresAt: string;
  refreshToken: string;
  refreshExpiresAt: string;
  mustChangePassword: boolean;
  user: UserSummary;
}

export interface TotpRequired {
  status: "totp_required";
  challengeToken: string;
  challengeExpiresAt: string;
}

export interface Company {
  id: string;
  name: string;
  shortName: string;
  taxId: string | null;
  taxRegNo: string | null;
  orgType: OrgType;
  vatType: VatType;
  ownerName: string | null;
  phone: string | null;
  address: string | null;
  fiscalStartMonth: number;
  startPeriod: string;
  edition: Edition;
  sandboxOf: string | null;
  enforceSeparationOfDuties: boolean;
  version: number;
}

export interface Account {
  id: string;
  code: string;
  name: string;
  category: string;
  parentId: string | null;
  isPostable: boolean;
  normalSide: "debit" | "credit";
  isActive: boolean;
}

export type PermissionAction = "view" | "create" | "update" | "delete" | "approve" | "post" | "export";

export interface Permission {
  module: string;
  action: PermissionAction;
}

export interface Role {
  id: string;
  name: string;
  isBuiltin: boolean;
  description: string;
  permissions?: Permission[];
  version?: number;
}

export interface CompanyRole {
  companyId: string;
  roleId: string;
  approveLimit: string | null;
  canViewSensitive: boolean;
  version: number;
}

export interface User {
  id: string;
  username: string;
  displayName: string;
  email: string | null;
  mustChangePassword: boolean;
  companies: CompanyRole[];
  version: number;
  status?: "active" | "disabled";
  totpEnabled?: boolean;
  expiresAt?: string | null;
}

export type EntryType = "receipt" | "payment" | "transfer" | "opening" | "closing";
export type EntryStatus = "draft" | "pending" | "posted" | "void";

export interface JournalLineDto {
  lineNo: number;
  accountId: string;
  accountCode: string;
  accountName: string;
  debit: string;
  credit: string;
  memo: string | null;
  deptId: string | null;
  partnerId: string | null;
}

export interface JournalEntry {
  id: string;
  entryNo: string | null;
  entryDate: string;
  entryType: EntryType;
  memo: string;
  status: EntryStatus;
  totalDebit: string;
  totalCredit: string;
  isBalanced: boolean;
  createdBy: string | null;
  submittedBy: string | null;
  approvedBy: string | null;
  postedBy: string | null;
  voidReason: string | null;
  version: number;
  lines: JournalLineDto[] | null;
}

export interface JournalTemplate {
  id: string;
  name: string;
  entryType: EntryType;
  memo: string;
  version: number;
  lines: { lineNo: number; accountId: string; accountCode: string; accountName: string; debit: string; credit: string; memo: string | null }[];
}

export interface TaxParamPackage {
  packageId: string;
  issuedAt: string;
  description: string;
}

export type QuickEntryKind = "income" | "expense" | "transfer";
export type PaymentMethod = "cash" | "bank" | "credit_card";

export interface MappedAccount {
  accountId: string | null;
  accountName: string;
  accountCode: string | null;
}

export interface QuickEntrySetup {
  categories: { code: string; kind: QuickEntryKind; label: string; account: MappedAccount }[];
  paymentMethods: { method: PaymentMethod; label: string; paying: MappedAccount; receiving: MappedAccount }[];
}

export interface Attachment {
  id: string;
  fileName: string;
  mime: string;
  size: number;
  uploadedAt: string;
}

export interface QuickEntry {
  id: string;
  docNo: string;
  date: string;
  kind: QuickEntryKind;
  categoryCode: string | null;
  categoryLabel: string | null;
  paymentMethod: PaymentMethod;
  toPaymentMethod: PaymentMethod | null;
  amount: string;
  counterpartyName: string | null;
  note: string | null;
  invoiceNo: string | null;
  status: EntryStatus;
  entryId: string | null;
  entryNo: string | null;
  bankAccountId: string | null;
  version: number;
  lines: { side: "debit" | "credit"; accountId: string; accountCode: string; accountName: string; amount: string }[];
  attachments: Attachment[];
}

export type PartnerKind = "customer" | "vendor" | "both";

export interface Partner {
  id: string;
  kind: PartnerKind;
  name: string;
  taxId: string | null;
  contact: string | null;
  phone: string | null;
  email: string | null;
  address: string | null;
  paymentTermsDays: number;
  isActive: boolean;
  version: number;
}

export interface OpenItem {
  lineId: string;
  entryId: string;
  entryNo: string | null;
  entryDate: string;
  dueDate: string;
  memo: string;
  partnerId: string;
  partnerName: string;
  accountId: string;
  accountCode: string;
  accountName: string;
  original: string;
  settled: string;
  open: string;
}

export interface Allocation {
  lineNo: number;
  lineId: string;
  entryNo: string | null;
  entryDate: string;
  memo: string;
  accountCode: string;
  accountName: string;
  original: string;
  amount: string;
}

export interface DocumentLock {
  userId: string;
  displayName: string;
  expiresAt: string;
}

export interface Receipt {
  id: string;
  docNo: string;
  date: string;
  partnerId: string;
  partnerName: string;
  paymentMethod: PaymentMethod;
  note: string | null;
  status: EntryStatus;
  total: string;
  entryId: string | null;
  entryNo: string | null;
  bankAccountId: string | null;
  createdBy: string | null;
  approvedBy: string | null;
  voidReason: string | null;
  version: number;
  lock: DocumentLock | null;
  allocations: Allocation[];
}

export interface AgingRow {
  partnerId: string;
  partnerName: string;
  paymentTermsDays: number;
  current: string;
  days1To30: string;
  days31To60: string;
  days61To90: string;
  over90: string;
  total: string;
}

export interface Aging {
  asOf: string;
  rows: AgingRow[];
  totals: AgingRow;
}

export interface BankAccount {
  id: string;
  name: string;
  bankCode: string;
  accountNoMasked: string;
  accountNo: string | null;
  accountId: string;
  accountCode: string;
  accountName: string;
  isActive: boolean;
  unmatchedLines: number;
  version: number;
}

export interface StatementLine {
  id: string;
  date: string;
  description: string;
  amount: string;
  balance: string | null;
  matchedDocumentId: string | null;
  matchedDocNo: string | null;
  matchedDocType: "quick_entry" | "receipt" | null;
  importBatchId: string;
}

export interface ImportResult {
  batchId: string;
  imported: number;
  duplicates: number;
  matched: number;
  problems: string[];
}

/** 由對帳單建立: what the statement line fills in on the card or receipt. */
export interface FromStatement {
  bankAccountId: string;
  statementLineId: string;
  date: string;
  amount: string;
  description: string;
}

export type IncomeType = "salary_non_fixed" | "professional" | "royalty" | "rent" | "interest" | "prize" | "other";

export interface WithholdingCalculation {
  incomeType: IncomeType;
  formatCode: string;
  gross: string;
  tax: string;
  nhi: string;
  net: string;
  taxNote: string;
  nhiNote: string;
  expenseAccountName: string;
}

export interface Withholding {
  id: string;
  documentId: string;
  docNo: string;
  incomeType: IncomeType;
  formatCode: string;
  incomeLabel: string;
  payeeName: string;
  payeeIdMasked: string;
  payeeAddress: string;
  payDate: string;
  periodFrom: string;
  periodTo: string;
  gross: string;
  tax: string;
  nhi: string;
  net: string;
  nhiExempt: boolean;
  detailCode: string | null;
  paymentMethod: PaymentMethod;
  bankAccountId: string | null;
  note: string | null;
  status: EntryStatus;
  entryId: string | null;
  entryNo: string | null;
  version: number;
}

export interface CodeName {
  code: string;
  name: string;
}

export interface WithholdingCodes {
  taxOffices: CodeName[];
  professionalKinds: CodeName[];
  royaltyKinds: CodeName[];
  otherIncomeKinds: CodeName[];
}

export type SlipIssueMethod = "not_required" | "electronic" | "paper";

export interface MediaProblem {
  field: string;
  message: string;
  docNo: string | null;
}

export interface WithholdingSummary {
  year: number;
  rows: { payeeIdMasked: string; payeeName: string; incomeType: IncomeType; formatCode: string; payments: number; gross: string; tax: string; nhi: string; net: string }[];
  gross: string;
  tax: string;
  nhi: string;
}

// ---------- 月結關帳 (B7) ----------

export type PeriodStatus = "open" | "closed";

export interface AccountingPeriod {
  /** YYYY-MM */
  period: string;
  status: PeriodStatus;
  isFiscalYearEnd: boolean;
  closedAt: string | null;
  closedByName: string | null;
  reopenedAt: string | null;
  reopenedByName: string | null;
  reopenReason: string | null;
  closingEntryId: string | null;
  closingEntryNo: string | null;
  unpostedEntries: number;
  unpostedDocuments: number;
}

export interface PeriodList {
  startPeriod: string;
  fiscalStartMonth: number;
  /** Newest month first. */
  periods: AccountingPeriod[];
}

/** period.closing／closed／reopened. */
export interface PeriodEvent {
  period: string;
  userId: string;
  displayName: string;
}

export type PeriodEventKind = "closing" | "closed" | "reopened";

// ---------- 報表 (B8) ----------

export type ReportName =
  | "trial-balance"
  | "balance-sheet"
  | "income-statement"
  | "general-ledger"
  | "subsidiary-ledger"
  | "ar-aging";

export type CompareMode = "none" | "previous_period" | "previous_year";

export interface ReportColumn {
  key: string;
  header: string;
  kind: "text" | "amount" | "percent";
}

export interface ReportCell {
  text?: string | null;
  /** Decimal string, 2 places. */
  amount?: string | null;
}

export interface ReportRow {
  cells: ReportCell[];
  style: "normal" | "section" | "subtotal" | "total";
  level: number;
  accountId?: string | null;
  entryId?: string | null;
  partnerId?: string | null;
  drillFrom?: string | null;
  drillTo?: string | null;
}

export interface ReportDocument {
  name: string;
  title: string;
  companyName: string;
  periodText: string;
  from: string;
  to: string;
  columns: ReportColumn[];
  rows: ReportRow[];
  balanced?: boolean | null;
  landscape: boolean;
}

/** What the 報表中心 asks for; kept by the shell so drilling into a 傳票 and back keeps it. */
export interface ReportQuery {
  name: ReportName;
  from: string;
  to: string;
  compare: CompareMode;
  includeZero: boolean;
  accountId: string | null;
  partnerId: string | null;
}

// ---------- 首頁儀表板 (B9) ----------

export interface MonthFigures {
  month: string;
  income: string;
  expense: string;
  net: string;
}

export type TodoKind = "to_approve" | "to_post" | "drafts" | "receivables_overdue" | "statement_lines_unmatched" | "periods_open";

export interface Todo {
  kind: TodoKind;
  count: number;
  amount?: string | null;
  period?: string | null;
}

export interface Dashboard {
  month: string;
  asOf: string;
  current: MonthFigures;
  receivables: { total: string; overdue: string; overdueCustomers: number };
  vat: { periodFrom: string; periodTo: string; output: string; input: string; payable: string } | null;
  trend: MonthFigures[];
  todos: Todo[];
}

// ---------- 授權 (T2/T3) ----------


export interface LicenseStatus {
  edition: Edition;
  licensed: boolean;
  problem: string | null;
  licenseId: string | null;
  licensedEdition: Edition | null;
  licensee: string | null;
  taxId: string | null;
  seats: number | null;
  books: number | null;
  issuedAt: string | null;
  expiresAt: string | null;
  updatesUntil: string | null;
}

/** A9 備份 (GET /companies/{cid}/backups). */
export type BackupKind = "manual" | "scheduled" | "pre_restore" | "imported";

export interface Backup {
  id: string;
  createdAt: string;
  kind: BackupKind;
  fileName: string;
  sizeBytes: number;
  appVersion: string;
}

export interface BackupSettings {
  passwordSet: boolean;
  scheduleEnabled: boolean;
  lastBackupAt: string | null;
  folder: string;
}

/** GET /audit-log (newest first, page with beforeId = nextBeforeId). */
export interface AuditEntry {
  id: number;
  at: string;
  companyId: string | null;
  userId: string | null;
  username: string | null;
  device: string;
  action: string;
  entity: string;
  entityId: string | null;
  before: unknown;
  after: unknown;
}

export interface AuditPage {
  items: AuditEntry[];
  nextBeforeId: number | null;
}

export interface AuditVerifyResult {
  valid: boolean;
  checked: number;
  brokenAtId: number | null;
  message: string;
}
