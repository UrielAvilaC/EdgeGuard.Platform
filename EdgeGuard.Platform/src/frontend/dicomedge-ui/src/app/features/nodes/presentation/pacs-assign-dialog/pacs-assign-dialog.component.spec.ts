import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { of, throwError } from 'rxjs';

import { PacsAssignDialog, PacsAssignDialogData } from './pacs-assign-dialog.component';
import { PacsApiService } from '../../../pacs/infrastructure/pacs-api.service';
import { NodesApiService } from '../../infrastructure/nodes-api.service';
import { ToastService } from '../../../../core/services/toast.service';
import { NodePacsAssignment } from '../../models/node.models';

/**
 * Guardarraíl del guardado del diálogo «Gestionar».
 *
 * El defecto: el diálogo mandaba un PUT por cada PACS marcado y un DELETE por cada
 * desmarcado, todos en paralelo con forkJoin. Cada petición guardaba el mismo nodo y el
 * token de concurrencia del Hub tumbaba todas menos una, así que un cambio mixto
 * («quito el viejo, pongo el nuevo») quedaba a medias y el PACS viejo seguía asignado.
 * Ahora el diálogo manda el conjunto completo en una sola petición.
 */
describe('PacsAssignDialog', () => {
  const servidor = (id: string) => ({
    id, name: `PACS ${id}`, aeTitle: `AE_${id}`.toUpperCase(), hostName: '10.10.0.1', port: 104,
  });

  const asignacion = (pacsId: string, extra: Partial<NodePacsAssignment> = {}): NodePacsAssignment => ({
    id: `asg-${pacsId}`, pacsId, isActive: true, inheritedFromHub: false,
    assignedAt: '2026-12-01T00:00:00Z', cEchoIntervalSeconds: 120,
    lastCEchoAt: null, lastCEchoSuccess: null, lastCEchoLatencyMs: null,
    lastCEchoError: null, lastCEchoErrorReason: null, ...extra,
  });

  function crear(currentAssignments: NodePacsAssignment[], syncResult = of(void 0) as ReturnType<NodesApiService['syncPacs']>) {
    const nodesApi = {
      syncPacs: vi.fn().mockReturnValue(syncResult),
      assignPacs: vi.fn(),
      unassignPacs: vi.fn(),
    };
    const dialogRef = { close: vi.fn() };
    const toast = { success: vi.fn(), error: vi.fn(), warning: vi.fn() };
    const data: PacsAssignDialogData = { nodeId: 'nodo-1', nodeName: 'Nodo 1', currentAssignments };

    TestBed.configureTestingModule({
      imports: [PacsAssignDialog],
      providers: [
        provideZonelessChangeDetection(),
        { provide: MAT_DIALOG_DATA, useValue: data },
        { provide: MatDialogRef, useValue: dialogRef },
        { provide: NodesApiService, useValue: nodesApi },
        { provide: ToastService, useValue: toast },
        {
          provide: PacsApiService,
          useValue: {
            getPacsServers: () => of({
              items: ['a', 'b', 'global'].map(servidor), totalCount: 3, page: 1, pageSize: 100,
            }),
          },
        },
      ],
    });

    const componente = TestBed.createComponent(PacsAssignDialog).componentInstance;
    componente.ngOnInit();
    return { componente, nodesApi, dialogRef, toast };
  }

  const filas = (c: PacsAssignDialog) => c['rows']();
  const fila = (c: PacsAssignDialog, id: string) => filas(c).find((r) => r.server.id === id)!;

  it('un cambio mixto se guarda en UNA sola petición con el conjunto completo', () => {
    const { componente, nodesApi, dialogRef } = crear([
      asignacion('a'),
      asignacion('global', { inheritedFromHub: true }),
    ]);

    componente['toggleRow'](fila(componente, 'a'));   // quita el viejo
    componente['toggleRow'](fila(componente, 'b'));   // pone el nuevo
    componente['onSave']();

    expect(nodesApi.syncPacs).toHaveBeenCalledTimes(1);
    expect(nodesApi.assignPacs).not.toHaveBeenCalled();
    expect(nodesApi.unassignPacs).not.toHaveBeenCalled();
    // Las heredadas del Hub no viajan: el servidor no las gobierna desde aquí.
    expect(nodesApi.syncPacs).toHaveBeenCalledWith('nodo-1', {
      assignments: [{ pacsId: 'b', cEchoIntervalSeconds: 300 }],
    });
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('el intervalo de C-ECHO inicial es el de la asignación, no 300 fijo', () => {
    const { componente } = crear([asignacion('a')]);

    expect(fila(componente, 'a').cEchoIntervalSeconds).toBe(120);
  });

  it('ante un 409 avisa que el nodo cambió y cierra para recargar', () => {
    const conflicto = throwError(() => new HttpErrorResponse({ status: 409 }));
    const { componente, toast, dialogRef } = crear([asignacion('a')], conflicto);

    componente['toggleRow'](fila(componente, 'b'));
    componente['onSave']();

    expect(toast.warning).toHaveBeenCalled();
    expect(toast.error).not.toHaveBeenCalled();
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('ante otro error mantiene el diálogo abierto', () => {
    const fallo = throwError(() => new HttpErrorResponse({ status: 500 }));
    const { componente, toast, dialogRef } = crear([asignacion('a')], fallo);

    componente['toggleRow'](fila(componente, 'b'));
    componente['onSave']();

    expect(toast.error).toHaveBeenCalled();
    expect(dialogRef.close).not.toHaveBeenCalled();
  });
});
