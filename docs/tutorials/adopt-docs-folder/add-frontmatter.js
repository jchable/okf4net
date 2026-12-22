// SPDX-License-Identifier: LGPL-3.0-or-later
// Worked example for docs/tutorials/adopting-okf-on-an-existing-docs-folder.md:
// adds the producer-grade frontmatter keys OKF asks of a concept (type, title,
// description) plus resource and tags to every Markdown file of a docs folder.
// title = first H1; description = first paragraph, folded to one line.
// Files that already start with a frontmatter fence are left alone.
// The `overrides` and `upstreamName` tables below are specific to the MkDocs
// docs the tutorial converts: replace them for your own project.
//
// usage: node add-frontmatter.js <folder> <url-prefix-of-the-sources>
const fs = require("fs");
const path = require("path");

const root = process.argv[2];
const blobBase = process.argv[3]; // e.g. https://github.com/mkdocs/mkdocs/blob/<commit>/docs/
// Files whose first paragraph is not a usable description (here: a mkdocs-click
// directive whose options come first) get one written by a human.
const overrides = {
  "user-guide/cli.md": "Reference for the mkdocs command line: the build, serve, new, gh-deploy and get-deps commands and their options.",
};
// The upstream home page is index.md, a name OKF reserves for the generated
// directory listing, so it is renamed home.md first; resource still names the original.
const upstreamName = { "home.md": "index.md" };
const typeOf = (rel) =>
  rel.startsWith("dev-guide/") ? "developer-guide"
  : rel.startsWith("about/") ? "project-info"
  : "guide";

function* walk(dir) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) yield* walk(p);
    else if (e.name.endsWith(".md")) yield p;
  }
}

const q = (s) => JSON.stringify(s); // a JSON string is a valid YAML double-quoted scalar

for (const file of walk(root)) {
  const rel = path.relative(root, file).split(path.sep).join("/");
  if (rel === "index.md") continue;
  const text = fs.readFileSync(file, "utf8");
  if (/^---\r?\n/.test(text)) continue;
  const lines = text.split(/\r?\n/);
  const h1 = lines.findIndex((l) => /^# \S/.test(l));
  const title = h1 >= 0 ? lines[h1].slice(2).trim() : path.basename(rel, ".md");
  let i = h1 + 1;
  while (i < lines.length && (lines[i].trim() === "" || /^(#|\[|!\[|```|>|-{3,}|:::)/.test(lines[i]))) i++;
  const para = [];
  for (; i < lines.length && lines[i].trim() !== ""; i++) para.push(lines[i].trim());
  const description = (overrides[rel] || para.join(" ") || title).replace(/\s+/g, " ").slice(0, 280);
  const section = rel.includes("/") ? rel.split("/")[0] : "getting-started";
  const fm = `---\ntype: ${typeOf(rel)}\ntitle: ${q(title)}\ndescription: ${q(description)}\nresource: ${q(blobBase + (upstreamName[rel] || rel))}\ntags: [mkdocs, ${section}]\n---\n`;
  fs.writeFileSync(file, fm + text);
}
