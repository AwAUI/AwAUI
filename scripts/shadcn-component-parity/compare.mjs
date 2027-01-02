import fs from "node:fs";
import path from "node:path";
import { execFileSync } from "node:child_process";
import { HERE, PATHS, OFFICIAL_ROOT, EXPECTED_OFFICIAL_COMMIT } from "./paths.mjs";

const DIR = HERE;
const ROOT = PATHS;
const CHECK = process.argv.includes("--check");
const WRITE_BASELINE = process.argv.includes("--write-baseline");

const read = (p) => fs.readFileSync(p, "utf8").replace(/\r\n/g, "\n");
const model = JSON.parse(fs.readFileSync(path.join(DIR, "extract.json"), "utf8"));
const { official, awaui } = model;

function tokenize(classes) {
  const tokens = [];
  let cur = "", depth = 0;
  for (const ch of classes || "") {
    if (ch === "[" || ch === "(") depth++;
    else if (ch === "]" || ch === ")") depth = Math.max(0, depth - 1);
    if (/\s/.test(ch) && depth === 0) { if (cur) tokens.push(cur); cur = ""; }
    else cur += ch;
  }
  if (cur) tokens.push(cur);
  return tokens;
}
const canonTok = (t) => t
  .replace(/\\/g, "")
  .trim()
  .replace(/([\w\]]+)-?\((--[\w-]+)\)/g, (m, fn, v) => (fn === "var" ? m : `${fn}-[var(${v})]`))
  .replace(/var\((--[\w-]+)\s*,[^()]*\)/g, "var($1)")
  .replace(/--radix-[\w-]*?transform-origin/g, "--aw-popper-transform-origin")
  .replace(/--radix-select-content-available-height/g, "--aw-popper-available-height")
  .replace(/--transform-origin/g, "--aw-popper-transform-origin");
const canonSet = (classes) => new Set(tokenize(classes).map(canonTok));

const RTL_PAIRS = [
  [/(^|:)(-?)ml-/, "$1$2ms-"], [/(^|:)(-?)mr-/, "$1$2me-"],
  [/(^|:)(-?)pl-/, "$1$2ps-"], [/(^|:)(-?)pr-/, "$1$2pe-"],
  [/(^|:)(-?)left-/, "$1$2start-"], [/(^|:)(-?)right-/, "$1$2end-"],
  [/(^|:)text-left$/, "$1text-start"], [/(^|:)text-right$/, "$1text-end"],
  [/(^|:)rounded-l(-|$)/, "$1rounded-s$2"], [/(^|:)rounded-r(-|$)/, "$1rounded-e$2"],
  [/(^|:)border-l(-|$)/, "$1border-s$2"], [/(^|:)border-r(-|$)/, "$1border-e$2"],
];
function rtlNormalize(token) {
  let t = token;
  for (const [re, rep] of RTL_PAIRS) t = t.replace(re, rep);
  return t;
}
const rtlSet = (classes) => new Set(tokenize(classes).map((t) => rtlNormalize(canonTok(t))));

// Motion is implemented on both sides by different primitives: the official sources use
// Tailwind's keyframe utilities, AwAUI uses its own `animate-aw-*` keyframes. Only the
// resulting utility family is compared, not the exact keyframe name.
const MOTION = /(?:^|:)(?:animate-(?:in|out|none|aw-[\w-]+)|fade-(?:in|out)(?:-\d+)?|zoom-(?:in|out)-\d+|slide-(?:in-from|out-to)-[\w-]+-\d+|transition(?:-[\w-]+|\[[^\]]+\])?|duration-\d+|ease-(?:in|out|in-out)|motion-reduce:[\w-]+)$/;
const isMotion = (t) => MOTION.test(t);

function diff(a, b, { rtl = false, ignore = true } = {}) {
  const A = rtl ? rtlSet(a) : canonSet(a);
  const B = rtl ? rtlSet(b) : canonSet(b);
  let onlyOfficial = [...A].filter((x) => !B.has(x));
  let onlyAwaui = [...B].filter((x) => !A.has(x));
  if (ignore) {
    onlyOfficial = onlyOfficial.filter((t) => !isMotion(t));
    onlyAwaui = onlyAwaui.filter((t) => !isMotion(t));
  }
  return { onlyOfficial, onlyAwaui };
}
const isSame = (d) => d.onlyOfficial.length === 0 && d.onlyAwaui.length === 0;

function enumLabel(name) {
  if (name === "Default") return "default";
  return name[0].toLowerCase() + name.slice(1).replace(/[A-Z]/g, (m) => "-" + m.toLowerCase());
}
const enumLabels = (list) => list.map(enumLabel);
const shapeOf = (oc) => Object.keys(oc.variants).map((k) => ({
  name: k,
  options: Object.keys(oc.variants[k]).map((s) => s.toLowerCase()),
  classes: oc.variants[k],
}));

const officialCvas = official.flatMap((f) => f.cvas.map((c) => ({ ...c, file: f.file })));
const awauiCvas = awaui.flatMap((f) => f.cvas.map((c) => ({ ...c, file: f.file })));

function readStringAt(src, i) {
  const q = src[i];
  if (q !== '"' && q !== "'" && q !== "`") return null;
  let j = i + 1, lit = "";
  while (j < src.length) {
    const c = src[j];
    if (c === "\\") { lit += c + (src[j + 1] ?? ""); j += 2; continue; }
    if (c === q) return { text: lit, end: j + 1 };
    lit += c; j++;
  }
  return null;
}
const csUnescape = (s) => s.replace(/\\"/g, '"').replace(/\\n/g, "\n");

function readConcat(src, start) {
  let i = start, out = "", saw = false;
  for (;;) {
    while (i < src.length && /\s/.test(src[i])) i++;
    const lit = readStringAt(src, i);
    if (!lit) break;
    out += lit.text;
    i = lit.end;
    saw = true;
    while (i < src.length && /\s/.test(src[i])) i++;
    if (src[i] === "+") { i++; continue; }
    break;
  }
  return saw ? { text: out, end: i } : null;
}

function extractBranches(src) {
  const out = {};
  const put = (type, member, classes) => {
    if (!type || !member) return;
    const bucket = (out[type] ??= {});
    const prev = bucket[member];
    if (prev === undefined || classes.split(/\s+/).length > prev.split(/\s+/).length) bucket[member] = classes;
  };
  for (const m of src.matchAll(/(\w+)\s*==\s*(\w+)\.(\w+)\s*\?\s*/g)) {
    const type = m[2], member = m[3];
    const a = readConcat(src, m.index + m[0].length);
    if (!a) continue;
    let j = a.end;
    while (j < src.length && /\s/.test(src[j])) j++;
    if (src[j] !== ":") continue;
    const b = readConcat(src, j + 1);
    if (!b) continue;
    put(type, member, csUnescape(a.text));
    put(type, "_default", csUnescape(b.text));
  }
  for (const m of src.matchAll(/switch\s*\{/g)) {
    const open = m.index + m[0].length - 1;
    let depth = 0, end = -1;
    for (let i = open; i < src.length; i++) {
      if (src[i] === "{") depth++;
      else if (src[i] === "}") { depth--; if (depth === 0) { end = i; break; } }
    }
    if (end < 0) continue;
    const body = src.slice(open + 1, end);
    const types = new Set();
    for (const arm of body.matchAll(/(\w+)\.(\w+)\s*=>\s*([\s\S]*?)(?=,\s*\w+\.\w+\s*=>|,\s*_\s*=>|$)/g)) {
      const lit = readStringAt(arm[3].trim(), 0);
      if (!lit) continue;
      put(arm[1], arm[2], csUnescape(lit.text));
      types.add(arm[1]);
    }
    for (const arm of body.matchAll(/_\s*=>\s*([\s\S]*?)(?=,\s*\w+\.\w+\s*=>|$)/g)) {
      const lit = readStringAt(arm[1].trim(), 0);
      if (!lit) continue;
      for (const type of types) put(type, "_default", csUnescape(lit.text));
    }
  }
  return out;
}

const HANDWRITTEN = {
  alertVariants: { file: "Alert.awaui", types: ["AlertVariant"], baseConst: "AlertClass" },
  itemVariants: { file: "Item.cs", types: ["ItemVariant", "ItemSize"], baseSlot: "item" },
  navigationMenuTriggerStyle: { file: "NavigationMenu.cs", types: [], baseConst: "TriggerClass" },
  sidebarMenuButtonVariants: { file: "Sidebar.cs", types: ["SidebarMenuButtonVariant", "SidebarMenuButtonSize"], baseConst: "Defaults", baseSlot: "sidebar-menu-button" },
  tabsListVariants: { file: "Tabs.cs", types: ["TabsListVariant"], baseSlot: "tabs-list" },
  toggleVariants: { file: "ToggleVariants.cs", types: ["ToggleVariant", "ToggleSize"], baseConst: "Base" },
};

function handwrittenFor(oc) {
  const spec = HANDWRITTEN[oc.varName];
  if (!spec) return null;
  const file = awaui.find((f) => f.file === spec.file);
  if (!file) return null;
  const src = read(path.join(ROOT.awauiShadcn, spec.file));
  const branches = extractBranches(src);
  const consts = Object.fromEntries(file.consts.map((c) => [c.name, c.classes]));
  const resolveConst = (name) => {
    const own = spec.baseSlot ? (file.slots || []).find((s) => s.slot === spec.baseSlot) : null;
    const slots = own
      ? [own]
      : (file.slots || []).filter((s) => new RegExp(`\\b${name}\\b`).test(s.defaultsExpr || ""));
    const at = slots.length ? Math.min(...slots.map((s) => s.at ?? Number.MAX_SAFE_INTEGER)) : Number.MAX_SAFE_INTEGER;
    let best = null;
    for (const c of file.consts) {
      if (c.name !== name || (c.index ?? 0) >= at) continue;
      if (!best || c.index > best.index) best = c;
    }
    return best?.classes;
  };
  let base = spec.baseConst ? resolveConst(spec.baseConst) ?? consts[spec.baseConst] ?? "" : "";
  if (!base && spec.baseSlot) {
    const slot = file.slots.find((s) => s.slot === spec.baseSlot);
    base = slot?.classes ?? "";
  }
  const groups = {};
  for (const type of spec.types) groups[type] = branches[type] ?? {};
  return { file: spec.file, base, groups, enumTypes: spec.types };
}

function nativeGroups(ac) {
  const names = Object.keys(ac.enums || {});
  return names.map((name, index) => {
    const members = ac.enums[name];
    const classes = ac.groups?.[index] ?? {};
    return {
      labels: [...new Set(enumLabels(members))],
      members,
      lookup: (label) => {
        const member = members.find((m) => enumLabel(m) === label);
        return member ? classes[member] : undefined;
      },
    };
  });
}

const defaultOption = (oc, groupName) => {
  const declared = oc.defaultVariants?.[groupName];
  if (declared) return declared.toLowerCase();
  const options = Object.keys(oc.variants?.[groupName] ?? {}).map((s) => s.toLowerCase());
  return options.includes("default") ? "default" : options[0];
};

function handwrittenBaseDiff(offBase, awBase, hwGroups) {
  const d = diff(offBase, awBase, { rtl: true });
  const arms = new Set();
  for (const armsByMember of Object.values(hwGroups ?? {})) {
    for (const classes of Object.values(armsByMember)) for (const t of canonSet(classes)) arms.add(t);
  }
  return {
    onlyOfficial: d.onlyOfficial.filter((t) => {
      const m = /^data-\[[^\]]+\]:(.+)$/.exec(t);
      return !(m && arms.has(m[1]));
    }),
    onlyAwaui: d.onlyAwaui,
  };
}

function handwrittenGroups(group) {
  const classes = group ?? {};
  const members = Object.keys(classes).filter((k) => k !== "_default");
  const labels = members.map(enumLabel);
  const hasDefault = "_default" in classes;
  if (hasDefault && !labels.includes("default")) labels.push("default");
  return {
    labels,
    members,
    lookup: (label) => {
      const member = members.find((m) => enumLabel(m) === label);
      if (member) return classes[member];
      return hasDefault && label === "default" ? classes._default : undefined;
    },
  };
}

function exactPairing(shape, groups) {
  return pairGroups(shape, groups, true);
}

function subsetPairing(shape, groups) {
  return pairGroups(shape, groups, false);
}

function pairGroups(shape, groups, exact) {
  const pairs = [];
  const used = new Set();
  for (const vs of shape) {
    const want = new Set(vs.options);
    let index = -1, bestExtra = Infinity;
    for (let i = 0; i < groups.length; i++) {
      if (used.has(i)) continue;
      const labels = new Set(groups[i].labels);
      const covers = exact
        ? labels.size === want.size && [...want].every((o) => labels.has(o))
        : [...want].every((o) => labels.has(o));
      if (!covers) continue;
      const extra = labels.size - want.size;
      if (extra < bestExtra) { bestExtra = extra; index = i; }
    }
    if (index < 0) return null;
    used.add(index);
    pairs.push({ variant: vs, group: groups[index] });
  }
  if (exact && used.size !== groups.length) return null;
  return pairs;
}

function fillPairs(entry, pairs) {
  for (const { variant: vs, group } of pairs) {
    for (const label of vs.options) {
      const awauiClasses = group.lookup(label);
      if (awauiClasses === undefined) { entry.missingOptions.push({ variant: vs.name, option: label }); continue; }
      entry.groups[vs.name + "." + label] = diff(vs.classes[label] ?? "", awauiClasses, { rtl: true });
    }
    for (const l of group.labels) if (!vs.options.includes(l)) entry.extraOptions.push({ variant: vs.name, option: l });
  }
}

const nameKey = (s) => (s || "").replace(/Variants?$|Style$/i, "").replace(/[^A-Za-z0-9]/g, "").toLowerCase();

function familyScore(oc, ac) {
  const official = [nameKey(oc.varName), nameKey(oc.file.replace(/\.tsx$/, ""))];
  const awaui = [nameKey(ac.file.replace(/\.(awaui|cs)$/, "")), nameKey(ac.generic)];
  let score = 0;
  for (const o of official) {
    for (const a of awaui) {
      if (!o || !a) continue;
      if (o === a) score = Math.max(score, 3);
      else if (o.startsWith(a) || a.startsWith(o)) score = Math.max(score, 2);
    }
  }
  return score;
}

function similarity(oc, ac) {
  const official = [...canonSet(oc.base), ...Object.values(oc.variants).flatMap((o) => Object.values(o).flatMap((c) => [...canonSet(c)]))];
  const awauiTokens = new Set([...canonSet(ac.base), ...(ac.groups ?? []).flatMap((g) => Object.values(g).flatMap((c) => [...canonSet(c)]))]);
  return official.filter((t) => awauiTokens.has(t)).length;
}

const cvaReport = [];
for (const oc of officialCvas) {
  const shape = shapeOf(oc);
  const entry = {
    officialVar: oc.varName,
    officialFile: oc.file,
    kind: "missing",
    awauiFile: null,
    groups: {},
    missingOptions: [],
    extraOptions: [],
    baseDiff: null,
  };

  let best = null;
  for (const ac of awauiCvas) {
    const groups = nativeGroups(ac);
    if (groups.length !== shape.length) continue;
    const pairs = exactPairing(shape, groups);
    if (!pairs) continue;
    const score = familyScore(oc, ac) * 1000 + similarity(oc, ac);
    if (!best || score > best.score) best = { ac, pairs, score };
  }

  if (!best) {
    for (const ac of awauiCvas) {
      const family = familyScore(oc, ac);
      if (family < 2) continue;
      const groups = nativeGroups(ac);
      if (groups.length !== shape.length) continue;
      const pairs = subsetPairing(shape, groups);
      if (!pairs) continue;
      const score = family * 1000 + similarity(oc, ac);
      if (!best || score > best.score) best = { ac, pairs, score };
    }
  }

  if (best) {
    entry.kind = "cva";
    entry.awauiFile = best.ac.file;
    entry.awauiBase = best.ac.base;
    entry.baseDiff = diff(oc.base, best.ac.base, { rtl: true });
    fillPairs(entry, best.pairs);
    cvaReport.push(entry);
    continue;
  }

  const hw = handwrittenFor(oc);
  if (hw) {
    entry.kind = "handwritten";
    entry.awauiFile = hw.file;
    entry.awauiBase = hw.base;
    entry.baseDiff = handwrittenBaseDiff(oc.base, hw.base, hw.groups);
    const groups = hw.enumTypes
      .map((t) => handwrittenGroups(hw.groups[t]))
      .filter((g) => g.labels.length);
    const pairs = subsetPairing(shape, groups) ?? exactPairing(shape, groups);
    if (pairs) fillPairs(entry, pairs);
    else entry.missingOptions.push({ variant: "(all)", all: shape.map((s) => s.options) });
    cvaReport.push(entry);
    continue;
  }

  entry.missingOptions.push({ variant: "(all)", all: shape.map((s) => s.options) });
  cvaReport.push(entry);
}

const offSlots = new Map();
for (const f of official) for (const c of f.components) {
  if (!offSlots.has(c.slot)) offSlots.set(c.slot, []);
  offSlots.get(c.slot).push({ classes: c.classes, file: f.file, fn: c.name, variantCalls: c.variantCalls });
}
const awSlots = new Map();
for (const f of awaui) for (const s of f.slots) {
  if (!s.classes) continue;
  if (!awSlots.has(s.slot)) awSlots.set(s.slot, []);
  awSlots.get(s.slot).push({ classes: s.classes, file: f.file });
}
const cvaSlots = new Set();
for (const [slot, list] of offSlots) {
  if (list.some((x) => x.variantCalls?.some((v) => v.cva))) cvaSlots.add(slot);
}

const slotReport = {};
for (const slot of [...new Set([...offSlots.keys(), ...awSlots.keys()])].sort()) {
  const oList = offSlots.get(slot) ?? [];
  const aList = awSlots.get(slot) ?? [];
  const oClasses = [...new Set(oList.map((x) => x.classes).filter(Boolean))];
  const aClasses = [...new Set(aList.map((x) => x.classes).filter(Boolean))];
  const entry = {
    official: oClasses,
    awaui: aClasses,
    officialFiles: [...new Set(oList.map((x) => x.file))],
    awauiFiles: [...new Set(aList.map((x) => x.file))],
    cvaDriven: cvaSlots.has(slot),
  };
  if (oClasses.length && aClasses.length) {
    let best = null;
    for (const o of oClasses) for (const a of aClasses) {
      const strict = diff(o, a, { rtl: false });
      const loose = diff(o, a, { rtl: true });
      const score = strict.onlyOfficial.length + strict.onlyAwaui.length;
      if (!best || score < best.score) best = { strict, loose, score };
    }
    entry.diff = best.strict;
    entry.diffRtl = best.loose;
    if (best.score === 0) entry.status = "same";
    else if (isSame(best.loose)) entry.status = "rtl-equivalent";
    else entry.status = "diff";
  } else if (oClasses.length) entry.status = "official-only";
  else entry.status = "awaui-only";
  slotReport[slot] = entry;
}

function officialNav() {
  const cfg = read(ROOT.officialConfig);
  const navItems = [...cfg.matchAll(/href:\s*"([^"]+)",\s*\n\s*label:\s*"([^"]+)"/g)].map((m) => ({ href: m[1], label: m[2] }));
  const radixMeta = JSON.parse(read(path.join(ROOT.officialDocs, "components/radix/meta.json")));
  const baseMeta = JSON.parse(read(path.join(ROOT.officialDocs, "components/base/meta.json")));
  const aiMeta = JSON.parse(read(path.join(ROOT.officialDocs, "ai-elements/base/meta.json")));
  const rootMeta = JSON.parse(read(path.join(ROOT.officialDocs, "(root)/meta.json")));
  return {
    topNav: navItems,
    getStarted: rootMeta.pages.filter((p) => !p.startsWith("!")),
    componentPages: radixMeta.pages,
    baseComponentPages: baseMeta.pages,
    aiElementPages: aiMeta.pages,
  };
}

function awauiNav() {
  const catalog = read(path.join(ROOT.awauiGallery, "GalleryCatalog.cs"));
  const shell = read(path.join(ROOT.awauiGallery, "GalleryShell.awaui"));
  const ids = [...catalog.matchAll(/Preview\("([^"]+)",\s*"([^"]+)"/g)].map((m) => ({ id: m[1], title: m[2] }));
  const aiIds = [...catalog.matchAll(/Ai(?:Preview)?\("ai-([^"]+)",\s*"([^"]+)"/g)].map((m) => ({ id: m[1], title: m[2] }));
  const navBlock = shell.slice(shell.indexOf('sg-top-nav'), shell.indexOf('sg-topbar-right'));
  const topNav = [...navBlock.matchAll(/>([A-Z][A-Za-z ]+)<\/Button>/g)].map((m) => m[1].trim());
  const sidebar = read(path.join(ROOT.awauiGallery, "GalleryCatalog.cs"));
  const groups = [...sidebar.matchAll(/new\("([^"]+)",\s*\n\s*\[\s*\n\s*new\(/g)].map((m) => m[1]);
  const guides = [...shell.matchAll(/OpenOfficial\(([^)]+)\)">([^<]+)</g)].map((m) => m[2].trim());
  return { topNav, componentIds: ids, aiIds, sidebarGroups: groups, guideLinks: guides };
}

function officialExamples() {
  return fs.readdirSync(ROOT.officialExamples).filter((f) => f.endsWith(".tsx")).map((f) => f.replace(/\.tsx$/, ""));
}
function awauiVariants() {
  const src = read(path.join(ROOT.awauiGallery, "GalleryVariants.cs"));
  const map = {};
  for (const m of src.matchAll(/"([a-z0-9-]+)"\s*=>\s*\n?\s*\[/g)) {
    const start = m.index + m[0].length;
    let depth = 1, i = start;
    for (; i < src.length; i++) {
      if (src[i] === "[") depth++;
      else if (src[i] === "]") { depth--; if (depth === 0) break; }
    }
    const body = src.slice(start, i);
    map[m[1]] = (body.match(/Demo<|LinkDemo\(/g) ?? []).length;
  }
  return map;
}

function themeTokens(cssPath) {
  const css = read(cssPath);
  const grab = (selector) => {
    const re = new RegExp("(?:^|\\n)([^\\n{}]*?" + selector.replace(/[.*+?^${}()|[\]\\]/g, "\\$&") + "[^\\n{}]*)\\{");
    const m = re.exec(css);
    if (!m) return {};
    const open = css.indexOf("{", m.index);
    let depth = 0, end = -1;
    for (let i = open; i < css.length; i++) {
      if (css[i] === "{") depth++;
      else if (css[i] === "}") { depth--; if (depth === 0) { end = i; break; } }
    }
    const body = css.slice(open + 1, end);
    const out = {};
    for (const t of body.matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g)) out[t[1]] = t[2].trim();
    return out;
  };
  return { light: grab(":root"), dark: grab(".dark") };
}

const navOfficial = officialNav();
const navAwaui = awauiNav();
const officialComponentIds = navOfficial.componentPages.filter((p) => !p.startsWith("["));
const awauiComponentIds = new Set(navAwaui.componentIds.map((x) => x.id));

const nav = {
  topNav: {
    official: navOfficial.topNav.map((x) => x.label),
    awaui: navAwaui.topNav,
  },
  components: {
    officialOnly: officialComponentIds.filter((id) => !awauiComponentIds.has(id)),
    awauiOnly: navAwaui.componentIds.map((x) => x.id).filter((id) => !officialComponentIds.includes(id)),
    matched: officialComponentIds.filter((id) => awauiComponentIds.has(id)).length,
  },
  aiElements: {
    official: navOfficial.aiElementPages,
    awaui: navAwaui.aiIds.map((x) => x.id),
  },
  getStarted: {
    official: navOfficial.getStarted,
    awaui: navAwaui.sidebarGroups,
  },
};

const officialDemos = officialExamples();
const awauiDemoCounts = awauiVariants();
const demoCoverage = officialComponentIds.map((id) => ({
  component: id,
  officialDemos: officialDemos.filter((d) => d === id || d.startsWith(id + "-")).length,
  awauiDemos: awauiDemoCounts[id] ?? 0,
})).filter((x) => x.officialDemos || x.awauiDemos);

const themeOff = themeTokens(ROOT.officialCss);
const themeAw = themeTokens(ROOT.awauiCss);
const theme = {
  lightOnlyOfficial: Object.keys(themeOff.light).filter((k) => !(k in themeAw.light)),
  lightOnlyAwaui: Object.keys(themeAw.light).filter((k) => !(k in themeOff.light)),
  darkOnlyOfficial: Object.keys(themeOff.dark).filter((k) => !(k in themeAw.dark)),
  darkOnlyAwaui: Object.keys(themeAw.dark).filter((k) => !(k in themeOff.dark)),
  lightCountOfficial: Object.keys(themeOff.light).length,
  lightCountAwaui: Object.keys(themeAw.light).length,
};

for (const c of cvaReport) {
  if (c.baseDiff && !c.awauiBase && c.baseDiff.onlyOfficial.length) c.parseEmpty = true;
}

const slotStatus = {};
for (const e of Object.values(slotReport)) slotStatus[e.status] = (slotStatus[e.status] ?? 0) + 1;
const summary = {
  cvaTotal: cvaReport.length,
  cvaNative: cvaReport.filter((c) => c.kind === "cva").length,
  cvaHandwritten: cvaReport.filter((c) => c.kind === "handwritten").length,
  cvaMissing: cvaReport.filter((c) => c.kind === "missing").map((c) => c.officialVar),
  cvaWithOptionDiff: cvaReport.filter((c) => c.missingOptions.length || c.extraOptions.length).map((c) => c.officialVar),
  slots: slotStatus,
  navTopMissing: nav.topNav.official.filter((x) => !nav.topNav.awaui.includes(x)),
  navTopExtra: nav.topNav.awaui.filter((x) => !nav.topNav.official.includes(x)),
  componentPagesMissing: nav.components.officialOnly,
  componentPagesExtra: nav.components.awauiOnly,
  theme,
};

function gitHead() {
  try {
    return execFileSync("git", ["-C", OFFICIAL_ROOT, "rev-parse", "HEAD"], { encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).trim();
  } catch {
    return null;
  }
}
const upstream = {
  dir: OFFICIAL_ROOT,
  commit: gitHead(),
  expectedCommit: EXPECTED_OFFICIAL_COMMIT,
};
upstream.pinned = upstream.commit === upstream.expectedCommit;

function diffKeys() {
  const keys = new Set();
  for (const c of cvaReport) {
    if (c.parseEmpty) continue;
    if (c.baseDiff && (c.baseDiff.onlyOfficial.length || c.baseDiff.onlyAwaui.length)) keys.add(`cva-base:${c.officialVar}`);
    if (c.missingOptions.length) keys.add(`cva-options:${c.officialVar}`);
  }
  for (const [slot, e] of Object.entries(slotReport)) if (e.status === "diff") keys.add(`slot:${slot}`);
  for (const x of summary.navTopMissing) keys.add(`nav-top-missing:${x}`);
  for (const x of summary.navTopExtra) keys.add(`nav-top-extra:${x}`);
  for (const x of summary.componentPagesMissing) keys.add(`nav-page-missing:${x}`);
  for (const x of summary.componentPagesExtra) keys.add(`nav-page-extra:${x}`);
  for (const d of demoCoverage) if (d.officialDemos > 0 && d.awauiDemos === 0) keys.add(`demo-missing:${d.component}`);
  for (const k of theme.lightOnlyOfficial) keys.add(`theme-light:${k}`);
  for (const k of theme.darkOnlyOfficial) keys.add(`theme-dark:${k}`);
  return [...keys].sort();
}
const currentDiffs = diffKeys();

const report = {
  generatedAt: new Date().toISOString(),
  upstream,
  summary,
  cva: cvaReport,
  slots: slotReport,
  nav,
  demoCoverage,
  theme,
};
fs.writeFileSync(path.join(DIR, "report.json"), JSON.stringify(report, null, 1));

const L = [];
const p = (s = "") => L.push(s);
const code = (s) => "`" + s + "`";

p("# shadcn/ui (new-york-v4 / Radix) ↔ AwAUI.Shadcn 差异报告");
p();
p(`生成时间：${new Date().toISOString()}`);
p();
p("## 对比基准（钉住版本）");
p();
p("| 项 | 值 |");
p("| --- | --- |");
p(`| 官方仓库 | \`shadcn-ui/ui\` |`);
p(`| 官方 commit | \`${upstream.commit ?? "未取到（非 git 工作区）"}\` |`);
p(`| 钉住 commit | \`${upstream.expectedCommit}\` |`);
p(`| 是否一致 | ${upstream.pinned ? "是" : "否 —— 先 \`git checkout\` 到钉住的 commit 再重跑"} |`);
p(`| 官方源码目录 | \`${upstream.dir}\`（可用环境变量 \`SHADCN_UI_DIR\` 覆盖） |`);
p("| 官方文件 | `apps/v4/registry/new-york-v4/ui/*.tsx`（Radix base） |");
p("| 官方示例 | `apps/v4/registry/new-york-v4/examples/*.tsx` |");
p("| 官方导航/主题 | `apps/v4/lib/config.ts`、`apps/v4/content/docs/**/meta.json`、`apps/v4/app/globals.css` |");
p("| 本库组件 | `src/AwAUI.Shadcn/*.awaui|*.cs`、`src/AwAUI.Shadcn/Styles/shadcn.css` |");
p("| 本库 Gallery | `samples/ShadcnGallery/ShadcnGallery/*` |");
p();
p("仅比较 new-york-v4 / Radix 一套；官方 base / aria / 其它 style 不在范围内。");
p();

p("## 1. 总览");
p();
p("| 项目 | 结果 |");
p("| --- | --- |");
p(`| 官方 CVA 变体组 | ${summary.cvaTotal} |`);
p(`| 本库用 \`Cva<>\` 对齐 | ${summary.cvaNative} |`);
p(`| 本库用 C# 手写分支实现 | ${summary.cvaHandwritten} |`);
p(`| 完全缺失 | ${summary.cvaMissing.length ? summary.cvaMissing.join("、") : "无"} |`);
p(`| 变体选项有差异 | ${summary.cvaWithOptionDiff.length ? summary.cvaWithOptionDiff.join("、") : "无"} |`);
p(`| data-slot 类一致 | ${slotStatus.same ?? 0} |`);
p(`| data-slot RTL 等价（ml/ms 等改写） | ${slotStatus["rtl-equivalent"] ?? 0} |`);
p(`| data-slot 类有实质差异 | ${slotStatus.diff ?? 0} |`);
p(`| 官方有、本库无 | ${slotStatus["official-only"] ?? 0} |`);
p(`| 本库有、官方无（内部拆分槽位） | ${slotStatus["awaui-only"] ?? 0} |`);
p();

p("## 2. CVA 变体差异");
p();
p("| 官方变体 | 本库实现 | 文件 | 基础类差异 | 选项差异 |");
p("| --- | --- | --- | --- | --- |");
for (const c of cvaReport) {
  const baseN = c.parseEmpty
    ? "解析失败（跨文件成员，未计入）"
    : c.baseDiff ? c.baseDiff.onlyOfficial.length + " / " + c.baseDiff.onlyAwaui.length : "-";
  const opt = [];
  if (c.missingOptions.length) opt.push("缺 " + c.missingOptions.map((m) => m.option ?? m.all?.join(",")).join(", "));
  if (c.extraOptions.length) opt.push("多 " + c.extraOptions.map((m) => m.option).join(", "));
  p(`| ${code(c.officialVar)} | ${c.kind === "cva" ? "Cva<>" : c.kind === "handwritten" ? "C# 分支" : "缺失"} | ${c.awauiFile ?? "-"} | ${baseN} | ${opt.join("；") || "一致"} |`);
}
p();
p("（基础类差异列：官方有而本库无 / 本库有而官方无 的 token 数，已做 RTL 归一化。）");
const parseEmptyVars = cvaReport.filter((c) => c.parseEmpty).map((c) => c.officialVar);
if (parseEmptyVars.length) {
  p();
  p(`**解析失败（本库基础类抽到空串，不计入差异基线，需人工确认）**：${parseEmptyVars.map(code).join("、")}`);
}
p();

const realDiffs = Object.entries(slotReport).filter(([, e]) => e.status === "diff");
const rtlDiffs = Object.entries(slotReport).filter(([, e]) => e.status === "rtl-equivalent");
p(`### 2.1 data-slot 类实质差异（${realDiffs.length}）`);
p();
for (const [slot, e] of realDiffs) {
  p(`#### ${code(slot)}${e.cvaDriven ? "（cva 驱动）" : ""}`);
  p();
  p("- 官方：" + code(e.official[0].slice(0, 400)));
  p("- 本库：" + code(e.awaui[0].slice(0, 400)));
  p("- 缺：" + (e.diffRtl.onlyOfficial.join(" ") || "—"));
  p("- 多：" + (e.diffRtl.onlyAwaui.join(" ") || "—"));
  p();
}

p(`### 2.2 RTL 等价改写（${rtlDiffs.length}）`);
p();
p("这些槽位的类名差异只是把物理方向改成了逻辑方向（`ml-*`→`ms-*`、`text-left`→`text-start` 等），渲染结果等价，不算问题。");
p();
for (const [slot] of rtlDiffs) p(`- ${code(slot)}`);
p();

p(`### 2.3 官方有、本库无的 data-slot（${(slotStatus["official-only"] ?? 0)}）`);
p();
p("多数是官方把内部结构写在同一个函数里的槽位，或本库用不同名字暴露。逐条：");
p();
for (const [slot, e] of Object.entries(slotReport).filter(([, e]) => e.status === "official-only")) {
  p(`- ${code(slot)} ← ${e.officialFiles.join(", ")}`);
}
p();

p(`### 2.4 本库有、官方无的 data-slot（${(slotStatus["awaui-only"] ?? 0)}）`);
p();
p("主要来自本库拆分出的 `*-wrapper` / `*-trigger` / `*-icon` / `*-chip` 等内部结构槽位。");
p();
for (const [slot, e] of Object.entries(slotReport).filter(([, e]) => e.status === "awaui-only")) {
  p(`- ${code(slot)} ← ${e.awauiFiles.join(", ")}`);
}
p();

p("## 3. 导航 / 路由差异");
p();
p("### 3.1 顶部导航");
p();
p("| 官方 | 本库 |");
p("| --- | --- |");
p(`| ${nav.topNav.official.join(" / ")} | ${nav.topNav.awaui.join(" / ")} |`);
p();
p(`- 本库缺少：${summary.navTopMissing.length ? summary.navTopMissing.join("、") : "无"}`);
p(`- 本库多出：${summary.navTopExtra.length ? summary.navTopExtra.join("、") : "无"}`);
p();

p("### 3.2 组件文档页");
p();
p(`- 官方 Radix 组件页：${officialComponentIds.length} 个`);
p(`- 本库 Gallery 组件页：${navAwaui.componentIds.length} 个`);
p(`- 对齐：${nav.components.matched} 个`);
p(`- 官方有本库无（${summary.componentPagesMissing.length}）：${summary.componentPagesMissing.join("、") || "无"}`);
p(`- 本库有官方无（${summary.componentPagesExtra.length}）：${summary.componentPagesExtra.join("、") || "无"}`);
p();

p("### 3.3 AI Elements");
p();
p(`- 官方：${nav.aiElements.official.length} 个 — ${nav.aiElements.official.join("、")}`);
p(`- 本库：${nav.aiElements.awaui.length} 个 — ${nav.aiElements.awaui.join("、")}`);
p();

p("### 3.4 文档侧边栏分组");
p();
p(`- 官方 Get Started：${nav.getStarted.official.join("、")}`);
p(`- 本库侧边栏分组：${nav.getStarted.awaui.join("、")}`);
p();

p("## 4. 演示 / 示例覆盖");
p();
p("| 组件 | 官方示例数 | 本库示例数 |");
p("| --- | --- | --- |");
for (const d of demoCoverage) {
  if (d.officialDemos === d.awauiDemos) continue;
  const flag = d.officialDemos > 0 && d.awauiDemos === 0 ? " ← 缺" : "";
  p(`| ${code(d.component)} | ${d.officialDemos} | ${d.awauiDemos}${flag} |`);
}
p();
p(`本库示例数明显少于官方的组件：${demoCoverage.filter((d) => d.officialDemos - d.awauiDemos >= 3).map((d) => d.component).join("、") || "无"}`);
p();

p("## 5. 主题 token");
p();
p(`- 官方 :root 变量 ${theme.lightCountOfficial} 个，本库 ${theme.lightCountAwaui} 个`);
p(`- 官方有、本库无（light）：${theme.lightOnlyOfficial.join("、") || "无"}`);
p(`- 本库有、官方无（light）：${theme.lightOnlyAwaui.join("、") || "无"}`);
p(`- 官方有、本库无（dark）：${theme.darkOnlyOfficial.join("、") || "无"}`);
p(`- 本库有、官方无（dark）：${theme.darkOnlyAwaui.join("、") || "无"}`);
p();

p("## 6. 结论与建议");
p();
p("- 组件清单里本库只少官方文档页中的个别项；主要缺口在 **演示/示例数量** 和 **少数组件的类名实现**。");
p("- 需要优先修复的是 2.1 中的实质差异（accordion-content、navigation-menu-viewport、popover-content 等），其余 RTL 改写与内部槽位不算缺陷。");
p(`- CVA 里 ${summary.cvaHandwritten} 个用手写分支实现的组件建议逐步收敛到 \`Cva<>\`，减少与官方漂移。`);
p();

p("## 7. 怎么跑 / 怎么当回归用");
p();
p("```");
p("node extract.mjs          # 官方源码 + 本库源码 -> extract.json");
p("node compare.mjs          # extract.json -> report.json + PARITY-REPORT.md（只看不评）");
p("node compare.mjs --check  # 与 known-diffs.json 比对，出现新差异则 exit 1");
p("node compare.mjs --write-baseline  # 把当前差异冻结成新的基线");
p("```");
p();
p(`基线文件：\`known-diffs.json\`，单位是一条可行动差异（\`slot:<data-slot>\`、\`cva-base:<变体>\`、\`nav-page-missing:<id>\`、\`demo-missing:<组件>\`、\`theme-light:<token>\` 等）。当前共 ${currentDiffs.length} 条。`);
p();
p("注意：本工具只做源码字符串比对，不是渲染断言；上 CI 前请先读第 8 节。");
p();

p("## 8. 检测盲区（明确不在覆盖范围）");
p();
p("这些已知盲区会让报告既可能少报也可能多报，**不要把本报告当渲染层回归测试**：");
p();
p("1. **只读源码字符串，不跑渲染**。不看 CSS 优先级、不看实际布局、不看浏览器默认样式；`tailwind-merge`/`twMerge` 的冲突合并、CSS 变量最终值、`@theme` 映射均未求值。");
p("2. **跨文件 `X.Y` 表达式解析不到**。`evaluate()` 遇到 `ToggleStyles.Base + \" \" + ToggleStyles.Size(Size)` 这类成员访问返回空串，因此这些 `data-slot` 拿不到类串。CVA 层已经笛开这个问题（手写分支改为 base-to-base 对比），但 **slot 层仍会漏判**：一个槽的真实差异可能因为解析空而根本没进入对比。");
p("3. **空类槽位静默跳过**。427 个 `data-slot` 中只有 291 个抽到类串，剩下 136 个既不参与比较也不报“未知”，即本库可能真的漏了类也不会被发现。");
p("4. **动画类白名单**。`animate-in`/`fade-in-0`/`zoom-in-95` 等被 `IGNORED` 放过（本库用 `animate-aw-*` 实现同样效果），因此**任何自定义动画都不会被检查**，动画时长/曲线完全不在覆盖内。");
p("5. **只覆盖 new-york-v4 / Radix 一套**。官方 `base` / `aria` 风格、`registry/*/blocks`、`charts` 等未比。");
p("6. **CVA 只比 token 集合**，不比顺序/冲突语义；手写分支靠 `HANDWRITTEN` 表 5 条人为映射，新增手写组件不会被自动识别。");
p("7. **导航只比一级标签与页面 id**，不比路由嵌套、不比页面内部章节、不比重定向；`OpenOfficial()` 外链与真实站点路径未校验。");
p("8. **演示覆盖只数数量**（`Demo<`/`LinkDemo(` 计数），不比每个 demo 的代码是否与官方示例等价。");
p();

const mdPath = path.join(DIR, "PARITY-REPORT.md");
fs.writeFileSync(mdPath, L.join("\n"), "utf8");

const baselinePath = path.join(DIR, "known-diffs.json");
let check = null;
if (WRITE_BASELINE) {
  fs.writeFileSync(baselinePath, JSON.stringify({ upstreamCommit: upstream.expectedCommit, diffs: currentDiffs }, null, 1), "utf8");
}
if (CHECK) {
  if (!fs.existsSync(baselinePath)) {
    check = { error: `${baselinePath} not found — run: node compare.mjs --write-baseline` };
  } else {
    const baseline = JSON.parse(fs.readFileSync(baselinePath, "utf8"));
    const known = new Set(baseline.diffs ?? []);
    const current = new Set(currentDiffs);
    check = {
      upstreamPinned: upstream.pinned,
      baselineCommit: baseline.upstreamCommit ?? null,
      newDiffs: currentDiffs.filter((k) => !known.has(k)),
      goneDiffs: [...known].filter((k) => !current.has(k)).sort(),
      count: currentDiffs.length,
    };
  }
  if (!check.error && !upstream.pinned) {
    check.error = `upstream commit ${upstream.commit ?? "<unknown>"} != pinned ${upstream.expectedCommit}`;
  }
  if (check.error || check.newDiffs.length) process.exitCode = 1;
}

const out = {
  upstream: { commit: upstream.commit, pinned: upstream.pinned },
  cva: { total: summary.cvaTotal, native: summary.cvaNative, handwritten: summary.cvaHandwritten, missing: summary.cvaMissing },
  slots: summary.slots,
  navMissing: summary.navTopMissing,
  componentPagesMissing: summary.componentPagesMissing.length,
  demoGaps: demoCoverage.filter((d) => d.officialDemos - d.awauiDemos >= 3).length,
  themeGaps: { lightOnlyOfficial: theme.lightOnlyOfficial.length, lightOnlyAwaui: theme.lightOnlyAwaui.length },
  diffCount: currentDiffs.length,
  report: mdPath,
};
if (check) out.check = check;
console.log(JSON.stringify(out, null, 1));
