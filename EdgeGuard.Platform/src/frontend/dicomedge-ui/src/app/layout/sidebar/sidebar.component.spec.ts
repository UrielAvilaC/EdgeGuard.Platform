import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { FaIconLibrary } from '@fortawesome/angular-fontawesome';
import { fas } from '@fortawesome/free-solid-svg-icons';
import { Observable, of, throwError } from 'rxjs';

import { Sidebar } from './sidebar.component';
import { AuthStore } from '../../core/auth/store/auth.store';
import { ApiClient } from '../../core/api/api-client';

/**
 * Guardarraíl de la versión del pie del menú.
 *
 * El defecto: el componente arrancaba con un literal ('1.4.2') que el sellado no estampa,
 * así que la 1.5.0 y la 1.5.1 lo mostraban mientras /api/info no respondía, y para
 * siempre si fallaba. La versión sale solo del Hub; sin respuesta, no se muestra ninguna.
 */
describe('Sidebar', () => {
  function crear(info: Observable<{ version?: string } | null>) {
    TestBed.configureTestingModule({
      imports: [Sidebar],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: AuthStore, useValue: { hasPermission: () => true } },
        { provide: ApiClient, useValue: { get: vi.fn().mockReturnValue(info) } },
      ],
    });
    TestBed.inject(FaIconLibrary).addIconPacks(fas);

    const fixture = TestBed.createComponent(Sidebar);
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it('muestra la versión que reporta el Hub', () => {
    const el = crear(of({ version: '1.6.0' }));

    expect(el.querySelector('.sidebar-version')?.textContent?.trim()).toBe('v1.6.0');
  });

  it('no muestra ninguna versión si /api/info falla', () => {
    const el = crear(throwError(() => new Error('sin red')));

    expect(el.querySelector('.sidebar-version')).toBeNull();
  });

  it('no muestra ninguna versión si el Hub no la reporta', () => {
    const el = crear(of({}));

    expect(el.querySelector('.sidebar-version')).toBeNull();
  });
});
