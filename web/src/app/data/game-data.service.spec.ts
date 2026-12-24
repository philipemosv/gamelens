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

  it('reads a report directly and treats a missing one as "no report yet"', async () => {
    const report = service.findReport(504230);
    http.expectOne('/data/reports/504230.json').flush('', { status: 404, statusText: 'Not Found' });

    expect(await report).toBeNull();
  });

  it('reads the status file of a game', async () => {
    const status = service.getStatus(504230);
    http
      .expectOne('/data/status/504230.json')
      .flush({ schemaVersion: 1, appId: 504230, state: 'collecting', updatedAt: 'x' });

    expect((await status)?.state).toBe('collecting');
  });

  it('posts an analysis request and keeps the API state and retry delay', async () => {
    const reply = service.requestAnalysis(504230);
    const req = http.expectOne('/api/analyses');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ appId: 504230 });
    req.flush(
      { state: 'starting', retryAfterSeconds: 5 },
      { status: 503, statusText: 'Unavailable' },
    );

    expect(await reply).toEqual({ httpStatus: 503, state: 'starting', retryAfterSeconds: 5 });
  });

  it('reads a gateway throttle (429 without our body) as busy', async () => {
    const reply = service.requestAnalysis(1);
    http
      .expectOne('/api/analyses')
      .flush({ message: 'Too Many Requests' }, { status: 429, statusText: 'Too Many Requests' });

    expect((await reply).state).toBe('busy');
  });

  it('reads catalog shards of the current version, and a missing shard as empty', async () => {
    const shard = service.getCatalogShard('cel');
    http
      .expectOne('/data/catalog/current.json')
      .flush({ schemaVersion: 1, version: '20261228T060000Z', games: 1 });
    await new Promise((r) => setTimeout(r));
    http
      .expectOne('/data/catalog/20261228T060000Z/cel.json')
      .flush({ schemaVersion: 1, games: [[504230, 'Celeste']] });
    expect(await shard).toEqual([{ appId: 504230, name: 'Celeste' }]);

    const missing = service.getCatalogShard('qqq');
    await new Promise((r) => setTimeout(r));
    http
      .expectOne('/data/catalog/20261228T060000Z/qqq.json')
      .flush('', { status: 404, statusText: 'Not Found' });
    expect(await missing).toEqual([]);
  });

  it('finds any game name by id in its id shard, and gives null when the shard is missing', async () => {
    const found = service.findName(1145360);
    http
      .expectOne('/data/catalog/current.json')
      .flush({ schemaVersion: 1, version: '20261228T060000Z', games: 1 });
    await new Promise((r) => setTimeout(r));
    http
      .expectOne('/data/catalog/20261228T060000Z/ids/114.json')
      .flush({ schemaVersion: 1, games: [[1145360, 'Hades']] });
    expect(await found).toBe('Hades');

    // A catalog published before the id index: S3 answers 403 for a missing key.
    const missing = service.findName(504230);
    await new Promise((r) => setTimeout(r));
    http
      .expectOne('/data/catalog/20261228T060000Z/ids/50.json')
      .flush('', { status: 403, statusText: 'Forbidden' });
    expect(await missing).toBeNull();
  });
});
