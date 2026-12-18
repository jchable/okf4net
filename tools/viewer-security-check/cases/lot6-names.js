// SPDX-License-Identifier: LGPL-3.0-or-later
"use strict";

exports.register = function (h) {
  const { check, assert, okfSite, renderBody } = h;

  check("lot6: the index path is encoded one segment at a time", () => {
    const resolve = okfSite().OkfSite.resolve;
    const href = resolve("../../", "my folder/café%20#(1).html");
    assert(href === "../../my%20folder/caf%C3%A9%2520%23%281%29.html", href);
  });

  check("lot6: an escaped percent and a raw space in one destination resolve together", () => {
    const target = "café%25 notes.md#usage";
    const href = "caf%C3%A9%25%20notes.html#usage";
    const body = renderBody(`[target](<${target}>)`, { [target]: { href, exists: true } });
    const actual = body.querySelector("a").getAttribute("href");
    assert(actual === href, actual);
  });

  check("lot6: literal percent escapes in file names are decoded only once", () => {
    const body = renderBody("[space](my%20concept.md) [percent](my%2520concept.md)", {
      "my%20concept.md": { href: "my%20concept.html", exists: true },
      "my%2520concept.md": { href: "my%2520concept.html", exists: true },
    });
    const hrefs = Array.from(body.querySelectorAll("a"), a => a.getAttribute("href"));
    assert(hrefs.join(" ") === "my%20concept.html my%2520concept.html", hrefs.join(" "));
  });
};
