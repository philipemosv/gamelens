import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';

import { GameDataService } from './game-data.service';

const index = { schemaVersion: 1, games: [] };

describe('GameDataService', () => {
  let service: GameDataService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    service = TestBed.inject(GameDataService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('loads the index once and shares it', async () => {
    const first = service.getIndex();
    const second = service.getIndex();
    http.expectOne('/data/games.json').flush(index);

    expect(await first).toEqual(await second);
  });

  it('does not cache a failed index load, so a retry can succeed', async () => {
    const failed = service.getIndex();
    http.expectOne('/data/games.json').flush('down', { status: 503, statusText: 'Unavailable' });
    await expect(failed).rejects.toBeTruthy();

    const retry = service.getIndex();
    http.expectOne('/data/games.json').flush(index);
    expect((await retry).games).toEqual([]);
  });

  it('reads reports from the path the index gives', async () => {
    const report = service.getReport('reports/1.json');
    http.expectOne('/data/reports/1.json').flush({ schemaVersion: 2 });

    await expect(report).rejects.toThrow(/unsupported schemaVersion 2/);
  });
});
