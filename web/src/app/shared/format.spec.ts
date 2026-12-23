import { formatShare } from './format';

describe('formatShare', () => {
  it('reads small shares as "1 in N" with the exact percentage', () => {
    expect(formatShare(0.24, 'negative')).toBe(
      'Main topic of about 1 in 4 analysed negative reviews (24%)',
    );
    expect(formatShare(0.113, 'negative')).toBe(
      'Main topic of about 1 in 9 analysed negative reviews (11%)',
    );
  });

  it('reads large shares as the nearest simple fraction, never "1 in 1"', () => {
    expect(formatShare(0.763, 'positive')).toBe(
      'Main topic of about 3 in 4 analysed positive reviews (76%)',
    );
    expect(formatShare(0.471, 'negative')).toContain('about 1 in 2 ');
    expect(formatShare(0.6, 'negative')).toContain('about 3 in 5 ');
    expect(formatShare(0.4, 'negative')).toContain('about 2 in 5 ');
  });

  it('says "nearly all" from 90% and never "1 in 0" for tiny shares', () => {
    expect(formatShare(0.95, 'positive')).toBe(
      'Main topic of nearly all analysed positive reviews (95%)',
    );
    expect(formatShare(0, 'negative')).toContain('(0%)');
  });
});
