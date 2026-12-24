import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

import { CatalogGame, CatalogPointer, idShard, parseCatalogPointer, parseShard } from './catalog';
import { GameIndex, Report, parseGameIndex, parseReport } from './contract';

/** Root of the published files (S3 through CloudFront). */
export const DATA_ROOT = '/data/';

/** The API behind the same CloudFront: no CORS. */
export const API_ROOT = '/api/';

export type JobState = 'queued' | 'collecting' | 'analyzing' | 'ready' | 'failed';

export const ACTIVE_STATES: ReadonlySet<JobState> = new Set(['queued', 'collecting', 'analyzing']);

/** data/status/{appId}.json, written by the pipeline (cached 5 s). */
export interface AnalysisStatus {
  readonly state: JobState;
  readonly updatedAt: string;
}

/**
 * Answer of POST /api/analyses. `state` is a job state, or why nothing started:
 * starting (database waking up), daily-limit, monthly-limit, unknown-game, busy (throttled),
 * unavailable, invalid.
 */
export interface AnalysisReply {
  readonly httpStatus: number;
  readonly state: string;
  readonly retryAfterSeconds: number | null;
}

/**
 * The only place that knows where the data lives. Components ask for an index, a report, a
 * status or a catalog shard; they never build URLs themselves.
 */
@Injectable({ providedIn: 'root' })
export class GameDataService {
  private readonly http = inject(HttpClient);
  private index?: Promise<GameIndex>;
  private pointer?: Promise<CatalogPointer>;
  private readonly shards = new Map<string, Promise<CatalogGame[]>>();

  /** Loaded once per session and shared. A failed load is not cached, so a retry can succeed. */
  getIndex(): Promise<GameIndex> {
    this.index ??= this.getJson(`${DATA_ROOT}games.json`)
      .then(parseGameIndex)
      .catch((error: unknown) => {
        this.index = undefined;
        throw error;
      });
    return this.index;
  }

  async getReport(reportPath: string): Promise<Report> {
    return parseReport(await this.getJson(`${DATA_ROOT}${reportPath}`));
  }

  /** The report of one game, read directly (not through the session's cached index). Null: no report yet. */
  async findReport(appId: number): Promise<Report | null> {
    try {
      return await this.getReport(`reports/${appId}.json`);
    } catch (error) {
      if (isMissing(error)) return null;
      throw error;
    }
  }

  /** Null when no analysis was ever requested (or its status expired from the cache). */
  async getStatus(appId: number): Promise<AnalysisStatus | null> {
    try {
      const value = (await this.getJson(`${DATA_ROOT}status/${appId}.json`)) as Record<
        string,
        unknown
      >;
      const state = value['state'];
      if (
        typeof state !== 'string' ||
        !['queued', 'collecting', 'analyzing', 'ready', 'failed'].includes(state)
      ) {
        throw new Error('status: unexpected shape');
      }
      return { state: state as JobState, updatedAt: String(value['updatedAt'] ?? '') };
    } catch (error) {
      if (isMissing(error)) return null;
      throw error;
    }
  }

  /** Never throws for an HTTP answer: every status is a state the page can show. */
  async requestAnalysis(appId: number): Promise<AnalysisReply> {
    try {
      const body = await firstValueFrom(
        this.http.post<Record<string, unknown>>(
          `${API_ROOT}analyses`,
          { appId },
          { observe: 'response' },
        ),
      );
      return reply(body.status, body.body);
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status > 0) {
        const fromApi = error.error && typeof error.error === 'object' ? error.error : null;
        // API Gateway's own throttling answers 429 without our JSON body.
        if (error.status === 429 && !(fromApi && 'state' in fromApi)) {
          return { httpStatus: 429, state: 'busy', retryAfterSeconds: 5 };
        }
        return reply(error.status, fromApi);
      }
      return { httpStatus: 0, state: 'unavailable', retryAfterSeconds: null };
    }
  }

  /** The catalog version to read; refreshed at most once per session. */
  private getPointer(): Promise<CatalogPointer> {
    this.pointer ??= this.getJson(`${DATA_ROOT}catalog/current.json`)
      .then(parseCatalogPointer)
      .catch((error: unknown) => {
        this.pointer = undefined;
        throw error;
      });
    return this.pointer;
  }

  /** One shard of the catalog. A missing shard (no game under that prefix) is an empty list. */
  async getCatalogShard(key: string): Promise<CatalogGame[]> {
    if (!/^[a-z0-9]{1,3}$/.test(key)) return [];
    const { version } = await this.getPointer();
    const id = `${version}/${key}`;
    let shard = this.shards.get(id);
    if (!shard) {
      shard = this.getJson(`${DATA_ROOT}catalog/${version}/${key}.json`)
        .then(parseShard)
        .catch((error: unknown) => {
          this.shards.delete(id);
          if (isMissing(error)) return [];
          throw error;
        });
      this.shards.set(id, shard);
    }
    return shard;
  }

  /**
   * The name of any Steam game by id, for direct links to a game without a report. Null when
   * unknown for any reason (an older catalog without the id index answers 403): the page then
   * shows "Steam app {id}".
   */
  async findName(appId: number): Promise<string | null> {
    try {
      const { version } = await this.getPointer();
      const games = parseShard(
        await this.getJson(`${DATA_ROOT}catalog/${version}/ids/${idShard(appId)}.json`),
      );
      return games.find((g) => g.appId === appId)?.name ?? null;
    } catch {
      return null;
    }
  }

  private getJson(url: string): Promise<unknown> {
    return firstValueFrom(this.http.get<unknown>(url));
  }
}

/** S3 through CloudFront answers 404 for a missing key (the distribution may list the bucket). */
function isMissing(error: unknown): boolean {
  return error instanceof HttpErrorResponse && (error.status === 404 || error.status === 403);
}

function reply(httpStatus: number, body: Record<string, unknown> | null): AnalysisReply {
  const state = typeof body?.['state'] === 'string' ? (body['state'] as string) : 'unavailable';
  const retry = body?.['retryAfterSeconds'];
  return {
    httpStatus,
    state,
    retryAfterSeconds: typeof retry === 'number' && retry > 0 ? retry : null,
  };
}
