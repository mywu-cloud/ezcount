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

export interface JournalEntry {
  id: string;
  entryNo: string | null;
  status: "draft" | "pending" | "posted" | "void";
  approvedBy: string | null;
  version: number;
}

export interface TaxParamPackage {
  packageId: string;
  issuedAt: string;
  description: string;
}
