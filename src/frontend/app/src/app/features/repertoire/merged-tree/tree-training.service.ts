import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatDialog } from '@angular/material/dialog';
import { Router } from '@angular/router';
import type { MergedTreeRepertoire } from '../../../core/repertoire.service';
import type { TrainColor } from '../../../shared/repertoire/repertoire-color.util';
import { TrainMode, readTrainMode, writeTrainMode } from './merged-tree.util';
import { openTrainLinesDialog } from './train-lines-dialog.component';

/** Von wo aus trainiert wird; `moves` = Zugpfad wie in der Adresse, `only` = Baum eines einzelnen Repertoires. */
export interface TrainStart { moves: string | null; fen: string; color: TrainColor; only?: readonly number[] | null; }

/** „Ab hier trainieren“ im Gesamtbaum. */
@Injectable()
export class TreeTrainingService {
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);
  private readonly destroyRef = inject(DestroyRef);
  private readonly last = signal(readTrainMode());

  /** Was hier angeboten wird, die zuletzt benutzte Art zuerst. */
  modes(lines: boolean, positions: boolean): readonly TrainMode[] {
    const order: TrainMode[] = this.last() === 'lines' ? ['lines', 'positions'] : ['positions', 'lines'];
    return order.filter(mode => mode === 'lines' ? lines : positions);
  }

  remember(mode: TrainMode): void {
    this.last.set(mode);
    writeTrainMode(mode);
  }

  /** „Stellungen üben“: ab dieser Stellung quer durch die Auswahl. */
  practise({ moves, color, only }: TrainStart): void {
    this.router.navigate(['/repertoires/tree/train'], { queryParams: { moves, color, ...onlyQuery(only) } });
  }

  /** „Linien wiederholen“: der Trainer mit den Linien durch diese Stellung; bei mehreren Repertoires wählt man das erste. */
  repeat(targets: readonly MergedTreeRepertoire[], { moves, fen, color, only }: TrainStart): void {
    const start = (id: number) => {
      const next = targets.filter(r => r.id !== id).map(r => r.id).join(',') || null;
      this.router.navigate(['/repertoires', id, 'train'], { queryParams: { position: fen, color, next, moves, ...onlyQuery(only) } });
    };
    if (targets.length === 1) { start(targets[0].id); return; }
    openTrainLinesDialog(this.dialog, targets).pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(id => { if (id !== null) start(id); });
  }
}

/** Damit der Weg zurück wieder in diesen Baum führt. */
function onlyQuery(only: readonly number[] | null | undefined): { only?: string } { return only ? { only: only.join(',') } : {}; }
