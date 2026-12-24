import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { App } from './app';

@Component({ template: '' })
class Blank {}

async function render() {
  await TestBed.configureTestingModule({
    imports: [App],
    providers: [
      provideRouter([
        { path: '', component: Blank, data: { dark: true } },
        { path: 'games/:appId', component: Blank },
      ]),
    ],
  }).compileComponents();
  const fixture = TestBed.createComponent(App);
  await fixture.whenStable();
  return fixture;
}

describe('App', () => {
  it('shows the footer required by the Steam terms', async () => {
    const fixture = await render();

    expect((fixture.nativeElement as HTMLElement).querySelector('footer')?.textContent).toContain(
      'Public Steam data. Not affiliated with Valve. No accounts, cookies or tracking.',
    );
  });

  it('links back to the search everywhere but on the search page itself', async () => {
    const fixture = await render();
    const page = fixture.nativeElement as HTMLElement;

    await TestBed.inject(Router).navigateByUrl('/');
    await fixture.whenStable();
    expect(page.querySelector('.search-link')).toBeNull();

    await TestBed.inject(Router).navigateByUrl('/games/1');
    await fixture.whenStable();
    expect(page.querySelector('.search-link')?.textContent).toContain('Search games');
  });
});
