import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

import { GameIndex, Report, parseGameIndex, parseReport } from './contract';

/** Root of the published files. In stage 6 this can become an API base URL. */
export const DATA_ROOT = '/data/';

/**
 * The only place that knows where the data lives. Components ask for an index or a report;
 * they never build URLs themselves.
 */
@Injectable({ providedIn: 'root' })
export class GameDataService {
  private readonly http = inject(HttpClient);
  private index?: Promise<GameIndex>;

  /** Loaded once per session and shared. A failed load is not cached, so a retry can succeed. */
  getIndex(): Promise<GameIndex> {
    this.index ??= firstValueFrom(this.http.get<unknown>(`${DATA_ROOT}games.json`))
      .then(parseGameIndex)
      .catch((error: unknown) => {
        this.index = undefined;
        throw error;
      });
    return this.index;
  }

  async getReport(reportPath: string): Promise<Report> {
    return parseReport(await firstValueFrom(this.http.get<unknown>(`${DATA_ROOT}${reportPath}`)));
  }
}
