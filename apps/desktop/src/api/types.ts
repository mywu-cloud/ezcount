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

export interface Role {
  id: string;
  name: string;
  isBuiltin: boolean;
  description: string;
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
  version: number;
  lines: { side: "debit" | "credit"; accountId: string; accountCode: string; accountName: string; amount: string }[];
  attachments: Attachment[];
}
