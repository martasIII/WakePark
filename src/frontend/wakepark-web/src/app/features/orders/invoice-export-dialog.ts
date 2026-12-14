import { ChangeDetectionStrategy, Component, computed, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatDialogModule } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';

import { addDays, isoDate, localDate } from '../../shared/park-time';

const PARK_TIME_ZONE = 'Europe/Prague';

/** Nejdelší období, které API vyexportuje (ADR 0016). */
const MAX_DAYS = 366;

/**
 * Export vydaných daňových dokladů pro účetní (ADR 0016): období podle DUZP, předvyplněný
 * minulý měsíc. Stahuje prohlížeč sám přes odkaz — přihlašovací cookie jde s ním.
 */
@Component({
  selector: 'wp-invoice-export-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, MatDialogModule, MatButtonModule, MatFormFieldModule, MatInputModule],
  templateUrl: './invoice-export-dialog.html',
  styleUrl: './invoice-export-dialog.scss',
})
export class InvoiceExportDialog {
  protected readonly from = signal('');
  protected readonly to = signal('');

  constructor() {
    const [from, to] = previousMonth(new Date());
    this.from.set(from);
    this.to.set(to);
  }

  protected readonly error = computed(() => {
    const from = this.from();
    const to = this.to();
    if (!from || !to) {
      return 'Vyplňte obě data.';
    }
    if (to < from) {
      return 'Konec období je před jeho začátkem.';
    }
    if (addDays(from, MAX_DAYS - 1) < to) {
      return 'Exportovat jde nejvýš jeden rok.';
    }
    return null;
  });

  protected readonly href = computed(() =>
    `/api/v1/billing/admin/invoices/export?${new URLSearchParams({ from: this.from(), to: this.to() })}`,
  );
}

/** První a poslední den minulého měsíce v čase areálu, jako `yyyy-MM-dd`. */
export function previousMonth(now: Date): [string, string] {
  const [year, month] = localDate(now, PARK_TIME_ZONE).split('-').map(Number);
  const firstOfThisMonth = isoDate(year, month, 1);
  const last = addDays(firstOfThisMonth, -1);
  return [`${last.slice(0, 8)}01`, last];
}
