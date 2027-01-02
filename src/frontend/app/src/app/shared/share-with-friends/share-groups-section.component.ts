import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { MatCheckboxChange, MatCheckboxModule } from '@angular/material/checkbox';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { Observable, catchError, forkJoin, of } from 'rxjs';
import { AdminService } from '../../core/admin.service';
import { AuthService } from '../../core/auth.service';
import { SnackbarService } from '../../core/snackbar.service';

export interface GroupShare {
  groupId: number;
  name: string;
  isEveryone: boolean;
}

/** Wie die Gruppenfreigaben eines Objekts gelesen und geändert werden. */
export interface GroupShareApi {
  /** Recht, neu für Gruppen freizugeben; zurücknehmen geht auch ohne. */
  permission: string;
  load(): Observable<GroupShare[]>;
  share(groupId: number): Observable<unknown>;
  unshare(groupId: number): Observable<unknown>;
}

interface GroupRow extends GroupShare { on: boolean; }

/**
 * Abschnitt „Für Gruppen freigeben“ im Teilen-Dialog: je Gruppe ein Haken, sofort gespeichert. Sichtbar mit dem Recht
 * (alle Gruppen) oder solange Freigaben bestehen (nur diese, zum Zurücknehmen).
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-share-groups-section',
  standalone: true,
  imports: [MatCheckboxModule, TranslatePipe],
  template: `
    @if (rows().length > 0) {
      <div class="section" data-testid="share-groups">
        <h3>{{ 'shareGroups.title' | translate }}</h3>
        <p class="hint">{{ 'shareGroups.hint' | translate }}</p>
        <div class="group-list">
          @for (g of rows(); track g.groupId) {
            <mat-checkbox [checked]="g.on" [disabled]="busy()" (change)="set(g, $event)">
              {{ g.name }}@if (g.isEveryone) { <span class="all"> – {{ 'shareGroups.everyone' | translate }}</span> }
            </mat-checkbox>
          }
        </div>
      </div>
    }
  `,
  styles: [`
    .section { margin-bottom: 14px; min-width: min(360px, 80vw); }
    h3 { font-size: 0.85rem; font-weight: 600; margin: 0 0 6px; opacity: 0.75; }
    .hint { margin: 0 0 8px; font-size: 0.88rem; color: var(--mat-sys-on-surface-variant); }
    .group-list { display: flex; flex-direction: column; gap: 4px; max-height: 220px; overflow-y: auto; }
    .all { color: var(--mat-sys-on-surface-variant); }
  `],
})
export class ShareGroupsSectionComponent implements OnInit {
  readonly api = input.required<GroupShareApi>();

  private admin = inject(AdminService);
  private auth = inject(AuthService);
  private snackbar = inject(SnackbarService);
  private translate = inject(TranslateService);

  readonly rows = signal<GroupRow[]>([]);
  readonly busy = signal(false);

  ngOnInit(): void {
    const may = this.auth.has(this.api().permission);
    forkJoin({
      shares: this.api().load().pipe(catchError(() => of([] as GroupShare[]))),
      options: may ? this.admin.getGroupOptions().pipe(catchError(() => of([]))) : of([]),
    }).subscribe(({ shares, options }) => {
      const on = new Set(shares.map(s => s.groupId));
      const all = options.map(o => ({ groupId: o.id, name: o.name, isEveryone: !!o.isEveryone, on: on.has(o.id) }));
      const listed = new Set(all.map(g => g.groupId));
      this.rows.set([...all, ...shares.filter(s => !listed.has(s.groupId)).map(s => ({ ...s, on: true }))]);
    });
  }

  set(row: GroupRow, change: MatCheckboxChange): void {
    if (this.busy()) return;
    const on = change.checked;
    this.busy.set(true);
    this.patch(row.groupId, on);
    (on ? this.api().share(row.groupId) : this.api().unshare(row.groupId)).subscribe({
      next: () => this.busy.set(false),
      error: () => {
        this.patch(row.groupId, !on);
        change.source.checked = !on;   // kommt der Fehler vor dem nächsten Zeichnen, sieht die Bindung keine Änderung
        this.busy.set(false);
        this.snackbar.info(this.translate.instant('shareGroups.failed'), { action: 'common.ok', duration: 3000 });
      },
    });
  }

  private patch(groupId: number, on: boolean): void {
    this.rows.update(rows => rows.map(r => r.groupId === groupId ? { ...r, on } : r));
  }
}
