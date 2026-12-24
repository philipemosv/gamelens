import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { GameIndex } from '../data/contract';
import { GameDataService } from '../data/game-data.service';
import { SearchPage } from './search-page';

const index: GameIndex = {
  schemaVersion: 1,
  games: [
    {
      appId: 1145360,
      name: 'Hades',
      totalReviews: 10,
      positivePercent: 90,
      reportPath: 'reports/1145360.json',
    },
  ],
};

async function render(getIndex: () => Promise<GameIndex>) {
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: GameDataService, useValue: { getIndex } }],
  });
  const fixture = TestBed.createComponent(SearchPage);
  await fixture.whenStable();
  await new Promise((r) => setTimeout(r));
  await fixture.whenStable();
  return fixture;
}

describe('SearchPage', () => {
  it('opens the report of the chosen game', async () => {
    const fixture = await render(() => Promise.resolve(index));
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const input = (fixture.nativeElement as HTMLElement).querySelector('input')!;

    input.dispatchEvent(new Event('focus'));
    await fixture.whenStable();
    (fixture.nativeElement as HTMLElement).querySelector<HTMLElement>('[role=option]')!.click();

    expect(navigate).toHaveBeenCalledWith(['/games', 1145360], { state: { name: 'Hades' } });
  });

  it('shows an error when the game list cannot be loaded', async () => {
    const fixture = await render(() => Promise.reject(new Error('network')));

    expect(
      (fixture.nativeElement as HTMLElement).querySelector('[role=alert]')?.textContent,
    ).toContain('could not be loaded');
  });
});
