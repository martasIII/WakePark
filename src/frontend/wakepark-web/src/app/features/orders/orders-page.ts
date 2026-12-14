import { httpResource } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatDialog } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSnackBar } from '@angular/material/snack-bar';
import { RouterLink } from '@angular/router';

import {
  num,
  type OrderListDto,
  type SalesSummaryDto,
  type UnmatchedPaymentDto,
} from '../../core/api/api';
import { Permissions } from '../../core/auth/auth.models';
import { AuthService } from '../../core/auth/auth.service';
import { problemMessage } from '../../shared/problem';
import { InvoiceExportDialog } from './invoice-export-dialog';
import { ORDER_STATUSES, date, dateTime, money, orderStatusLabel } from './order-format';
import { PaymentsApi } from './payments-api';

const PAGE_SIZE = 25;

/**
 * Přehled objednávek e-shopu (ADR 0012) — jen čtení. Nahoře platby k ručnímu vyřízení
 * (jen když nějaké jsou), pod nimi objednávky od nejnovější s filtrem stavu a hledáním.
 */
@Component({
  selector: 'wp-orders-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    MatButtonModule,
    MatButtonToggleModule,
    MatFormFieldModule,
    MatInputModule,
    MatProgressBarModule,
    RouterLink,
  ],
  templateUrl: './orders-page.html',
  styleUrl: './orders-page.scss',
})
export class OrdersPage {
  protected readonly statuses = ORDER_STATUSES;
  protected readonly money = money;
  protected readonly dateTime = dateTime;
  protected readonly date = date;
  protected readonly statusLabel = orderStatusLabel;

  protected readonly status = signal('');
  protected readonly search = signal('');
  protected readonly page = signal(1);

  private searchTimer: ReturnType<typeof setTimeout> | undefined;

  protected readonly orders = httpResource<OrderListDto>(() => {
    const params = new URLSearchParams({ page: String(this.page()), pageSize: String(PAGE_SIZE) });
    if (this.status()) {
      params.set('status', this.status());
    }
    if (this.search().trim()) {
      params.set('q', this.search().trim());
    }
    return `/api/v1/billing/admin/orders?${params}`;
  });

  protected readonly unmatched = httpResource<UnmatchedPaymentDto[]>(
    () => '/api/v1/billing/admin/payments/unmatched',
    {
      defaultValue: [],
    },
  );

  /** Tržby za letošní rok — vždy ze všech zaplacených objednávek, filtr ani hledání je nemění. */
  protected readonly sales = httpResource<SalesSummaryDto>(() => '/api/v1/billing/admin/sales');

  /** Rok bez prodeje nemá žádný součet — ukáže se 0 Kč. */
  protected readonly salesTotals = computed(() => {
    const totals = this.sales.value()?.totals ?? [];
    return totals.length > 0
      ? totals
      : [{ currency: 'CZK', orders: 0, totalGross: 0, totalVat: 0, totalNet: 0 }];
  });

  protected readonly num = num;

  protected readonly total = computed(() => num(this.orders.value()?.total ?? 0));

  protected readonly pageCount = computed(() => {
    const list = this.orders.value();
    return list ? Math.max(1, Math.ceil(num(list.total) / num(list.pageSize))) : 1;
  });

  /** „1 objednávka“, „3 objednávky“, „12 objednávek“. */
  protected readonly totalLabel = computed(() => ordersLabel(this.total()));

  protected readonly paidLabel = (count: number | string): string => {
    const n = num(count);
    return `${n} ${n === 1 ? 'zaplacená objednávka' : n >= 2 && n <= 4 ? 'zaplacené objednávky' : 'zaplacených objednávek'}`;
  };

  private readonly auth = inject(AuthService);
  private readonly payments = inject(PaymentsApi);
  private readonly snackBar = inject(MatSnackBar);
  private readonly dialog = inject(MatDialog);

  /** Export dokladů pro účetní (ADR 0016) — jen Admin. */
  protected readonly canExport = computed(() => this.auth.has(Permissions.invoicesExport));

  protected openExport(): void {
    this.dialog.open(InvoiceExportDialog, { width: '32rem', maxWidth: '95vw' });
  }

  /** Vyřazovat platby smí jen ten, kdo je smí i párovat (ADR 0015). */
  protected readonly canDismiss = computed(() => this.auth.has(Permissions.paymentsMatch));
  protected readonly dismissing = signal<string | null>(null);

  /** Platba se e-shopu netýká (test, vráceno na účet) — zmizí ze seznamu k ručnímu vyřízení. */
  protected async dismiss(payment: UnmatchedPaymentDto): Promise<void> {
    const confirmed = confirm(
      `Vyřadit platbu ${money(payment.amount, payment.currency)} z ${date(payment.bookedOn)}?\n\n` +
        'Zmizí ze seznamu k ručnímu vyřízení a plátce se zapomene. Žádnou objednávku nezaplatí.',
    );
    if (!confirmed) {
      return;
    }

    this.dismissing.set(payment.id);
    try {
      await this.payments.dismiss(payment.id);
      this.unmatched.reload();
    } catch (error) {
      this.snackBar.open(problemMessage(error), 'OK', { duration: 8000 });
    } finally {
      this.dismissing.set(null);
    }
  }

  protected setStatus(value: string): void {
    this.status.set(value);
    this.page.set(1);
  }

  /** Hledá se až chvíli po dopsání, ne po každém písmenu. */
  protected setSearch(value: string): void {
    clearTimeout(this.searchTimer);
    this.searchTimer = setTimeout(() => {
      this.search.set(value);
      this.page.set(1);
    }, 300);
  }
}

function ordersLabel(count: number): string {
  return `${count} ${count === 1 ? 'objednávka' : count >= 2 && count <= 4 ? 'objednávky' : 'objednávek'}`;
}
