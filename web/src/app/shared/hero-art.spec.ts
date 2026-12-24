import { TestBed } from '@angular/core/testing';

import { HeroArt } from './hero-art';

describe('HeroArt', () => {
  it("shows Steam's key art, and drawn shapes when Steam has none", async () => {
    const fixture = TestBed.createComponent(HeroArt);
    fixture.componentRef.setInput('appId', 504230);
    await fixture.whenStable();
    const host = fixture.nativeElement as HTMLElement;

    const img = host.querySelector('img')!;
    expect(img.getAttribute('src')).toBe('/store_item_assets/steam/apps/504230/library_hero.jpg');
    expect(img.getAttribute('alt')).toBe('');

    img.dispatchEvent(new Event('error'));
    await fixture.whenStable();
    expect(host.querySelector('img')).toBeNull();
    expect(host.querySelector('svg')).not.toBeNull();
  });
});
