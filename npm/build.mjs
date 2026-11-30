// Builds the npm packages from AOT release artifacts.
//   node npm/build.mjs <version> <artifacts-dir>
// <artifacts-dir>/<rid>/contextmcp[.exe] for each RID below. Output: npm/dist/<package>/
import { cpSync, mkdirSync, readFileSync, writeFileSync, existsSync, chmodSync, rmSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const [version, artifacts] = process.argv.slice(2);
if (!version || !artifacts) {
  console.error("usage: node npm/build.mjs <version> <artifacts-dir>");
  process.exit(1);
}

const targets = [
  { rid: "win-x64", os: "win32", cpu: "x64" },
  { rid: "win-arm64", os: "win32", cpu: "arm64" },
  { rid: "osx-x64", os: "darwin", cpu: "x64" },
  { rid: "osx-arm64", os: "darwin", cpu: "arm64" },
  { rid: "linux-x64", os: "linux", cpu: "x64" },
  { rid: "linux-arm64", os: "linux", cpu: "arm64" },
];

const dist = join(here, "dist");
rmSync(dist, { recursive: true, force: true });

const main = JSON.parse(readFileSync(join(here, "package.json"), "utf8"));
main.version = version;
main.optionalDependencies = {};

for (const t of targets) {
  const name = `@adepture/contextmcp-${t.os}-${t.cpu}`;
  const exe = t.os === "win32" ? "contextmcp.exe" : "contextmcp";
  const src = join(artifacts, t.rid, exe);
  if (!existsSync(src)) throw new Error(`missing artifact ${src}`);

  const dir = join(dist, `contextmcp-${t.os}-${t.cpu}`);
  mkdirSync(join(dir, "bin"), { recursive: true });
  cpSync(src, join(dir, "bin", exe));
  if (t.os !== "win32") chmodSync(join(dir, "bin", exe), 0o755);
  writeFileSync(join(dir, "package.json"), JSON.stringify({
    name, version,
    description: `contextmcp native binary for ${t.os}-${t.cpu}`,
    license: "MIT",
    repository: main.repository,
    os: [t.os], cpu: [t.cpu],
    files: ["bin/"],
  }, null, 2));
  main.optionalDependencies[name] = version;
}

const mainDir = join(dist, "contextmcp");
mkdirSync(mainDir, { recursive: true });
cpSync(join(here, "bin"), join(mainDir, "bin"), { recursive: true });
cpSync(join(here, "..", "README.md"), join(mainDir, "README.md"));
writeFileSync(join(mainDir, "package.json"), JSON.stringify(main, null, 2));
console.log(`built ${targets.length + 1} packages in ${dist}`);
