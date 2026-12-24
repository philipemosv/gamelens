import { Component, input } from '@angular/core';

import { Report, Theme } from '../data/contract';
import { formatDate, formatInteger, formatShare } from '../shared/format';

/**
 * The three main topics of negative and of positive reviews. Named by the review's verdict, not
 * "Complaints" and "Praise": a review that recommends the game can be mostly a warning ("best
 * game ever, most toxic community"), and the theme says what it is about (D-045). Theme text
 * comes from an LLM: rendered with interpolation only, never innerHTML.
 */
@Component({
  selector: 'app-theme-columns',
  template: `
    @if (report().analysis === null) {
      <p class="notice" role="note">
        <strong>Partial report.</strong> The topics of the reviews have not been analysed yet. The
        totals and the chart are complete up to {{ date(report().asOf) }}.
      </p>
    }
    <div class="columns">
      @for (column of columns(); track column.title) {
        <section [attr.aria-labelledby]="column.id">
          <h2 [id]="column.id">{{ column.title }}</h2>
          <p class="lead">{{ column.lead }}</p>
          @if (column.themes.length > 0) {
            <ol>
              @for (theme of column.themes.slice(0, 3); track theme.id) {
                <li>
                  <h3>{{ theme.title }}</h3>
                  <p>{{ theme.summary }}</p>
                  <p class="share">{{ share(theme, column.polarity) }}</p>
                </li>
              }
            </ol>
          } @else {
            <p class="pending">Not analysed yet.</p>
          }
        </section>
      }
    </div>
    @if (report().analysis; as a) {
      <p class="source">
        Themes from {{ int(a.reviewsAnalyzed) }} analysed reviews written between
        {{ date(a.from) }} and {{ date(a.to) }}. Shares are estimates: an AI model labelled a random
        sample of these reviews, so each carries a few points of margin.
      </p>
    }
  `,
  styles: `
    .notice {
      margin: 0 0 16px;
      padding: 12px 16px;
      background: var(--warning-bg);
      border: 1px solid var(--warning-line);
      border-radius: var(--radius);
    }
    .columns {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
      gap: 16px;
    }
    section {
      padding: 20px;
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: var(--radius);
    }
    h2 {
      font-size: 1.25rem;
    }
    .lead {
      margin: 2px 0 14px;
      font-size: 0.875rem;
    }
    ol {
      margin: 0;
      padding: 0;
      list-style: none;
      display: grid;
      gap: 16px;
    }
    h3 {
      font-family: var(--font-body);
      font-size: 1rem;
      font-weight: 600;
    }
    p {
      margin: 4px 0 0;
      color: var(--text-muted);
    }
    .share {
      font-size: 0.875rem;
      font-variant-numeric: tabular-nums;
    }
    .pending {
      margin: 0;
    }
    .source {
      font-size: 0.875rem;
      margin-top: 12px;
    }
  `,
})
export class ThemeColumns {
  readonly report = input.required<Report>();

  protected columns = () => [
    {
      id: 'negative-title',
      title: 'In negative reviews',
      lead: "What players talk about most when they don't recommend the game.",
      polarity: 'negative',
      themes: this.report().complaints,
    },
    {
      id: 'positive-title',
      title: 'In positive reviews',
      lead: 'What players talk about most when they recommend the game.',
      polarity: 'positive',
      themes: this.report().praise,
    },
  ];

  protected share = (theme: Theme, polarity: string) => formatShare(theme.share, polarity);
  protected date = formatDate;
  protected int = formatInteger;
}
