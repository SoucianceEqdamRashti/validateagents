import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

const { render } = await import(pathToFileURL(process.argv[2]));
const outputDirectory = process.argv[3];
mkdirSync(outputDirectory, { recursive: true });
const source = name => readFileSync(new URL(name + ".mmd", import.meta.url), "utf8");
const full = source("chart");
const overview = source("overview");
const pairs = text => [...text.matchAll(/^\s*(s\d+|\[\*\]) --> (s\d+)/gm)].map(([, from, to]) => from + "/" + to);
const fullPairs = new Set(pairs(full));
for (const pair of pairs(overview)) {
  if (!fullPairs.has(pair)) throw new Error("Overview transition missing from the generated chart: " + pair);
}

const classifications = `
  class s0,s1 write
  class s2,s4 stop
  class s3,s5,s9 publish
  class s6,s7,s8 recover
  class s11,s12 fence
  class s10 complete
`;
for (const [name, mermaid] of [["overview", overview], ["chart", full + classifications]]) {
  const diagram = render(mermaid, {
    idPrefix: name, limit: 1_000_000, outputLimit: 8_000_000, maxEdges: 10_000,
    fontFamily: "Consolas, Menlo, monospace", fontSize: 17, padding: 24,
  });
  const svg = diagram.svg.replace(
    /(<g class="pele-cluster [^"]+"[^>]*><rect x="([^"]+)"[^>]*\bwidth="([^"]+)"[^>]*>[\s\S]*?<text class="pele-cluster-label" x=")[^"]+/g,
    (_, prefix, left, width) => prefix + (Number(left) + Number(width) / 2),
  );
  writeFileSync(join(outputDirectory, name + ".svg"), svg);
  console.log(name, diagram.width, diagram.height, pairs(mermaid).length + " model and start arrows");
}
