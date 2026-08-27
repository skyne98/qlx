export function computeB(x: number): number {
  if (x > 0) {
    if (x > 100) {
      const y = x * 2;
      return y > 10 ? y : 0;
    }
  } else if (x === 0) {
    return 0;
  }
  return -1;
}
