import path from "node:path";
import { fileURLToPath } from "node:url";

export const EXPECTED_OFFICIAL_COMMIT = "7d685c2bd1f478c9227ccf762c5724d98d15bbcd";

export const HERE = path.dirname(fileURLToPath(import.meta.url));
export const REPO = path.resolve(HERE, "..", "..");
export const OFFICIAL_ROOT = path.resolve(process.env.SHADCN_UI_DIR || "D:/ui");
const APP = path.join(OFFICIAL_ROOT, "apps/v4");

export const PATHS = {
  officialUi: path.join(APP, "registry/new-york-v4/ui"),
  officialExamples: path.join(APP, "registry/new-york-v4/examples"),
  officialDocs: path.join(APP, "content/docs"),
  officialConfig: path.join(APP, "lib/config.ts"),
  officialCss: path.join(APP, "app/globals.css"),
  awauiShadcn: path.join(REPO, "src/AwAUI.Shadcn"),
  awauiGallery: path.join(REPO, "samples/ShadcnGallery/ShadcnGallery"),
  awauiCss: path.join(REPO, "src/AwAUI.Shadcn/Styles/shadcn.css"),
};
