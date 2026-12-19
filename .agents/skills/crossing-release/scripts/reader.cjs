// Serve only the four supplied files in memory. No server, network or host file access.
const strict = require("node:assert/strict");
const fs = require("node:fs");
const {paths, versions, pages, rows, commit, version, protocol} = JSON.parse(fs.readFileSync(0, "utf8"));
const {chromium} = require(paths.playwright);
const origin = "https://reader.invalid/";
const live = rows.filter(r => r[8] === "True");
const setup = rows.filter(r => r[8] === "False");

async function verify() {
  const browser = await chromium.launch({headless:true, executablePath:paths.chromium,
    args:["--disable-gpu", "--disable-background-networking", "--disable-sync",
          "--disable-component-update", "--no-first-run", "--host-resolver-rules=MAP * ~NOTFOUND"]});
  try {
    strict.equal(browser.version(), versions.chromium, "Wrong browser version");
    const context = await browser.newContext({offline:true, serviceWorkers:"block", acceptDownloads:false});
    const errors = [];
    await context.route("**/*", async route => {
      const request = route.request();
      const name = request.url().slice(origin.length);
      if (!request.url().startsWith(origin) || !Object.hasOwn(pages, name) || request.method() !== "GET") {
        errors.push("Blocked external or unknown request");
        return route.abort();
      }
      return route.fulfill({contentType:name.endsWith(".html") ? "text/html; charset=utf-8" : "text/plain",
                            body:pages[name]});
    });
    await context.routeWebSocket(/.*/, socket => {
      errors.push("Blocked WebSocket");
      socket.close();
    });
    const page = await context.newPage();
    page.setDefaultTimeout(5000);
    page.on("popup", pop => { errors.push("Unexpected popup"); pop.close(); });
    page.on("pageerror", err => errors.push(err.message));
    page.on("console", msg => { if (msg.type() === "error") errors.push(msg.text()); });
    page.on("requestfailed", () => errors.push("Blocked or failed request"));
    const links = new Set();
    const widths = [390, 1280, 1440];
    async function inspect(name) {
      const info = await page.evaluate(() => ({
        ids: Array.from(document.querySelectorAll("[id]"), n => n.id),
        links: Array.from(document.links, a => a.getAttribute("href")),
        body: document.body.innerText,
      }));
      strict.ok(info.body.match(/\b[a-f0-9]{7,40}\b/g)?.includes(commit), "Missing build on " + name);
      strict.equal(new Set(info.ids).size, info.ids.length, "Duplicate fragment");
      for (const href of info.links) {
        strict.ok(href.startsWith("#") ? info.ids.includes(href.slice(1)) : Object.hasOwn(pages, href),
                  "Broken or escaping link: " + href);
        links.add(href);
      }
      for (const width of widths) {
        await page.setViewportSize({width, height:900});
        strict.ok(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth &&
          [...document.querySelectorAll("nav a,button,input,select,article,h1")].every(node => {
            const rect = node.getBoundingClientRect();
            if (!node.checkVisibility({opacityProperty:true, visibilityProperty:true})) return false;
            return rect.width > 0 && rect.height > 0 && rect.left >= 0 && rect.right <= innerWidth + 1;
          })), "Reader layout overflow or hidden control on " + name + " at " + width);
      }
      strict.deepEqual(errors, []);
      return info.body;
    }
    await page.goto(origin + "review.html");
    const body = await inspect("review.html");
    for (const label of ["HQ and crew", "Direct", "Cautious", protocol, "0.1°", rows.find(r => r[2] === "capacity")[4] + " mobile"])
      strict.ok(body.includes(label), "Missing " + label);
    await page.locator("nav a[href='#save-and-replay-a-match']").click();
    const save = await page.locator("section#save-and-replay-a-match").innerText();
    for (const item of ["F5", "Name save…", "Saves & replays", "Resume solo", "Practice · West"])
      strict.ok(save.includes(item), "Missing " + item);
    await page.locator("nav a[href='settings.html']").click();
    const text = await inspect("settings.html");
    for (const file of Object.keys(pages)) strict.ok(links.has(file), "Missing link to " + file);
    for (const label of ["Name save…", "Rules v" + version, rows.length + " settings",
                         live.length + " can change", "remaining " + setup.length + " apply"])
      strict.ok(text.includes(label), "Wrong settings summary: " + label);
    const embedded = await page.evaluate(() => items);
    strict.deepEqual(embedded, rows, "Embedded catalogue differs from export");
    async function articles(expected) {
      const actual = await page.locator("main article").evaluateAll(nodes =>
        nodes.map(n => [n.querySelector("strong small").textContent, n.querySelector("b").textContent]));
      strict.equal(actual.length, expected.length, "Wrong number of visible settings");
      expected.forEach((r, i) => {
        strict.equal(actual[i][0], r[2], "Wrong visible key");
        strict.equal(actual[i][1].match(/^-?\d+/)?.[0], r[4], "Wrong visible default for " + r[2]);
      });
    }
    await articles(rows);
    await page.selectOption("#phase", "Live");
    await articles(live);
    await page.selectOption("#phase", "Setup only");
    await articles(setup);
    await page.selectOption("#phase", "All");
    await page.fill("#q", "outerLimit");
    await articles(rows.filter(r => r[2] === "outerLimit"));
    await page.locator("nav a[href='review.html']").click();
    strict.equal(page.url(), origin + "review.html");
    for (const name of ["catalogue.tsv", "rules.txt"]) {
      const response = await page.goto(origin + name);
      strict.ok(response.ok(), "Missing local export " + name);
      strict.equal(await response.text(), pages[name], "Changed local export " + name);
    }
    strict.deepEqual(errors, []);
    console.log(JSON.stringify({commit, version, settings:rows.length, live:live.length, setup:setup.length,
                                links:links.size, widths}));
  } finally {
    await browser.close();
  }
}
verify().catch(err => { console.error(err.message); process.exitCode = 1; });
