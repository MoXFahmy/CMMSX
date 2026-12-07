/**
 * 0.43.0 (D38): whether a chart may animate. True for people; false in an automated browser (the help capture's Chromium sets
 * `navigator.webdriver`), so a help picture never catches a chart half-drawn. The Mantine charts the app draws already keep their series
 * still (chartMotion.test.ts pins that); a chart that wants motion asks this first, and the same test refuses any other way of turning it on.
 */
export const chartAnimation = (): boolean => !(typeof navigator !== 'undefined' && navigator.webdriver);
