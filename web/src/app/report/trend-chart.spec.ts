import { ComponentFixture, TestBed } from '@angular/core/testing';

import { MonthPoint } from '../data/contract';
import { TrendChart } from './trend-chart';

const monthly: MonthPoint[] = [
  { month: '2019-03', positive: 90, negative: 10, partial: false },
  { month: '2019-04', positive: 0, negative: 0, partial: false },
  { month: '2019-05', positive: 80, negative: 20, partial: false },
  { month: '2019-06', positive: 5, negative: 5, partial: true },
];

describe('TrendChart', () => {
  let fixture: ComponentFixture<TrendChart>;
  const el = () => fixture.nativeElement as HTMLElement;
  const chart = () => el().querySelector<HTMLElement>('.chart')!;
  const key = async (k: string) => {
    chart().dispatchEvent(
      new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }),
    );
    await fixture.whenStable();
  };

  beforeEach(async () => {
    fixture = TestBed.createComponent(TrendChart);
    fixture.componentRef.setInput('monthly', monthly);
    fixture.componentRef.setInput('asOf', '2019-06-10T12:00:00+00:00');
    await fixture.whenStable();
  });

  it('draws one line segment per run of months with reviews, and a dashed partial link', () => {
    expect(el().querySelectorAll('path.line:not(.partial)').length).toBe(2); // Mar | (Apr: no reviews) | May
    expect(el().querySelectorAll('path.line.partial').length).toBe(1);
    expect(el().querySelectorAll('path.bar').length).toBe(3); // no bar for a month with 0 reviews
  });

  it('fills the area under each run and names the volume peak', () => {
    expect(el().querySelectorAll('path.area').length).toBe(2);
    expect(el().querySelector('.volume-head')?.textContent).toContain('Peak');
  });

  it('describes the chart for screen readers', () => {
    expect(
      el().querySelector(`#${chart().getAttribute('aria-describedby')}`)?.textContent,
    ).toContain('Highest 90% in Mar 2019');
  });

  it('reads months with the keyboard, starting at the latest', async () => {
    chart().dispatchEvent(new Event('focus'));
    await fixture.whenStable();
    expect(el().querySelector('[aria-live]')?.textContent).toContain(
      'Jun 2019 so far: 50% positive, 10 reviews.',
    );

    await key('ArrowLeft');
    await key('ArrowLeft');
    expect(el().querySelector('[aria-live]')?.textContent).toContain('Apr 2019: no reviews');

    await key('Home');
    expect(el().querySelector('.tooltip')?.textContent).toContain('90% positive');
  });

  it('a tap selects the month under the finger, not the latest one', async () => {
    const svg = el().querySelector('svg')!;
    svg.dispatchEvent(new MouseEvent('pointerdown', { clientX: 60, bubbles: true })); // first band starts at x=44
    chart().dispatchEvent(new Event('focus'));
    await fixture.whenStable();

    expect(el().querySelector('[aria-live]')?.textContent).toContain('Mar 2019');
  });

  it('explains the partial month and offers the data as a table', () => {
    expect(el().querySelector('.legend')?.textContent).toContain('data as of Jun 10, 2019');
    expect(el().querySelectorAll('tbody tr').length).toBe(4);
    expect(el().querySelector('tbody tr:nth-child(2) td:last-child')?.textContent).toBe('—');
  });
});
