import { httpResource } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSnackBar } from '@angular/material/snack-bar';
import { RouterLink } from '@angular/router';

import { num, type OrderAdminDetailDto, type PaymentCandidateDto } from '../../core/api/api';
import { Permissions } from '../../core/auth/auth.models';
import { AuthService } from '../../core/auth/auth.service';
import { problemMessage } from '../../shared/problem';
import { PUBLIC_WEB, date, dateTime, money, orderStatusLabel, voucherStatusLabel } from './order-format';
import { PaymentsApi } from './payments-api';

/**
 * Detail objednávky (ADR 0012): zákazník, položky s věnováním, platba, doklad a poukazy.
 * U nezaplacené objednávky jde ručně přiřadit platbu se špatným VS (ADR 0015).
 */
@Component({
  selector: 'wp-order-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [MatButtonModule, MatProgressBarModule, RouterLink],
  templateUrl: './order-detail.html',
  styleUrl: './order-detail.scss',
})
export class OrderDetail {
  /** Číslo objednávky z adresy (`/objednavky/261003`). */
  readonly number = input.required<string>();

  protected readonly money = money;
  protected readonly dateTime = dateTime;
  protected readonly date = date;
  protected readonly statusLabel = orderStatusLabel;
  protected readonly voucherStatusLabel = voucherStatusLabel;
  protected readonly num = num;

  protected readonly order = httpResource<OrderAdminDetailDto>(() =>
    /^\d+$/.test(this.number()) ? `/api/v1/billing/admin/orders/${this.number()}` : undefined,
  );

  private readonly auth = inject(AuthService);
  private readonly payments = inject(PaymentsApi);
  private readonly snackBar = inject(MatSnackBar);

  /** Ruční párování: jen s oprávněním a jen u nezaplacené objednávky. */
  protected readonly canMatch = computed(() => {
    const order = this.order.value();
    return !!order && order.status !== 'Paid' && this.auth.has(Permissions.paymentsMatch);
  });

  /** Seznam kandidátů se načte až po kliknutí na „Najít platbu“. */
  protected readonly searching = signal(false);
  protected readonly matching = signal(false);
  protected readonly matchError = signal<string | null>(null);

  protected readonly candidates = httpResource<PaymentCandidateDto[]>(() =>
    this.searching() && this.canMatch() ? `/api/v1/billing/admin/orders/${this.number()}/payment-candidates` : undefined,
  );

  protected async match(candidate: PaymentCandidateDto): Promise<void> {
    const order = this.order.value();
    if (!order || this.matching()) {
      return;
    }

    const confirmed = confirm(
      `Spárovat platbu ${money(candidate.amount, candidate.currency)} z ${date(candidate.bookedOn)} s objednávkou ${order.number}?\n\n` +
        'Objednávka se zaplatí, vystaví se daňový doklad a zákazníkovi odejdou poukazy e-mailem. Vrátit to nejde.',
    );
    if (!confirmed) {
      return;
    }

    this.matching.set(true);
    this.matchError.set(null);
    try {
      const result = await this.payments.match(order.number, candidate.id);
      this.searching.set(false);
      this.order.reload();
      this.snackBar.open(`Objednávka ${result.orderNumber} je zaplacená, doklad ${result.invoiceNumber}. Poukazy odejdou do pár minut.`, 'OK', {
        duration: 8000,
      });
    } catch (error) {
      this.matchError.set(problemMessage(error));
    } finally {
      this.matching.set(false);
    }
  }

  /** Stránka objednávky na webu, jak ji vidí zákazník (v jeho jazyce). */
  protected readonly publicUrl = computed(() => {
    const order = this.order.value();
    return order ? `${PUBLIC_WEB}${order.language === 'cs' ? '' : `/${order.language}`}/objednavka/${order.accessToken}` : null;
  });
}
