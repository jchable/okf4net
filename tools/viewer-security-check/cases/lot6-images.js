// SPDX-License-Identifier: LGPL-3.0-or-later
"use strict";

exports.register = function ({ check, assert, renderBody }) {
  check("lot6: the sanitized image uses the generation-time path and keeps its alt text", () => {
    const body = renderBody("![Diagram](/media/caf%C3%A9.png) ![Large](large.png)", {}, null, {
      "/media/caf%C3%A9.png": { src: "../~okf-images/1.png" },
      "large.png": { note: "Image exceeds the copied asset budget." },
    });
    const [image, large] = body.querySelectorAll("img");
    assert(image.getAttribute("src") === "../~okf-images/1.png", image.outerHTML);
    assert(image.alt === "Diagram", image.outerHTML);
    assert(!large.hasAttribute("src") && large.title.includes("budget"), large.outerHTML);
  });

  check("lot6: unresolved and non-web images cannot fetch from a file URL", () => {
    const targets = ["../../outside.png", "/outside.png", "//host/share.png", "%2e%2e/out.png",
      "%2F", "%00", "%", "%zz", "%C3%28", "..%2f..", "C:/x", "urn:x", "a:b.md",
      "file:///outside.png", "data:image/png;base64,abc", "mailto:x", "missing.png"];
    const remote = "https://example.test/a.png";
    const body = renderBody(targets.map(src => `![Image](${src})`).join(" ")
      + ` <img src="../raw-html.png"> ![Remote](${remote})`, {}, null, { [remote]: { src: remote } });
    const images = Array.from(body.querySelectorAll("img"));
    assert(images.length === targets.length + 2, body.innerHTML);
    assert(images.slice(0, -1).every(img => !img.hasAttribute("src")), body.innerHTML);
    assert(images.at(-1).getAttribute("src") === remote, images.at(-1).outerHTML);
  });
};
