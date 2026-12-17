import type {
  CreateMerchantRequest,
  MerchantDto,
  MerchantSortField as GatewayMerchantSortField,
} from '../types/gateway';

export interface MerchantFormValues {
  name: string;
  currencies: string;
  defaultProvider: string;
  maxAmount: string;
  allowedDomains: string;
  contactPerson?: string;
  email?: string;
  phone?: string;
  businessAddress?: string;
  businessType?: string;
}

export const EMPTY_MERCHANT_FORM: MerchantFormValues = {
  name: '',
  currencies: 'USD, EUR',
  defaultProvider: 'mock',
  maxAmount: '',
  allowedDomains: '',
  contactPerson: '',
  email: '',
  phone: '',
  businessAddress: '',
  businessType: '',
};

export function merchantDtoToFormValues(merchant: MerchantDto): MerchantFormValues {
  return {
    name: merchant.name,
    currencies: merchant.allowedCurrencies.join(', '),
    defaultProvider: merchant.defaultProvider ?? '',
    maxAmount:
      merchant.maxPaymentAmountMinorUnits !== null
        ? String(merchant.maxPaymentAmountMinorUnits)
        : '',
    allowedDomains: merchant.allowedReturnDomains.join(', '),
    contactPerson: merchant.contactPerson ?? '',
    email: merchant.email ?? '',
    phone: merchant.phone ?? '',
    businessAddress: merchant.businessAddress ?? '',
    businessType: merchant.businessType ?? '',
  };
}

export function validateAndBuildMerchantRequest(
  values: MerchantFormValues,
): { valid: true; payload: CreateMerchantRequest } | { valid: false; error: string } {
  const name = values.name.trim();
  if (!name) {
    return { valid: false, error: 'Merchant name is required.' };
  }
  if (name.length > 200) {
    return { valid: false, error: 'Merchant name must not exceed 200 characters.' };
  }

  const currencies = values.currencies
    .split(',')
    .map((c) => c.trim().toUpperCase())
    .filter(Boolean);

  if (currencies.length === 0) {
    return { valid: false, error: 'At least one ISO 4217 currency is required.' };
  }

  const invalidCurrency = currencies.find((c) => !/^[A-Z]{3}$/.test(c));
  if (invalidCurrency) {
    return {
      valid: false,
      error: `'${invalidCurrency}' is not a valid 3-letter ISO 4217 currency code.`,
    };
  }

  const defaultProvider = values.defaultProvider.trim();
  if (defaultProvider.length > 64) {
    return { valid: false, error: 'Default provider must not exceed 64 characters.' };
  }

  let maxAmount: number | null = null;
  if (values.maxAmount.trim()) {
    const parsed = Number(values.maxAmount.trim());
    if (!Number.isInteger(parsed) || parsed <= 0) {
      return {
        valid: false,
        error: 'Max payment amount must be a positive integer in minor units.',
      };
    }
    maxAmount = parsed;
  }

  const domains = values.allowedDomains
    .split(',')
    .map((d) => d.trim().toLowerCase())
    .filter(Boolean);

  const invalidDomain = domains.find((d) => /\s|:\/\//.test(d));
  if (invalidDomain) {
    return {
      valid: false,
      error: `Return domain '${invalidDomain}' should be a hostname only (e.g. checkout.acme.com).`,
    };
  }

  const contactPerson = (values.contactPerson ?? '').trim();
  if (contactPerson.length > 150) {
    return { valid: false, error: 'Contact person must not exceed 150 characters.' };
  }

  const email = (values.email ?? '').trim();
  if (email) {
    if (email.length > 254 || !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) {
      return { valid: false, error: 'Please enter a valid contact email address.' };
    }
  }

  const phone = (values.phone ?? '').trim();
  if (phone) {
    if (phone.length > 32 || !/^\+?[0-9\s\-()]{6,32}$/.test(phone)) {
      return {
        valid: false,
        error: 'Phone number must be 6-32 characters (digits, spaces, +, -, or parentheses).',
      };
    }
  }

  const businessAddress = (values.businessAddress ?? '').trim();
  if (businessAddress.length > 500) {
    return { valid: false, error: 'Business address must not exceed 500 characters.' };
  }

  const businessType = (values.businessType ?? '').trim();
  if (businessType.length > 100) {
    return { valid: false, error: 'Business type must not exceed 100 characters.' };
  }

  return {
    valid: true,
    payload: {
      name,
      allowedCurrencies: Array.from(new Set(currencies)),
      defaultProvider: defaultProvider || null,
      maxPaymentAmountMinorUnits: maxAmount,
      allowedReturnDomains: domains.length > 0 ? Array.from(new Set(domains)) : null,
      contactPerson: contactPerson || null,
      email: email || null,
      phone: phone || null,
      businessAddress: businessAddress || null,
      businessType: businessType || null,
    },
  };
}

export type MerchantSortField = GatewayMerchantSortField;
export type SortDirection = 'asc' | 'desc';

export interface MerchantListFilterOptions {
  search: string;
  status: string;
  fromDate: string;
  toDate: string;
  sortField: MerchantSortField;
  sortDirection: SortDirection;
}

export function filterAndSortMerchants(
  merchants: MerchantDto[],
  options: MerchantListFilterOptions,
): MerchantDto[] {
  const q = options.search.trim().toLowerCase();
  const statusFilter = options.status.trim().toLowerCase();
  const fromMs = options.fromDate ? Date.parse(`${options.fromDate}T00:00:00.000Z`) : null;
  const toMs = options.toDate ? Date.parse(`${options.toDate}T23:59:59.999Z`) : null;

  const filtered = merchants.filter((m) => {
    if (q) {
      const matches =
        m.name.toLowerCase().includes(q) ||
        m.publicId.toLowerCase().includes(q) ||
        (m.email?.toLowerCase().includes(q) ?? false) ||
        (m.contactPerson?.toLowerCase().includes(q) ?? false) ||
        (m.phone?.toLowerCase().includes(q) ?? false);
      if (!matches) return false;
    }

    if (statusFilter && m.status.toLowerCase() !== statusFilter) {
      return false;
    }

    const createdMs = Date.parse(m.createdAtUtc);
    if (fromMs !== null && !Number.isNaN(fromMs) && createdMs < fromMs) {
      return false;
    }
    if (toMs !== null && !Number.isNaN(toMs) && createdMs > toMs) {
      return false;
    }

    return true;
  });

  const factor = options.sortDirection === 'asc' ? 1 : -1;
  return [...filtered].sort((a, b) => {
    if (options.sortField === 'name') {
      return a.name.localeCompare(b.name) * factor;
    }
    if (options.sortField === 'status') {
      return a.status.localeCompare(b.status) * factor;
    }
    if (options.sortField === 'updatedAtUtc') {
      const aTime = a.updatedAtUtc ? Date.parse(a.updatedAtUtc) : 0;
      const bTime = b.updatedAtUtc ? Date.parse(b.updatedAtUtc) : 0;
      return (aTime - bTime) * factor;
    }
    return (Date.parse(a.createdAtUtc) - Date.parse(b.createdAtUtc)) * factor;
  });
}
