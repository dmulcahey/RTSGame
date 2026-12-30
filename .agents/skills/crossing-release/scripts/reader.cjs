// Serve only the four supplied files in memory. No server, network or host file access.
const strict = require("node:assert/strict");
const fs = require("node:fs");
// Each marked paragraph states one standard upper bound. The meaning belongs
// to the key, not to a neighbouring sentence or a label supplied by the page.
const perSeat = "(?:per (?:player|side|seat)|for each (?:player|side|seat))";
const ruleFacts = {
  outerLimit: {
    unit: "(?:outer|field)(?: bridge)? permits?",
    scope: "(?:per match|across the (?:match|map)|matchwide|map-wide)",
  },
  capacity: {
    unit: "mobile (?:crews?|units?)",
    scope: perSeat,
    section: "build-on-the-ground-you-choose",
  },
  siteLimit: {
    unit: "ground sites?",
    scope: perSeat,
    section: "build-on-the-ground-you-choose",
  },
};
const pageFacts = {
  "review.html": ["outerLimit", "capacity", "siteLimit"],
  "settings.html": ["outerLimit"],
};

function claimPattern({unit, scope}) {
  const upperBound = "(?:up to|at most|no more than)";
  const statement = "(?:(?:the )?standard(?: settings)? (?:allows?|permits?) " + upperBound +
    "|(?:the )?standard (?:shared )?(?:limit|cap|maximum)(?::| is))";
  return new RegExp(String.raw`^${statement} (\d+(?:,\d{3})*) ${unit} ${scope}\.?$`, "i");
}
const claims = Object.fromEntries(Object.entries(ruleFacts).map(([key, rule]) => [key, claimPattern(rule)]));

async function verifyRuleFacts(page, name, rows) {
  const fields = await page.locator("[data-crossing-rule]").evaluateAll(nodes => nodes.map(node => ({
    key: node.getAttribute("data-crossing-rule"),
    tag: node.localName,
    text: node.innerText,
    section: node.closest("section")?.id,
    inCatalogue: Boolean(node.closest("article")),
    visible: node.checkVisibility({opacityProperty:true, visibilityProperty:true}) &&
      Array.from(node.getClientRects()).some(rect =>
        rect.width > 0 && rect.height > 0 && rect.left >= 0 && rect.right <= innerWidth + 1),
  })));
  strict.deepEqual(fields.map(field => field.key).sort(), [...pageFacts[name]].sort(),
                   "Missing, duplicate or unexpected guide rule fields");
  for (const field of fields) {
    const {key} = field;
    const rule = ruleFacts[key];
    strict.ok(field.tag === "p" && field.visible && !field.inCatalogue &&
              (!rule.section || field.section === rule.section), "Guide rule is hidden or misplaced: " + key);
    const value = rows.find(row => row[2] === key)?.[4];
    strict.ok(value, "Missing setting " + key);
    const number = field.text.replace(/\s+/g, " ").trim().match(claims[key])?.[1];
    strict.ok(number === value || number === Number(value).toLocaleString("en-US"),
              "Wrong visible guide rule for " + key);
  }
}

async function verify() {
  // Only process the checked in-memory handoff in the reader's disposable profile.
  strict.equal(process.argv.length, 2);
  strict.equal(process.env.HOME, process.cwd());
  strict.equal(process.env.TMPDIR, process.cwd());
  const {schema, paths, versions, pages, rows, commit, version, protocol} = JSON.parse(fs.readFileSync(0, "utf8"));
  strict.equal(schema, 1);
  strict.deepEqual(Object.keys(pages).sort(), ["catalogue.tsv", "review.html", "rules.txt", "settings.html"]);
  strict.match(commit, /^[0-9a-f]{7,40}$/);
  strict.match(protocol, /^DL[0-9]{2}$/);
  strict.ok(Number.isSafeInteger(version) && version > 0 && Array.isArray(rows) && rows.length);
  const {chromium} = require(paths.playwright);
  const origin = "https://reader.invalid/";
  const live = rows.filter(r => r[8] === "True");
  const setup = rows.filter(r => r[8] === "False");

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
        await verifyRuleFacts(page, name, rows);
      }
      strict.deepEqual(errors, []);
      return info.body;
    }
    await page.goto(origin + "review.html");
    const body = await inspect("review.html");
    // Published fragments are navigation targets. Heading text and HTML spelling may change.
    const anchors = ["keep-a-map", "your-first-delivery", "build-on-the-ground-you-choose", "field-operations",
      "open-a-route", "work-the-coast", "command-panels", "selection-and-camera", "choose-a-map-and-opponent",
      "watch-a-simulation", "save-and-replay-a-match", "field-rendering", "rules-and-inspection"];
    const sections = await page.locator("section").evaluateAll(nodes => nodes.map(node =>
      node.checkVisibility({opacityProperty:true, visibilityProperty:true}) &&
      node.innerText.trim() ? node.id : null));
    strict.deepEqual(sections, anchors, "Missing or changed guide sections");
    strict.deepEqual(await page.locator("nav a[href^='#']").evaluateAll(nodes =>
      nodes.map(node => node.hash.slice(1))), anchors, "Wrong guide navigation");
    strict.deepEqual([...new Set(body.match(/\bDL[0-9]+\b/g))], [protocol], "Wrong visible protocol");

    for (const label of ["HQ and crew", "Direct", "Cautious", "0.1°"])
      strict.ok(body.includes(label), "Missing " + label);
    await page.locator("nav a[href='#save-and-replay-a-match']").click();
    const save = await page.locator("section#save-and-replay-a-match").innerText();
    for (const item of ["F5", "Name save…", "Saves & replays", "Resume solo"])
      strict.ok(save.includes(item), "Missing " + item);
    const practice = save.match(/\bPractice · [\w-]+/g) || [];
    strict.ok(practice.length && practice.every(label => label === "Practice · P1"), "Wrong practice label");
    await page.locator("nav a[href='settings.html']").click();
    const text = await inspect("settings.html");
    for (const file of Object.keys(pages)) strict.ok(links.has(file), "Missing link to " + file);
    strict.ok(text.includes("Name save…"), "Missing save control");
    for (const [name, pattern, expected] of [
      ["version", /\bRules\s+v(\d+)\b/gi, version],
      ["count", /\b(\d+)\s+settings\b/gi, rows.length],
      ["live", /\b(\d+)\s+(?:can change|live)\b/gi, live.length],
      ["setup", /\b(?:remaining\s+)?(\d+)\s+(?:apply at setup|setup[- ]only)\b/gi, setup.length]]) {
      const shown = Array.from(text.matchAll(pattern), match => match[1]);
      strict.ok(shown.length && shown.every(n => n === String(expected)), "Wrong settings summary: " + name);
    }
    const embedded = await page.evaluate(() => items);
    strict.deepEqual(embedded, rows, "Embedded catalogue differs from export");
    async function articles(expected) {
      const actual = await page.locator("main article").evaluateAll(nodes =>
        nodes.map(n => [n.querySelector("strong small").textContent, n.querySelector("b").textContent]));
      strict.equal(actual.length, expected.length, "Wrong number of visible settings");
      expected.forEach((r, i) => {
        strict.equal(actual[i][0], r[2], "Wrong visible key");
        strict.equal(actual[i][1].match(/^-?\d+(?!\d|[.,]\d)/)?.[0], r[4], "Wrong visible default for " + r[2]);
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
if (require.main === module) {
  verify().catch(err => { console.error(err.message); process.exitCode = 1; });
}
module.exports = {verifyRuleFacts};
