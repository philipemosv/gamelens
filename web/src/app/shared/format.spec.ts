import { formatShare } from './format';

describe('formatShare', () => {
  it('reads as "1 in N" with the exact percentage', () => {
    expect(formatShare(0.24, 'negative')).toBe(
      'Main topic of about 1 in 4 analysed negative reviews (24%)',
    );
    expect(formatShare(0.12, 'positive')).toBe(
      'Main topic of about 1 in 8 analysed positive reviews (12%)',
    );
  });

  it('never says "1 in 0" for very large or tiny shares', () => {
    expect(formatShare(1, 'negative')).toContain('1 in 1 ');
    expect(formatShare(0, 'negative')).toContain('(0%)');
  });
});
