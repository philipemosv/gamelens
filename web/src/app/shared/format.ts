// All formatting in one place, fixed to en-US (the UI language), never the browser locale.
const integerFormat = new Intl.NumberFormat('en-US');
const compactFormat = new Intl.NumberFormat('en-US', {
  notation: 'compact',
  maximumFractionDigits: 1,
});
const monthNames = [
  'Jan',
  'Feb',
  'Mar',
  'Apr',
  'May',
  'Jun',
  'Jul',
  'Aug',
  'Sep',
  'Oct',
  'Nov',
  'Dec',
];

export const formatInteger = (n: number): string => integerFormat.format(n);

export const formatCompact = (n: number): string => compactFormat.format(n);

/** One decimal, dropping a trailing ".0": 93.9 → "93.9%", 94 → "94%". */
export const formatPercent = (n: number): string => `${Number.isInteger(n) ? n : n.toFixed(1)}%`;

/** "2019-04" → "Apr 2019". */
export function formatMonth(month: string): string {
  const [year, m] = month.split('-');
  return `${monthNames[Number(m) - 1]} ${year}`;
}

/** "2019-03-21" → "Mar 21, 2019". Parsed by hand: no timezone shift from Date. */
export function formatDate(isoDate: string): string {
  const [year, m, d] = isoDate.slice(0, 10).split('-');
  return `${monthNames[Number(m) - 1]} ${Number(d)}, ${year}`;
}
