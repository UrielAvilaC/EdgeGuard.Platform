import { BaseFilter } from '../../../shared/models/filter.model';

export type NodeStatus =
  | 'Online'
  | 'Offline'
  | 'Degraded'
  | 'Maintenance'
  | 'Starting'
  | 'Stopping';

/**
 * Asignación vigente nodo–PACS. El Hub solo envía las activas: las desvinculadas son
 * historia y viven en la auditoría.
 */
export interface NodePacsAssignment {
  /** Id de la asignación; estable entre reasignaciones del mismo PACS. */
  id: string;
  pacsId: string;
  isActive: boolean;
  inheritedFromHub: boolean;
  assignedAt: string;
  cEchoIntervalSeconds: number;
  /** Último C-ECHO persistido: respaldo cuando el Hub se reinició y aún no hay reporte vivo. */
  lastCEchoAt: string | null;
  lastCEchoSuccess: boolean | null;
  lastCEchoLatencyMs: number | null;
  lastCEchoError: string | null;
  lastCEchoErrorReason: string | null;
}

export interface AssignPacsRequest {
  cEchoIntervalSeconds: number;
}

/** Conjunto completo de PACS asignados a mano que debe quedar en el nodo. */
export interface SyncNodePacsRequest {
  assignments: { pacsId: string; cEchoIntervalSeconds: number }[];
}

export interface Node {
  id: string;
  name: string;
  aeTitle: string;
  ipAddress: string;
  port: number;
  apiEndpoint: string | null;
  location: string | null;
  facilityName: string | null;
  status: NodeStatus;
  isEnabled: boolean;
  lastHeartbeatAt: string | null;
  healthCheckIntervalSeconds: number;
  /** Cuota administrada desde el Hub. null = sin límite, no se pinta barra. */
  storageLimitMb: number | null;
  /** Medición del nodo. null = nunca reportó. */
  storageDicomMb: number | null;
  storageDatabaseMb: number | null;
  storageVolumeFreeMb: number | null;
  storageVolumeTotalMb: number | null;
  storageMeasuredAt: string | null;
  /** Límite que el nodo confirmó: si difiere del administrado, el push no llegó. */
  storageLimitAppliedMb: number | null;
  configAppliedVersion: string | null;
  configAppliedAt: string | null;
  totalStudiesReceived: number;
  totalStudiesSent: number;
  errorsLast24Hours: number;
  createdAt: string;
  updatedAt: string | null;
  pacsAssignments: NodePacsAssignment[];
}

export interface NodeFilter extends BaseFilter {
  status?: NodeStatus;
  isEnabled?: boolean;
}

export interface CreateNodeRequest {
  name: string;
  aeTitle: string;
  ipAddress: string;
  port: number;
  apiEndpoint?: string;
  location?: string;
  facilityName?: string;
  healthCheckIntervalSeconds?: number;
  storageLimitMb?: number | null;
}

export interface UpdateNodeRequest {
  location?: string;
  facilityName?: string;
  timeZone?: string;
  healthCheckIntervalSeconds?: number;
  storageLimitMb?: number | null;
}

export const NODE_STATUS_OPTIONS: { value: NodeStatus; label: string }[] = [
  { value: 'Online', label: 'En línea' },
  { value: 'Offline', label: 'Fuera de línea' },
  { value: 'Degraded', label: 'Degradado' },
  { value: 'Maintenance', label: 'Mantenimiento' },
  { value: 'Starting', label: 'Iniciando' },
  { value: 'Stopping', label: 'Deteniendo' },
];

// ── Telemetría ────────────────────────────────────────────────────────────────

export interface NodeTelemetry {
  id: string;
  nodeId: string;
  reportedAt: string;
  periodStart: string;
  periodEnd: string;
  // Associations
  totalAssociations: number;
  acceptedAssociations: number;
  rejectedAssociations: number;
  abortedAssociations: number;
  totalImagesReceived: number;
  // Studies
  completedStudies: number;
  totalBytesReceived: number;
  averageReceptionDurationMs: number | null;
  averageThroughputMbps: number | null;
}

// ── PACS C-ECHO Status ────────────────────────────────────────────────────────

export interface PacsCEchoDestination {
  aeTitle: string;
  host: string;
  port: number;
  success: boolean;
  latencyMs: number | null;
  error: string | null;
  /** Structured DICOM rejection reason, e.g. 'CalledAENotRecognized'. */
  errorReason: string | null;
  checkedAtUtc: string;
}

export interface NodePacsCEchoStatus {
  nodeId: string;
  reportedAtUtc: string;
  destinations: PacsCEchoDestination[];
  totalChecked: number;
  totalReachable: number;
}
