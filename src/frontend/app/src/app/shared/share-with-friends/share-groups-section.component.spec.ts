import { TestBed } from '@angular/core/testing';
import { provideTranslateService } from '@ngx-translate/core';
import { of, throwError } from 'rxjs';
import { AdminService } from '../../core/admin.service';
import { AuthService } from '../../core/auth.service';
import { SnackbarService } from '../../core/snackbar.service';
import { GroupShare, GroupShareApi, ShareGroupsSectionComponent } from './share-groups-section.component';

describe('ShareGroupsSectionComponent', () => {
  const options = [{ id: 1, name: 'Everyone', isEveryone: true, memberCount: 9 }, { id: 2, name: 'Team', memberCount: 3 }];

  function make(may: boolean, shares: GroupShare[]) {
    const api = jasmine.createSpyObj<GroupShareApi>('api', ['load', 'share', 'unshare']);
    api.permission = 'repertoires.share-groups';
    api.load.and.returnValue(of(shares));
    api.share.and.returnValue(of(null));
    api.unshare.and.returnValue(of(null));
    const admin = jasmine.createSpyObj('AdminService', ['getGroupOptions']);
    admin.getGroupOptions.and.returnValue(of(options));
    TestBed.configureTestingModule({
      imports: [ShareGroupsSectionComponent],
      providers: [provideTranslateService({ fallbackLang: 'en' }),
        { provide: AdminService, useValue: admin },
        { provide: AuthService, useValue: { has: (p: string) => may && p === 'repertoires.share-groups' } },
        { provide: SnackbarService, useValue: jasmine.createSpyObj('SnackbarService', ['info']) },
      ],
    });
    const fixture = TestBed.createComponent(ShareGroupsSectionComponent);
    fixture.componentRef.setInput('api', api);
    fixture.detectChanges();
    const boxes = () => Array.from((fixture.nativeElement as HTMLElement).querySelectorAll<HTMLInputElement>('input[type=checkbox]'));
    return { fixture, api, admin, boxes, component: fixture.componentInstance };
  }

  it('ohne Recht und ohne Freigabe: kein Abschnitt, keine Gruppenliste geholt', () => {
    const { fixture, admin } = make(false, []);
    expect((fixture.nativeElement as HTMLElement).querySelector('[data-testid=share-groups]')).toBeNull();
    expect(admin.getGroupOptions).not.toHaveBeenCalled();
  });

  it('mit Recht: alle Gruppen, Haken speichert sofort, Abhaken nimmt zurück', () => {
    const { fixture, api, boxes } = make(true, [{ groupId: 2, name: 'Team', isEveryone: false }]);
    expect(boxes().map(b => b.checked)).toEqual([false, true]);
    boxes()[0].click();
    fixture.detectChanges();
    expect(api.share).toHaveBeenCalledOnceWith(1);
    boxes()[1].click();
    expect(api.unshare).toHaveBeenCalledOnceWith(2);
  });

  it('Recht entzogen: nur die bestehenden, zum Zurücknehmen', () => {
    const { boxes } = make(false, [{ groupId: 2, name: 'Team', isEveryone: false }]);
    expect(boxes().map(b => b.checked)).toEqual([true]);
  });

  it('Fehler beim Speichern: Haken zurück', () => {
    const { fixture, api, component, boxes } = make(true, []);
    api.share.and.returnValue(throwError(() => new Error('x')));
    boxes()[1].click();
    fixture.detectChanges();
    expect(component.rows()[1].on).toBeFalse();
    expect(boxes()[1].checked).toBeFalse();
  });
});
