import { apiClient } from './apiClient';
import { API_ENDPOINTS } from './api/apiConfig';
import type {
  AdminListTransactionsQuery,
  AdminTransactionDto,
  PagedResult,
} from '../types/gateway';

export const transactionService = {
  async listAdminTransactions(
    query: AdminListTransactionsQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<AdminTransactionDto>> {
    const { data } = await apiClient.get<PagedResult<AdminTransactionDto>>(
      API_ENDPOINTS.adminTransactions,
      {
        params: {
          pageSize: query.pageSize ?? 25,
          cursor: query.cursor || undefined,
          search: query.search || undefined,
          status: query.status || undefined,
          operation: query.operation || undefined,
          merchantId: query.merchantId || undefined,
          paymentId: query.paymentId || undefined,
          minAmount: query.minAmount ?? undefined,
          maxAmount: query.maxAmount ?? undefined,
          fromUtc: query.fromUtc || undefined,
          toUtc: query.toUtc || undefined,
          sortDirection: query.sortDirection || undefined,
        },
        signal,
      },
    );
    return data;
  },
};
