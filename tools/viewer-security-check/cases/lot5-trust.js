// SPDX-License-Identifier: LGPL-3.0-or-later
"use strict";

exports.register = function (h) {
  const { check, checkAsync, assert, okfSite, openPage, type, treeLink } = h;

  check("lot5: stale worklist counts malformed deadlines without inventing an instant", () => {
    const site = okfSite().OkfSite;
    assert(site.staleCount([{ staleAfterMalformed: true, staleAfterMs: null },
      { staleAfterMs: 100 }, { staleAfterMs: 101 }, { staleAfterMs: null }], 100) === 2,
    "expected one malformed and one stale at the equal instant");
    assert(!site.isStale(null, 100), "an absent instant became stale");
  });

  for (const id of ["lot5-malformed", "lot5-list", "lot5-mapping"]) {
    checkAsync(`lot5: ${id} is malformed in explorer, palette and page, using OkfShapes`, async () => {
      const window = await openPage(`${id}.html`, {
        beforeParse(w) {
          // Observe the actual sink, including assignments before load. This fixture's
          // body is innocuous; hostile frontmatter must never be passed to innerHTML.
          const descriptor = Object.getOwnPropertyDescriptor(w.Element.prototype, "innerHTML");
          Object.defineProperty(w.Element.prototype, "innerHTML", {
            ...descriptor,
            set(value) {
              if (/__lot5|archived/.test(String(value))) { throw new Error("hostile frontmatter reached innerHTML"); }
              descriptor.set.call(this, value);
            },
          });
        },
      });
      const doc = window.document;
      const concept = window.OKF_INDEX.concepts.find(c => c.id === id);
      assert(concept.staleAfterMalformed === true && concept.staleAfterMs === null, "index lost malformed state");
      const expected = window.OkfShapes.icon("malformed", "flag").lastElementChild.outerHTML;
      function marker(container) {
        const mark = container && container.querySelector("svg .okf-malformed-mark");
        assert(mark && mark.outerHTML === expected, "missing or independently drawn malformed shape");
        assert(container.textContent.includes("malformed-stale-after"), "missing explicit malformed text");
      }
      marker(treeLink(window, id).parentElement);
      const head = doc.querySelector(".okf-page-head");
      marker(head.querySelector(".okf-chip-stale"));
      assert(head.querySelector(".okf-chip-status").textContent ===
        (id === "lot5-malformed" ? "unknown (<img src=x onerror=window.__lot5=1>)" : "unknown (archived)"), "unknown status lost raw text");
      assert(!head.querySelector("img, script"), "hostile frontmatter became markup");
      doc.querySelector(".okf-palette-open").click();
      type(window, doc.getElementById("okf-palette-input"), id);
      marker(doc.querySelector('[role="option"]'));
      doc.dispatchEvent(new window.Event("visibilitychange"));
      marker(head.querySelector(".okf-chip-stale"));
      assert(window.__lot5 === undefined, "hostile text executed");
    });
  }

  checkAsync("lot5: graph legend, drawer and stale worklist retain malformed deadlines", async () => {
    const window = await openPage("graph.html", { hash: "#lot5-malformed" });
    const doc = window.document;
    const legend = doc.getElementById("okf-graph-legend");
    assert(legend.querySelector(".okf-malformed-mark") && legend.textContent.includes("malformed-stale-after"), "graph legend lost malformed marker");
    assert(doc.getElementById("okf-graph-detail").querySelector(".okf-malformed-mark"), "drawer lost malformed marker");
    const section = doc.getElementById("okf-facet-freshness").parentElement;
    const input = section.querySelector("input");
    input.click();
    assert(doc.getElementById("okf-graph-detail").textContent.includes("malformed-stale-after"), "stale filter excludes malformed concept");
  });

  checkAsync("lot5: an unreadable verification date is unverified and stays raw in frontmatter", async () => {
    const window = await openPage("lot5-unreadable-review.html");
    const doc = window.document;
    const concept = window.OKF_INDEX.concepts.find(c => c.id === "lot5-unreadable-review");
    assert(concept.trust === "unverified", "unreadable event raised trust");
    const chip = doc.querySelector(".okf-chip-trust");
    assert(chip.textContent === "unverified" && !chip.querySelector("svg"), "unreadable event supplied a glyph or verifier");
    assert(doc.getElementById("okf-fm").textContent.includes("<b>2026-07-01</b>"), "raw date disappeared");
  });
};
