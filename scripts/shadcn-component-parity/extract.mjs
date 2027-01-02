import fs from "node:fs";
import path from "node:path";
import { HERE, PATHS } from "./paths.mjs";

const OFFICIAL = PATHS.officialUi;
const AWAUI = PATHS.awauiShadcn;
const outIdx = process.argv.indexOf("--out");
const OUT = outIdx >= 0 && process.argv[outIdx + 1] ? path.resolve(process.argv[outIdx + 1]) : path.join(HERE, "extract.json");

const read = (p) => fs.readFileSync(p, "utf8").replace(/\r\n/g, "\n");
const unescapeCSharp = (s) => s.replace(/\\"/g, '"').replace(/\\n/g, "\n").replace(/\\t/g, "\t");

function scan(src, open, o, c) {
  let depth = 0, i = open, inStr = null;
  for (; i < src.length; i++) {
    const ch = src[i];
    if (inStr) {
      if (ch === "\\") { i++; continue; }
      if (ch === inStr) inStr = null;
      continue;
    }
    if (ch === '"' || ch === "'" || ch === "`") { inStr = ch; continue; }
    if (ch === o) depth++;
    else if (ch === c) { depth--; if (depth === 0) return i; }
  }
  return -1;
}

function splitTopLevel(body, sep = ",") {
  const parts = [];
  let depth = 0, inStr = null, cur = "";
  for (let i = 0; i < body.length; i++) {
    const c = body[i];
    if (inStr) {
      cur += c;
      if (c === "\\") { cur += body[i + 1] ?? ""; i++; }
      else if (c === inStr) inStr = null;
      continue;
    }
    if (c === '"' || c === "'" || c === "`") { inStr = c; cur += c; continue; }
    if (c === "(" || c === "[" || c === "{") depth++;
    else if (c === ")" || c === "]" || c === "}") depth--;
    else if (c === sep && depth === 0) { parts.push(cur); cur = ""; continue; }
    cur += c;
  }
  if (cur.trim()) parts.push(cur);
  return parts.map((s) => s.trim()).filter(Boolean);
}

function readStringAt(src, i) {
  const q = src[i];
  if (q !== '"' && q !== "'" && q !== "`") return null;
  let j = i + 1, lit = "";
  while (j < src.length) {
    const c = src[j];
    if (c === "\\") { lit += c + (src[j + 1] ?? ""); j += 2; continue; }
    if (c === q) { j++; return { text: lit, end: j }; }
    lit += c; j++;
  }
  return null;
}

function unquote(s) {
  const r = readStringAt(s, 0);
  return r && r.end >= s.length - 1 ? r.text : s;
}

function readConcat(src, i) {
  let out = "", saw = false;
  for (;;) {
    while (i < src.length && /\s/.test(src[i])) i++;
    const q = src[i];
    if (q !== '"' && q !== "'" && q !== "`") break;
    const r = readStringAt(src, i);
    if (!r) break;
    out += r.text; i = r.end; saw = true;
    while (i < src.length && /\s/.test(src[i])) i++;
    if (src[i] === "+") { i++; continue; }
    break;
  }
  return saw ? { text: out, end: i } : null;
}

function parseCvaCall(src, openParen) {
  const end = scan(src, openParen, "(", ")");
  if (end < 0) return null;
  const parts = splitTopLevel(src.slice(openParen + 1, end));
  const baseArg = (parts[0] ?? "").trim();
  const baseLit = readStringAt(baseArg, 0);
  const base = baseLit ? baseLit.text : baseArg;

  const variants = {};
  const defaultVariants = {};
  if (parts[1]) {
    const optBody = parts[1].trim();
    const vIdx = optBody.indexOf("variants:");
    if (vIdx >= 0) {
      const vOpen = optBody.indexOf("{", vIdx);
      const vInner = optBody.slice(vOpen + 1, scan(optBody, vOpen, "{", "}"));
      for (const entry of splitTopLevel(vInner)) {
        const m = /^([A-Za-z_$][\w$]*|"[^"]*")\s*:\s*\{([\s\S]*)\}$/.exec(entry);
        if (!m) continue;
        const opts = {};
        for (const oe of splitTopLevel(m[2])) {
          const om = /^([A-Za-z_$][\w$-]*|"[^"]*")\s*:\s*([\s\S]+)$/.exec(oe);
          if (om) opts[unquote(om[1])] = unquote(om[2]);
        }
        variants[unquote(m[1])] = opts;
      }
    }
    const dvIdx = optBody.indexOf("defaultVariants:");
    if (dvIdx >= 0) {
      const dOpen = optBody.indexOf("{", dvIdx);
      for (const oe of splitTopLevel(optBody.slice(dOpen + 1, scan(optBody, dOpen, "{", "}")))) {
        const om = /^(\w+)\s*:\s*(.+)$/.exec(oe);
        if (om) defaultVariants[om[1]] = unquote(om[2]);
      }
    }
  }
  return { base, variants, defaultVariants, end };
}

function extractOfficial() {
  const files = fs.readdirSync(OFFICIAL).filter((f) => f.endsWith(".tsx"));
  const result = [];
  for (const file of files) {
    const src = read(path.join(OFFICIAL, file));
    const cvas = [];
    for (const m of src.matchAll(/\b(\w+)\s*=\s*cva\(/g)) {
      const call = parseCvaCall(src, m.index + m[0].length - 1);
      if (call) cvas.push({ varName: m[1], ...call });
    }
    const comps = [];
    for (const m of src.matchAll(/(?:export\s+)?function\s+(\w+)\s*\(/g)) {
      const fnName = m[1];
      const open = m.index + m[0].length - 1;
      const close = scan(src, open, "(", ")");
      if (close < 0) continue;
      const paramText = src.slice(open + 1, close);
      const bodyOpen = src.indexOf("{", close);
      if (bodyOpen < 0) continue;
      const bodyEnd = scan(src, bodyOpen, "{", "}");
      if (bodyEnd < 0) continue;
      const body = src.slice(bodyOpen + 1, bodyEnd);
      const slotM = /data-slot="([^"]+)"/.exec(body);
      if (!slotM) continue;
      const slot = slotM[1];
      const params = paramText.replace(/^\s*\{/, "").replace(/\}\s*:[\s\S]*$/, "").split(",")
        .map((s) => s.trim().split(":")[0].split("=")[0].replace(/^\.\.\./, "").trim()).filter(Boolean);
      const near = body.slice(slotM.index);
      let classes = "";
      const variantCalls = [];
      const cnM = /\b(?:cn|clsx)\(\s*/.exec(near);
      if (cnM) {
        const cOpen = near.indexOf("(", cnM.index);
        const cEnd = scan(near, cOpen, "(", ")");
        if (cEnd > 0) {
          for (const a of splitTopLevel(near.slice(cOpen + 1, cEnd))) {
            const lit = readStringAt(a, 0);
            if (lit && lit.end >= a.length - 1) { classes += (classes ? " " : "") + lit.text; continue; }
            const call = /^(\w+)\(([\s\S]*)\)$/.exec(a);
            if (call) {
              const opts = {};
              for (const om of call[2].matchAll(/(\w+)\s*:\s*"([^"]*)"/g)) opts[om[1]] = om[2];
              variantCalls.push({ cva: call[1], opts });
            }
          }
        }
      }
      comps.push({ name: fnName, params, slot, classes, variantCalls });
    }
    result.push({ file, name: file.replace(/\.tsx$/, ""), cvas, components: comps });
  }
  return result;
}

function readCallArgs(src, openParen) {
  const end = scan(src, openParen, "(", ")");
  if (end < 0) return null;
  return { args: splitTopLevel(src.slice(openParen + 1, end)), end };
}

function splitTopLevelPlus(expr) {
  return splitTopLevel(expr, "+");
}

function topLevelColon(expr, questionAt) {
  let depth = 0;
  for (let i = questionAt; i < expr.length; i++) {
    const c = expr[i];
    if (c === '"' || c === "'") {
      const lit = readStringAt(expr, i);
      if (lit) { i = lit.end - 1; continue; }
    }
    if (c === "(" || c === "[" || c === "{") depth++;
    else if (c === ")" || c === "]" || c === "}") depth--;
    else if (c === ":" && depth === 0) return i;
  }
  return -1;
}

function extractAwaui() {
  const files = fs.readdirSync(AWAUI).filter((f) => f.endsWith(".cs") || f.endsWith(".awaui"));
  const result = [];
  for (const file of files) {
    const src = read(path.join(AWAUI, file));
    const rec = { file, consts: [], cvas: [], slots: [] };

    for (const m of src.matchAll(/const\s+string\s+(\w+)\s*=\s*/g)) {
      const c = readConcat(src, m.index + m[0].length);
      if (c) rec.consts.push({ name: m[1], classes: unescapeCSharp(c.text), index: m.index });
    }
    const constAt = (name, at) => {
      let best = null;
      for (const c of rec.consts) {
        if (c.name !== name || c.index >= at) continue;
        if (!best || c.index > best.index) best = c;
      }
      return best ? best.classes : undefined;
    };
    const constNames = new Set(rec.consts.map((c) => c.name));

    for (const m of src.matchAll(/Cva\s*(?:<([^>]*)>)?\s*(\w+)\s*=\s*new\s*\(\s*/g)) {
      const generic = m[1] ?? "";
      const base = readConcat(src, m.index + m[0].length);
      if (!base) continue;
      const rest = src.slice(base.end);
      const groups = [];
      for (const dm of rest.matchAll(/new\s+Dictionary<[^>]+>\s*\{([\s\S]*?)\n\s*\}/g)) {
        const dict = dm[1];
        const opts = {};
        for (const em of dict.matchAll(/\[(\w+)\.(\w+)\]\s*=\s*/g)) {
          const c = readConcat(dict, em.index + em[0].length);
          if (c) opts[em[2]] = unescapeCSharp(c.text);
        }
        if (Object.keys(opts).length) groups.push(opts);
      }
      const enums = {};
      for (const gm of generic.matchAll(/(\w+)/g)) {
        const decl = new RegExp(`enum\\s+${gm[1]}\\s*\\{([^}]*)\\}`).exec(src);
        if (decl) enums[gm[1]] = decl[1].split(",").map((s) => s.trim().split("=")[0].trim()).filter(Boolean);
      }
      for (const gm of generic.matchAll(/(\w+)/g)) {
        if (enums[gm[1]]) continue;
        const enumFile = path.join(AWAUI, gm[1] + ".cs");
        if (fs.existsSync(enumFile)) {
          const decl = new RegExp(`enum\\s+${gm[1]}\\s*\\{([^}]*)\\}`).exec(read(enumFile));
          if (decl) enums[gm[1]] = decl[1].split(",").map((s) => s.trim().split("=")[0].trim()).filter(Boolean);
        }
        if (!enums[gm[1]]) {
          for (const sf of fs.readdirSync(AWAUI).filter((x) => x.endsWith(".cs"))) {
            const decl = new RegExp(`enum\\s+${gm[1]}\\s*\\{([^}]*)\\}`).exec(read(path.join(AWAUI, sf)));
            if (decl) {
              enums[gm[1]] = decl[1].split(",").map((s) => s.trim().split("=")[0].trim()).filter(Boolean);
              break;
            }
          }
        }
      }
      rec.cvas.push({ generic, base: unescapeCSharp(base.text), groups, enums });
    }

    const locals = {};
    for (const m of src.matchAll(/(?:string\s+)?(\w+)\s*=\s*([^;\n][^;]*);/g)) {
      const name = m[1];
      if (constNames.has(name)) continue;
      if (name === "Class" || name === "Rest" || name === "Children" || name === "Style") continue;
      locals[name] = m[2].trim();
    }

    const slotRecords = [];
    const addSlot = (slot, kind, defaultsExpr, at) => {
      if (!slot) return;
      slotRecords.push({ slot, kind, defaultsExpr: (defaultsExpr ?? "").trim(), at: at ?? src.length });
    };
    for (const m of src.matchAll(/VisualPart\.Attributes\s*\(/g)) {
      const r = readCallArgs(src, m.index + m[0].length - 1);
      if (r && r.args.length >= 2) addSlot(unquote(r.args[0]), "attributes", r.args[1], m.index);
    }
    for (const m of src.matchAll(/(?:StaticParts|TabsParts)\.Style\s*\(/g)) {
      const r = readCallArgs(src, m.index + m[0].length - 1);
      if (r && r.args.length >= 3) addSlot(unquote(r.args[1]), "style", r.args[2], m.index);
    }
    for (const m of src.matchAll(/DialogAttributes\.ForPart\s*\(/g)) {
      const r = readCallArgs(src, m.index + m[0].length - 1);
      if (r && r.args.length >= 3) addSlot(unquote(r.args[0]), "dialog", r.args[3] ?? "", m.index);
    }
    for (const m of src.matchAll(/Attributes\["data-slot"\]\s*=\s*"([^"]+)"/g)) addSlot(m[1], "attr", "", m.index);

    for (const s of slotRecords) s.classes = evaluate(s.defaultsExpr, constAt, locals, s.at);
    rec.slots = slotRecords;
    result.push(rec);
  }
  return result;
}

function evaluate(expr, constAt, locals, at, depth = 0) {
  let e = (expr || "").trim();
  if (!e || depth > 8) return "";
  const lit = readStringAt(e, 0);
  if (lit && lit.end >= e.length) return lit.text;
  if (/^[A-Za-z_]\w*$/.test(e)) {
    const c = constAt(e, at);
    if (c !== undefined) return c;
    if (locals[e] !== undefined) return evaluate(locals[e], constAt, locals, at, depth + 1);
    return "";
  }
  if (/^[A-Za-z_]\w*\.[A-Za-z_]\w*$/.test(e)) return "";
  const plus = splitTopLevelPlus(e);
  if (plus.length > 1) return plus.map((p) => evaluate(p, constAt, locals, at, depth + 1)).filter(Boolean).join(" ");
  if (e.includes("?")) {
    const q = e.indexOf("?");
    const colon = topLevelColon(e, q);
    return colon >= 0 ? evaluate(e.slice(colon + 1), constAt, locals, at, depth + 1) : "";
  }
  const any = readConcat(e, 0);
  if (any) return any.text;
  const sl = /"((?:[^"\\]|\\.)*)"/.exec(e);
  return sl ? sl[1] : "";
}

const model = {
  generatedAt: new Date().toISOString(),
  officialDir: OFFICIAL,
  awauiDir: AWAUI,
  official: extractOfficial(),
  awaui: extractAwaui(),
};
fs.writeFileSync(OUT, JSON.stringify(model, null, 1));
const off = model.official, aw = model.awaui;
console.log(`wrote ${OUT}`);
console.log(`official: files=${off.length} functions=${off.reduce((a, c) => a + c.components.length, 0)} cvas=${off.reduce((a, c) => a + c.cvas.length, 0)}`);
const filled = aw.reduce((a, f) => a + f.slots.filter((s) => s.classes).length, 0);
const total = aw.reduce((a, f) => a + f.slots.length, 0);
console.log(`awaui:    files=${aw.length} consts=${aw.reduce((a, f) => a + f.consts.length, 0)} cvas=${aw.reduce((a, f) => a + f.cvas.length, 0)} slots=${total} withClasses=${filled}`);
