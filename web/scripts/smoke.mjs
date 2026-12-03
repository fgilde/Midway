// End-to-end smoke test against a running Midway (or the mock): creates a capture listener through
// the UI, sends requests to it, filters, pauses one at a breakpoint and continues it with F8.
//   BASE_URL=http://localhost:4180 PORT=9311 node scripts/smoke.mjs
import { chromium } from "playwright";
import fs from "node:fs";

const base = process.env.BASE_URL ?? "http://localhost:4180";
const port = Number(process.env.PORT ?? 9311);
const listenerUrl = `http://127.0.0.1:${port}`;
fs.mkdirSync("screenshots", { recursive: true });
const errors = [];
const step = s => console.log("·", s);

const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, locale: "en-US" });
await page.addInitScript(() => localStorage.setItem("midway.lang", "en"));
page.on("console", m => { if (m.type() === "error") errors.push(m.text()); });
page.on("pageerror", e => errors.push(String(e)));

try {
  await page.goto(base);
  await page.locator(".status.live").waitFor({ timeout: 15000 });

  step("create a capture listener");
  await page.getByRole("button", { name: /^(Listener|Add listener)$/ }).first().click();
  await page.getByLabel("Name").fill(`smoke-${port}`);
  await page.getByRole("radio", { name: "capture" }).click();
  await page.getByRole("spinbutton", { name: "Port" }).fill(String(port));
  await page.getByRole("button", { name: "Create and start" }).click();
  await page.locator(".lchip", { hasText: `smoke-${port}` }).waitFor({ timeout: 10000 });

  step("send traffic");
  await fetch(`${listenerUrl}/hello?x=1`, { method: "POST", headers: { "Content-Type": "application/json", Authorization: "Basic " + btoa("ada:secret") }, body: JSON.stringify({ hello: "world", n: [1, 2, 3] }) });
  await fetch(`${listenerUrl}/items/42`, { headers: { Cookie: "a=1; b=2" } });
  await page.locator(".row", { hasText: "/hello" }).first().waitFor({ timeout: 10000 });
  await page.locator(".row", { hasText: "/hello" }).first().click();
  await page.locator(".url", { hasText: "/hello" }).waitFor();
  await page.getByRole("tab", { name: /^Request/ }).click();
  await page.locator("pre.code", { hasText: "world" }).waitFor();
  await page.screenshot({ path: "screenshots/smoke-detail.png" });

  step("filter on the server");
  await page.keyboard.press("/");
  await page.keyboard.type("method:POST path:/hello");
  await page.waitForFunction(() => document.querySelector(".count")?.textContent?.includes("/"), null, { timeout: 5000 });
  await page.waitForTimeout(600);
  const count = await page.locator(".count").innerText();
  const expected = await page.evaluate(() => fetch("api/exchanges?filter=" + encodeURIComponent("method:POST path:/hello")).then(r => r.json()).then(l => l.length));
  if (!expected || !count.startsWith(`${expected} /`)) throw new Error(`filter count: ${count}, server says ${expected}`);
  await page.getByLabel("Clear filter (Esc)").click();

  step("pause with a rule and continue with F8");
  await page.getByRole("button", { name: /Rules/ }).first().click();
  await page.locator(".tpl", { hasText: "Pause on" }).click();
  const when = page.getByLabel("When", { exact: true });
  await when.fill(`listener:smoke-${port} path:/pause`);
  await page.getByRole("button", { name: "Save" }).click();
  await page.locator(".rule", { hasText: "Pause on" }).waitFor();
  await page.getByRole("button", { name: /Traffic/ }).click();
  const pending = fetch(`${listenerUrl}/pause`).then(r => r.status);
  await page.locator(".pausedBadge").waitFor({ timeout: 10000 });
  await page.locator(".pausedBadge").click();
  await page.locator(".bp").waitFor();
  await page.screenshot({ path: "screenshots/smoke-paused.png" });
  await page.keyboard.press("F8");
  const status = await pending;
  if (status !== 200) throw new Error(`paused request answered ${status}`);

  step("clean up");
  await page.getByRole("button", { name: /Rules/ }).first().click();
  await page.locator(".rule", { hasText: "Pause on" }).click();
  page.once("dialog", d => d.accept());
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  await page.getByRole("button", { name: /Traffic/ }).click();
  await page.locator(".lchip", { hasText: `smoke-${port}` }).locator(".more").click();
  page.once("dialog", d => d.accept());
  await page.getByRole("menuitem", { name: "Delete" }).click();
  await page.locator(".lchip", { hasText: `smoke-${port}` }).waitFor({ state: "detached" });
  console.log("smoke ok");
} catch (e) {
  await page.screenshot({ path: "screenshots/smoke-fail.png" });
  console.error("FAIL:", e.message);
  process.exitCode = 1;
}
await browser.close();
if (errors.length) { console.error("console errors:\n" + [...new Set(errors)].join("\n")); process.exitCode = 1; }
