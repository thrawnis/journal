// Makes the home-screen icons from public/icon.svg: apple-touch-icon.png (180 px) and icon-maskable-512.png.
// Both are full squares with no transparency (iOS and Android round the corners themselves); the artwork
// already sits inside the maskable safe zone. Needs Playwright (installed here or globally, with NODE_PATH):
//   NODE_PATH=$(npm root -g) node scripts/make-icons.mjs        (run again whenever icon.svg changes)
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';

const { chromium } = createRequire(import.meta.url)('playwright');

const pub = fileURLToPath(new URL('../public/', import.meta.url));
const svg = readFileSync(pub + 'icon.svg', 'utf8').replace(/\srx="[^"]*"/, '');   // square corners

const browser = await chromium.launch();
try {
  for (const [name, size] of [['apple-touch-icon.png', 180], ['icon-maskable-512.png', 512]]) {
    const page = await browser.newPage({ viewport: { width: size, height: size }, deviceScaleFactor: 1 });
    await page.setContent(`<html><body style="margin:0">${svg.replace('<svg ', `<svg width="${size}" height="${size}" `)}</body></html>`);
    await page.screenshot({ path: pub + name, clip: { x: 0, y: 0, width: size, height: size } });
    await page.close();
    console.log('wrote public/' + name);
  }
} finally {
  await browser.close();
}
