// SPDX-License-Identifier: LGPL-3.0-or-later
const assert = require("node:assert/strict");
const { spawnSync } = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
const { Parser } = require("commonmark");

function markdownFiles(entry) {
    if (!fs.statSync(entry).isDirectory()) {
        return entry.endsWith(".md") ? [entry] : [];
    }

    return fs.readdirSync(entry).sort().flatMap(name => markdownFiles(path.join(entry, name)));
}

function headingText(heading) {
    const text = [];
    const walker = heading.walker();
    for (let event = walker.next(); event !== null; event = walker.next()) {
        if (!event.entering) {
            continue;
        }

        const { type, literal } = event.node;
        if (type === "text" || type === "code") {
            text.push(literal);
        } else if (type === "softbreak" || type === "linebreak") {
            text.push(" ");
        }
    }

    return text.join("").replace(/^[ \t\r\n]+|[ \t\r\n]+$/g, "").replace(/[ \t\r\n]+/g, " ");
}

function referenceOutline(body) {
    // commonmark.js 0.31.2 counts an extra empty line after a terminal lone CR.
    // Give the reference LF while the probe receives the input's original endings.
    const markdown = body.replace(/^\uFEFF/, "").replace(/\r\n|\r/g, "\n");
    const lines = markdown.split("\n");
    const result = { headings: [], fences: [] };
    const walker = new Parser().parse(markdown).walker();
    let containerDepth = 0;
    for (let event = walker.next(); event !== null; event = walker.next()) {
        const { node, entering } = event;
        if (node.type === "block_quote" || node.type === "item") {
            containerDepth += entering ? 1 : -1;
        } else if (entering && node.type === "heading") {
            const [[line, column]] = node.sourcepos;
            const isAtx = /^#{1,6}(?:[ \t]|$)/.test(lines[line - 1].slice(column - 1));
            result.headings.push({ level: node.level, isAtx, containerDepth, visibleText: headingText(node), line });
        } else if (entering && node.type === "code_block" && node._isFenced) {
            result.fences.push({ info: node.info, content: node.literal, containerDepth, line: node.sourcepos[0][0] });
        }
    }

    return result;
}

const inputs = process.argv.slice(2);
const files = (inputs.length ? inputs : [path.join(__dirname, "corpus")]).flatMap(markdownFiles);
assert(files.length > 0, "Provide at least one .md file or a directory containing Markdown.");

const cases = files.flatMap(file => {
    const source = fs.readFileSync(file, "utf8");
    const lf = source.replace(/\r\n|\r/g, "\n");
    return [
        { name: file, body: source },
        { name: file + " (CRLF)", body: lf.replaceAll("\n", "\r\n") },
        { name: file + " (lone CR)", body: lf.replaceAll("\n", "\r") },
        { name: file + " (BOM)", body: "\uFEFF" + lf.replace(/^\uFEFF/, "") }
    ];
});

function dotnet(args, options) {
    const result = spawnSync("dotnet", args, { encoding: "utf8", maxBuffer: 64 * 1024 * 1024, ...options });
    if (result.error) {
        throw result.error;
    }
    if (result.status !== 0) {
        throw new Error(`dotnet exited with status ${result.status}\n${result.stdout}${result.stderr}`);
    }
    return result.stdout;
}

const probe = path.join(__dirname, "Probe");
dotnet(["build", path.join(probe, "Probe.csproj"), "-p:NuGetAudit=false", "--nologo"]);
const jsonLines = dotnet([path.join(probe, "bin", "Debug", "net10.0", "Probe.dll")],
    { input: JSON.stringify(cases.map(test => test.body)) }).trimEnd().split(/\r?\n/);
assert.equal(jsonLines.length, cases.length, "Expected one outline from the probe per input.");

let matches = 0;
for (const [index, test] of cases.entries()) {
    try {
        assert.deepEqual(JSON.parse(jsonLines[index]), referenceOutline(test.body));
        matches++;
    } catch (error) {
        console.error(`${test.name}\n${error.message}`);
    }
}

console.log(`${matches}/${cases.length} CommonMark outlines matched across ${files.length} files.`);
process.exitCode = matches === cases.length ? 0 : 1;
