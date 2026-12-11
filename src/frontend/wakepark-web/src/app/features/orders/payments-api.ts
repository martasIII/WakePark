import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

import type { MatchedPaymentDto } from '../../core/api/api';

/** Ruční vyřízení plateb (ADR 0015). Kandidáty si detail objednávky čte sám přes `httpResource`. */
@Injectable({ providedIn: 'root' })
export class PaymentsApi {
  private readonly http = inject(HttpClient);

  /** Objednávka je zaplacená touto platbou — vystaví se doklad a poukazy, zákazníkovi odejde e-mail. */
  match(orderNumber: number | string, bankTransactionId: string): Promise<MatchedPaymentDto> {
    return firstValueFrom(
      this.http.post<MatchedPaymentDto>(`/api/v1/billing/admin/orders/${orderNumber}/payment`, { bankTransactionId }),
    );
  }

  /** Platba k ručnímu vyřízení se e-shopu netýká. */
  dismiss(bankTransactionId: string): Promise<unknown> {
    return firstValueFrom(this.http.post(`/api/v1/billing/admin/payments/${bankTransactionId}/dismiss`, null));
  }
}
