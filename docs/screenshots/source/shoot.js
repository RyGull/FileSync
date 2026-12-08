// Renders the README mockups: node shoot.js <abs path to mockups.html> <output dir> 2
// Needs Playwright with Chromium. The mockups copy MainForm, PreviewForm and PairEditForm by hand: update them when those change.
const { chromium } = require('playwright');
(async () => {
  const [html, out, scale] = process.argv.slice(2);
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1200, height: 800 }, deviceScaleFactor: Number(scale) });
  await page.goto('file://' + html);
  await page.evaluate(() => document.fonts.ready);
  for (const id of ['main', 'preview', 'pair', 'tray'])
    await page.locator('#' + id).screenshot({ path: `${out}/${id}.png`, omitBackground: true });
  await browser.close();
})();
