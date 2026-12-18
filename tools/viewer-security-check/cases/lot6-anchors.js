// SPDX-License-Identifier: LGPL-3.0-or-later
"use strict";

exports.register = function (h) {
  const { check, assert, renderBody } = h;

  for (const raw of ["../../canary.md", "%2e%2e/x.md", "/asset.png", "//host", "/../b.md", "../img/p.png", "?rev=1"]) {
    check("lot6: an unrewired anchor is inactive for " + raw, () => {
      const link = renderBody(`[link](${raw})`).querySelector("a");
      assert(link && !link.hasAttribute("href"), "authored href is still live");
      assert(link.title.includes("not a concept"), "inactive link has no explanation");
      assert(!link.classList.contains("broken"), "inactive link is marked broken");
    });
  }

  check("lot6: a percent-encoded colon is rewired before scheme validation", () => {
    const body = renderBody("[target](a%3Ab.md)", {
      "a%3Ab.md": { href: "~alias.html", exists: true },
    });
    assert(body.querySelector("a").getAttribute("href") === "~alias.html", "encoded colon link was lost");
  });

  check("lot6: numeric and named entities match the decoded link table", () => {
    const body = renderBody("[numeric](</target&#46;md>) [named](/plus&amp;name.md)", {
      "/target.md": { href: "target.html", exists: true },
      "/plus&name.md": { href: "plus%26name.html", exists: true },
    });
    const hrefs = Array.from(body.querySelectorAll("a"), a => a.getAttribute("href"));
    assert(hrefs.join(" ") === "target.html plus%26name.html", hrefs.join(" "));
  });

  check("lot6: pure fragments and allowed external URLs remain active", () => {
    const hrefs = ["#x", "https://example.test/x", "http://example.test/x", "mailto:person@example.test"];
    const body = renderBody(hrefs.map(href => `[link](${href})`).join(" "));
    assert(Array.from(body.querySelectorAll("a"), a => a.getAttribute("href")).join(" ") === hrefs.join(" "), "safe href changed");
  });
};
