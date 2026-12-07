import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  OnInit,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatDialogModule, MatDialogRef, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { FontAwesomeModule } from '@fortawesome/angular-fontawesome';
import { HttpErrorResponse } from '@angular/common/http';
import {
  faXmark,
  faServer,
  faLock,
  faMagnifyingGlass,
} from '@fortawesome/free-solid-svg-icons';

import { UiButton } from '../../../../shared/components/ui-button/ui-button.component';
import { UiIconButton } from '../../../../shared/components/ui-icon-button/ui-icon-button.component';
import { UiLoadingSpinner } from '../../../../shared/components/ui-loading-spinner/ui-loading-spinner.component';
import { UiEmptyState } from '../../../../shared/components/ui-empty-state/ui-empty-state.component';
import { UiChip } from '../../../../shared/components/ui-chip/ui-chip.component';
import { UiAlert } from '../../../../shared/components/ui-alert/ui-alert.component';
import { ToastService } from '../../../../core/services/toast.service';
import { PacsServer } from '../../../pacs/models/pacs.models';
import { PacsApiService } from '../../../pacs/infrastructure/pacs-api.service';
import { NodesApiService } from '../../infrastructure/nodes-api.service';
import { NodePacsAssignment } from '../../models/node.models';
import { UiDialog } from '../../../../shared/components/ui-dialog/ui-dialog.component';

export interface PacsAssignDialogData {
  nodeId: string;
  nodeName: string;
  currentAssignments: NodePacsAssignment[];
}

interface PacsRowState {
  server: PacsServer;
  checked: boolean;
  initiallyChecked: boolean;
  inheritedFromHub: boolean;
  cEchoIntervalSeconds: number;
}

@Component({
  selector: 'app-pacs-assign-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormsModule,
    MatDialogModule,
    FontAwesomeModule,
    UiButton,
    UiIconButton,
    UiLoadingSpinner,
    UiEmptyState,
    UiChip,
    UiAlert,
    UiDialog,
  ],
  templateUrl: './pacs-assign-dialog.component.html',
  styleUrl: './pacs-assign-dialog.component.scss',
})
/**
 * Selección de los PACS que un nodo tiene asignados.
 *
 * **Este diálogo no muestra conectividad, a propósito.** Antes pintaba un badge
 * "Alcanzable / No alcanzable" junto a cada PACS, y se quitó por dos razones
 * independientes:
 *
 * 1. El dato no existía. Salía de `PacsServer.isReachable`, que el Hub nunca escribe
 *    —`UpdateCEchoStatus` no lo invoca nadie—, así que llegaba `false` para todos los
 *    PACS siempre y el badge era un literal rojo permanente.
 * 2. Aunque existiera, no pertenece aquí. La conectividad es del par (nodo, PACS): la
 *    sondea el nodo con C-ECHO contra los destinos que tiene asignados. En este diálogo
 *    todavía se está decidiendo si ese par va a existir, así que no hay nada que
 *    reportar todavía.
 *
 * La conectividad real vive en la tarjeta "Conectividad PACS" del detalle del nodo,
 * alimentada por `GET /nodes/{id}/pacs-echo`.
 */
export class PacsAssignDialog implements OnInit {
  private readonly dialogRef = inject(MatDialogRef<PacsAssignDialog>);
  readonly data: PacsAssignDialogData = inject(MAT_DIALOG_DATA);
  private readonly pacsApi = inject(PacsApiService);
  private readonly nodesApi = inject(NodesApiService);
  private readonly toast = inject(ToastService);

  protected readonly faXmark = faXmark;
  protected readonly faServer = faServer;
  protected readonly faLock = faLock;
  protected readonly faMagnifyingGlass = faMagnifyingGlass;

  protected readonly rows = signal<PacsRowState[]>([]);
  protected readonly loadingServers = signal(true);
  protected readonly saving = signal(false);
  protected readonly searchQuery = signal('');
  protected readonly loadError = signal(false);

  protected readonly filteredRows = computed(() => {
    const q = this.searchQuery().toLowerCase().trim();
    if (!q) return this.rows();
    return this.rows().filter(
      (r) =>
        r.server.name.toLowerCase().includes(q) ||
        r.server.aeTitle.toLowerCase().includes(q) ||
        r.server.hostName.toLowerCase().includes(q),
    );
  });

  protected readonly pendingChanges = computed(() => {
    const toAssign = this.rows().filter(
      (r) => !r.inheritedFromHub && r.checked && !r.initiallyChecked,
    ).length;
    const toUnassign = this.rows().filter(
      (r) => !r.inheritedFromHub && !r.checked && r.initiallyChecked,
    ).length;
    return toAssign + toUnassign;
  });

  ngOnInit(): void {
    this.loadPacsServers();
  }

  private loadPacsServers(): void {
    this.loadingServers.set(true);
    this.loadError.set(false);

    this.pacsApi.getPacsServers({ page: 1, pageSize: 100 }).subscribe({
      next: (result) => {
        const assignmentMap = new Map(
          this.data.currentAssignments.map((a) => [a.pacsId, a]),
        );

        this.rows.set(
          result.items.map((server) => {
            const assignment = assignmentMap.get(server.id);
            return {
              server,
              checked: !!assignment?.isActive,
              initiallyChecked: !!assignment?.isActive,
              inheritedFromHub: assignment?.inheritedFromHub ?? false,
              cEchoIntervalSeconds: assignment?.cEchoIntervalSeconds ?? 300,
            };
          }),
        );
        this.loadingServers.set(false);
      },
      error: () => {
        this.loadingServers.set(false);
        this.loadError.set(true);
      },
    });
  }

  protected toggleRow(row: PacsRowState): void {
    if (row.inheritedFromHub) return;
    this.rows.update((rows) =>
      rows.map((r) =>
        r.server.id === row.server.id ? { ...r, checked: !r.checked } : r,
      ),
    );
  }

  protected updateInterval(row: PacsRowState, value: number): void {
    this.rows.update((rows) =>
      rows.map((r) =>
        r.server.id === row.server.id
          ? { ...r, cEchoIntervalSeconds: Math.max(5, Math.min(86400, value)) }
          : r,
      ),
    );
  }

  protected onSave(): void {
    const toAssign = this.rows().filter(
      (r) => !r.inheritedFromHub && r.checked && !r.initiallyChecked,
    );
    const toUnassign = this.rows().filter(
      (r) => !r.inheritedFromHub && !r.checked && r.initiallyChecked,
    );

    if (toAssign.length === 0 && toUnassign.length === 0) {
      this.dialogRef.close(false);
      return;
    }

    this.saving.set(true);

    // Un solo PUT con el conjunto completo, no un PUT/DELETE por PACS en paralelo: cada
    // petición guardaba el mismo nodo y su token de concurrencia tumbaba todas menos una,
    // así que el cambio quedaba a medias (el PACS viejo podía seguir asignado). Las
    // heredadas del Hub no van: el servidor no las toca.
    const assignments = this.rows()
      .filter((r) => !r.inheritedFromHub && r.checked)
      .map((r) => ({ pacsId: r.server.id, cEchoIntervalSeconds: r.cEchoIntervalSeconds }));

    this.nodesApi.syncPacs(this.data.nodeId, { assignments }).subscribe({
      next: () => {
        this.saving.set(false);
        const msg: string[] = [];
        if (toAssign.length) msg.push(`${toAssign.length} PACS asignado(s)`);
        if (toUnassign.length) msg.push(`${toUnassign.length} PACS desvinculado(s)`);
        this.toast.success(msg.join(' · '));
        this.dialogRef.close(true);
      },
      error: (err: HttpErrorResponse) => {
        this.saving.set(false);
        if (err.status === 409) {
          // Otro usuario (o el propio nodo) guardó el nodo mientras se editaba. Se cierra
          // con true para que la pantalla recargue y el operador decida sobre lo vigente.
          this.toast.warning('El nodo cambió mientras se editaba. Se recargaron sus asignaciones.');
          this.dialogRef.close(true);
          return;
        }
        this.toast.error('Ocurrió un error al guardar los cambios');
      },
    });
  }

  protected onCancel(): void {
    this.dialogRef.close(false);
  }
}
