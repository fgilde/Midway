// Takes screenshots of the main screens against a running UI (dev server or a Midway/mock server).
//   BASE_URL=http://localhost:5173 node scripts/screenshots.mjs [scene ...]
// Writes screenshots/*.png and fails on console errors.
import { chromium } from "playwright";
import fs from "node:fs";

const base = process.env.BASE_URL ?? "http://localhost:5173";
const only = process.argv.slice(2);
fs.mkdirSync("screenshots", { recursive: true });
const errors = [];

const browser = await chromium.launch();
async function open(lang = "en", width = 1440, height = 900) {
  const ctx = await browser.newContext({ viewport: { width, height }, locale: lang === "de" ? "de-DE" : "en-US" });
  await ctx.addInitScript(l => localStorage.setItem("midway.lang", l), lang);
  const page = await ctx.newPage();
  // 401s are expected around sign-in; anything else logged as an error fails the run.
  page.on("console", m => { if (m.type() === "error" && !m.text().includes("401")) errors.push(m.text()); });
  page.on("pageerror", e => errors.push(String(e)));
  await page.goto(base);
  return page;
}
const shot = (page, name) => page.screenshot({ path: `screenshots/${name}.png` });
const api = (page, method, path, body) => page.evaluate(([m, p, b]) =>
  fetch(p, { method: m, headers: { "Content-Type": "application/json" }, body: b ? JSON.stringify(b) : undefined }).then(r => r.status), [method, path, body]);

const scenes = {
  async traffic() {
    const page = await open();
    await page.locator(".row").first().waitFor();
    await page.locator(".row", { hasText: "/orders?page=2" }).first().click();
    await page.getByRole("tab", { name: /Response/ }).click();
    await page.waitForTimeout(400);
    await shot(page, "01-traffic-response");
    await page.getByRole("tab", { name: /Cookies/ }).click();
    await shot(page, "02-insights");
    await page.getByRole("tab", { name: /Timing/ }).click();
    await shot(page, "03-timing");
  },
  async upload() {
    const page = await open();
    await page.locator(".row", { hasText: "/upload" }).first().click();
    await page.getByRole("tab", { name: /^Request/ }).click();
    await page.waitForTimeout(300);
    await page.locator(".detail").evaluate(el => el.scrollTo(0, 400));
    await shot(page, "04-multipart");
  },
  async filter() {
    const page = await open();
    await page.locator(".row").first().waitFor();
    await page.keyboard.press("/");
    await page.keyboard.type("status>=400 or (method:POST path:/orders/**) stauts:5");
    await page.waitForTimeout(700);
    await page.getByRole("button", { name: /Builder/ }).click();
    await page.waitForTimeout(500);
    await shot(page, "05-filter-builder");
    await page.keyboard.press("Escape");
    const input = page.getByLabel("Filter", { exact: true });
    await input.fill("status>= or (");
    await page.waitForTimeout(500);
    await shot(page, "06-filter-error");
  },
  async rules() {
    const page = await open();
    await page.getByRole("button", { name: /Rules/ }).first().click();
    await page.locator(".rule", { hasText: "Slow users" }).click();
    await page.waitForTimeout(400);
    await shot(page, "07-rules");
    await page.getByRole("button", { name: "Close" }).first().click();
    await page.locator(".tpl", { hasText: "Mock endpoint" }).click();
    await page.locator(".monaco-editor").first().waitFor({ timeout: 15000 });
    await page.waitForTimeout(500);
    await shot(page, "08-rule-template");
  },
  async paused() {
    const page = await open();
    await page.locator(".row").first().waitFor();
    await api(page, "PUT", "api/settings", { maxExchanges: 5000, maxBodyBytes: 2097152, breakAll: true, breakpointTimeoutSeconds: 30, ignoreUpstreamCertificateErrors: true, recording: true });
    await page.locator(".pausedBadge").waitFor({ timeout: 15000 });
    await page.locator(".pausedBadge").click();
    await page.locator(".monaco-editor").first().waitFor({ timeout: 15000 }).catch(() => {});
    await page.waitForTimeout(800);
    await shot(page, "09-paused");
    await page.keyboard.press("Shift+F8");
    await api(page, "PUT", "api/settings", { maxExchanges: 5000, maxBodyBytes: 2097152, breakAll: false, breakpointTimeoutSeconds: 120, ignoreUpstreamCertificateErrors: true, recording: true });
    await page.waitForTimeout(500);
    await page.keyboard.press("Shift+F8");
  },
  async german() {
    const page = await open("de");
    await page.locator(".row", { hasText: "/charges" }).first().click();
    await page.waitForTimeout(400);
    await shot(page, "10-german");
    await page.getByRole("button", { name: "Einstellungen" }).click();
    await page.waitForTimeout(300);
    await shot(page, "11-settings-de");
  },
  async dialogs() {
    const page = await open();
    await page.locator(".lchip").first().waitFor();
    await page.getByRole("button", { name: "Listener", exact: true }).click();
    await page.getByText("capture", { exact: true }).last().click();
    await page.locator(".monaco-editor").first().waitFor({ timeout: 15000 });
    await page.waitForTimeout(300);
    await shot(page, "12-listener-dialog");
    await page.keyboard.press("Escape");
    await page.getByRole("button", { name: /Compose/ }).click();
    await page.waitForTimeout(600);
    await shot(page, "13-compose");
  },
  async narrow() {
    const page = await open("de", 1000, 760);
    await page.locator(".row", { hasText: "/ws/chat" }).first().click();
    await page.getByRole("tab", { name: /Frames/ }).click();
    await page.waitForTimeout(300);
    await shot(page, "14-narrow-frames");
  },
  async empty() { // run against MOCK_EMPTY=1 MOCK_QUIET=1
    const page = await open();
    await page.locator(".empty h2").waitFor();
    await shot(page, "15-empty");
  },
  async login() { // run against MOCK_AUTH=1
    const page = await open("de");
    await page.locator(".login-card").waitFor();
    await page.getByLabel("Benutzer").fill("viewer");
    await page.getByLabel("Passwort").fill("nope");
    await page.getByRole("button", { name: "Anmelden" }).click();
    await page.locator(".ferr").waitFor();
    await shot(page, "16-login");
    await page.getByLabel("Passwort").fill("viewer");
    await page.getByRole("button", { name: "Anmelden" }).click();
    await page.locator(".row").first().waitFor();
    await page.waitForTimeout(500);
    await shot(page, "17-viewer");
  },
};

for (const [name, run] of Object.entries(scenes)) {
  if (only.length ? !only.includes(name) : name === "empty" || name === "login") continue;
  try { await run(); console.log("ok", name); } catch (e) { console.error("FAIL", name, e.message); process.exitCode = 1; }
}
await browser.close();
if (errors.length) { console.error("console errors:\n" + [...new Set(errors)].join("\n")); process.exitCode = 1; }
