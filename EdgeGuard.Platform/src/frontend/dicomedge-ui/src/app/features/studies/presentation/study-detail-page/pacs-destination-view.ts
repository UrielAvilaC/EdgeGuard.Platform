import { StudyPacsDelivery, StudyPacsDeliveryStatus } from '../../models/study.models';

/** Lo que la tarjeta de Infraestructura muestra de un PACS destino (ADR-003). */
export interface PacsDestinationView {
  /** Clave estable para el `@for`: el id del PACS, o el AE si el nodo no lo reportó. */
  key: string;
  name: string;
  /** AE debajo del nombre; null cuando el nombre ya es el AE. */
  aeTitle: string | null;
  /** El PACS se borró del Hub después del envío: se muestra el AE con el que se envió. */
  removed: boolean;
  statusLabel: string;
  statusClass: string;
  /** Alcanzabilidad del par (nodo, PACS) por el último C-ECHO. */
  dotClass: string;
  error: string | null;
}

const STATUS_LABEL: Record<StudyPacsDeliveryStatus, string> = {
  Queued: 'En cola',
  Sending: 'Enviando',
  Sent: 'Enviado',
  Failed: 'Falló',
};

const STATUS_CLASS: Record<StudyPacsDeliveryStatus, string> = {
  Queued: 'text-gray-500 dark:text-gray-400',
  Sending: 'text-amber-600 dark:text-amber-400',
  Sent: 'text-emerald-600 dark:text-emerald-400',
  Failed: 'text-red-600 dark:text-red-400',
};

export function toPacsDestinationView(d: StudyPacsDelivery): PacsDestinationView {
  // Con id pero sin nombre, el PACS ya no existe en el Hub; sin id, el nodo era anterior
  // a la 1.6 y solo mandó el AE, que no es lo mismo que «eliminado».
  const removed = d.pacsId !== null && d.pacsName === null;
  const name = d.pacsName ?? d.aeTitle ?? 'PACS desconocido';

  return {
    key: d.pacsId ?? `ae:${d.aeTitle ?? ''}`,
    name,
    aeTitle: d.pacsName !== null ? d.aeTitle : null,
    removed,
    statusLabel: STATUS_LABEL[d.status] ?? d.status,
    statusClass: STATUS_CLASS[d.status] ?? STATUS_CLASS.Queued,
    dotClass:
      d.reachable === true ? 'bg-emerald-500'
      : d.reachable === false ? 'bg-red-500'
      : 'bg-gray-300 dark:bg-gray-600',
    error: d.status === 'Failed' ? d.lastError : null,
  };
}
