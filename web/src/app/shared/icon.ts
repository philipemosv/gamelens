import { Component, input } from '@angular/core';

/** Stroke icons drawn for the redesign; decorative only (the text next to them carries the meaning). */
const PATHS = {
  logo: 'M16 16l5 5M8 13v-2M11 13V7.5M14 13v-4',
  search: 'M16 16l5 5',
  'thumb-up':
    'M7 11v9H3v-9zM7 11l4-8c2 0 3 1 3 3l-1 4h6c1.5 0 2.3 1 2 2.5l-1.5 6c-.3 1-1 1.5-2 1.5H7',
  'thumb-down':
    'M17 13V4h4v9zM17 13l-4 8c-2 0-3-1-3-3l1-4H5c-1.5 0-2.3-1-2-2.5l1.5-6c.3-1 1-1.5 2-1.5H17',
  clock: 'M12 7v5l3 2',
  alert: 'M12 4l9 16H3zM12 10v4M12 17v.5',
  info: 'M12 11v5M12 8v.5',
  check: 'M5 12.5l4.5 4.5L19 7.5',
  busy: 'M4 12a8 8 0 0 1 14-5.3M20 12a8 8 0 0 1-14 5.3M18 3v4h-4M6 21v-4h4',
} as const;

/** Icons that add a circle around their path. */
const CIRCLES: Partial<Record<IconName, [number, number, number]>> = {
  logo: [10.5, 10.5, 7.5],
  search: [10.5, 10.5, 7],
  clock: [12, 12, 9],
  info: [12, 12, 9],
};

export type IconName = keyof typeof PATHS;

@Component({
  selector: 'app-icon',
  template: `
    <svg
      aria-hidden="true"
      [attr.width]="size()"
      [attr.height]="size()"
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      [attr.stroke-width]="weight()"
      stroke-linecap="round"
      stroke-linejoin="round"
    >
      @if (circle(); as c) {
        <circle [attr.cx]="c[0]" [attr.cy]="c[1]" [attr.r]="c[2]" />
      }
      <path [attr.d]="path()" />
    </svg>
  `,
  styles: `
    :host {
      display: inline-flex;
      flex: none;
    }
  `,
})
export class Icon {
  readonly name = input.required<IconName>();
  readonly size = input(24);
  readonly weight = input(2);

  protected path = () => PATHS[this.name()];
  protected circle = () => CIRCLES[this.name()] ?? null;
}
