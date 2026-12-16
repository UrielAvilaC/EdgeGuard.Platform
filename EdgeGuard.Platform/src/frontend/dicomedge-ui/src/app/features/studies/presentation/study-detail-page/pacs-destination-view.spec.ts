import { StudyPacsDelivery } from '../../models/study.models';
import { toPacsDestinationView } from './pacs-destination-view';

/**
 * Cómo se rotula cada PACS destino en el detalle del estudio (ADR-003). Datos sintéticos.
 */
const plantilla = import.meta.glob(
  '/src/app/features/studies/presentation/study-detail-page/study-detail-page.component.html',
  { query: '?raw', import: 'default', eager: true },
) as Record<string, string>;

function delivery(overrides: Partial<StudyPacsDelivery> = {}): StudyPacsDelivery {
  return {
    pacsId: 'pacs-1',
    pacsName: 'PACS Central',
    aeTitle: 'CENTRAL_AE',
    status: 'Sent',
    attempts: 1,
    lastError: null,
    sentAt: '2026-12-16T10:00:00Z',
    updatedAt: '2026-12-16T10:00:00Z',
    reachable: true,
    ...overrides,
  };
}

describe('toPacsDestinationView', () => {
  it('muestra el nombre del PACS con su AE debajo', () => {
    const v = toPacsDestinationView(delivery());
    expect(v.name).toBe('PACS Central');
    expect(v.aeTitle).toBe('CENTRAL_AE');
    expect(v.statusLabel).toBe('Enviado');
    expect(v.removed).toBe(false);
    expect(v.key).toBe('pacs-1');
  });

  it('expone el error solo cuando el destino falló', () => {
    expect(toPacsDestinationView(delivery({ lastError: 'viejo' })).error).toBeNull();

    const failed = toPacsDestinationView(delivery({ status: 'Failed', lastError: 'Association rejected' }));
    expect(failed.statusLabel).toBe('Falló');
    expect(failed.error).toBe('Association rejected');
  });

  it('marca como eliminado un PACS que ya no existe en el Hub y conserva su AE', () => {
    const v = toPacsDestinationView(delivery({ pacsName: null }));
    expect(v.removed).toBe(true);
    expect(v.name).toBe('CENTRAL_AE');
    expect(v.aeTitle).toBeNull();
  });

  it('un nodo anterior a la 1.6 sin id de PACS no se rotula como eliminado', () => {
    const v = toPacsDestinationView(delivery({ pacsId: null, pacsName: null, aeTitle: 'OLD_AE' }));
    expect(v.removed).toBe(false);
    expect(v.name).toBe('OLD_AE');
    expect(v.key).toBe('ae:OLD_AE');
  });

  it('el punto refleja el último C-ECHO del par nodo–PACS', () => {
    expect(toPacsDestinationView(delivery({ reachable: true })).dotClass).toContain('emerald');
    expect(toPacsDestinationView(delivery({ reachable: false })).dotClass).toContain('red');
    expect(toPacsDestinationView(delivery({ reachable: null })).dotClass).toContain('gray');
  });
});

describe('study-detail-page: PACS destino', () => {
  const html = Object.values(plantilla)[0];

  it('lista un renglón por destino, no un solo PACS', () => {
    expect(html).toMatch(/@for \(d of pacsDestinations\(\); track d\.key\)/);
  });

  it('dice que no hay registro en vez de un guion para estudios anteriores', () => {
    expect(html).toContain('Sin registro de destino');
  });
});
