// Screenshot an HTML file: node shoot.js page.html out.png
const { chromium } = require('playwright');
const path = require('path');

(async () => {
  const [src, out] = process.argv.slice(2);
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1320, height: 640 }, deviceScaleFactor: 2 });
  await page.goto('file://' + path.resolve(src));
  await page.waitForTimeout(300);
  const box = await page.evaluate(() => {
    const r = document.body.getBoundingClientRect();
    return { w: Math.ceil(document.body.scrollWidth), h: Math.ceil(r.height) };
  });
  await page.screenshot({ path: out, clip: { x: 0, y: 0, width: Math.min(box.w, 1320), height: box.h } });
  await browser.close();
})();
