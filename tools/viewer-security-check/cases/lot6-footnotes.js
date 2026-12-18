// SPDX-License-Identifier: LGPL-3.0-or-later
"use strict";

exports.register = function ({ check, assert, renderBody }) {
  check("Footnote_references_and_definitions_render_with_backlinks_and_counter_ids", () => {
    const body = renderBody("First[^policy] and again[^policy]. `[^policy]` \\[^policy]\n\n"
      + "[^policy]: A **formatted** note.\n\n    A second paragraph.\n");
    const refs = Array.from(body.querySelectorAll("sup a"));
    assert(refs.length === 2, "expected two references outside code and escapes");
    const note = body.querySelector("ol li");
    assert(/^okf-footnote-\d+$/.test(note.id), note.id);
    assert(note.querySelector("strong").textContent === "formatted", note.innerHTML);
    assert(note.textContent.includes("A second paragraph."), note.textContent);
    for (const ref of refs) {
      assert(ref.getAttribute("href") === "#" + note.id, ref.outerHTML);
      assert(/^okf-footnote-ref-\d+$/.test(ref.id), ref.id);
      assert(note.querySelector('a[href="#' + ref.id + '"]'), ref.id);
    }
    assert(refs[0].id !== refs[1].id, "each reference needs a distinct backlink");
  });

  check("A_hostile_footnote_label_cannot_clobber_the_dom", () => {
    const body = renderBody('Claim[^okf-body][^__proto__][^x"onclick="bad].\n\n'
      + '[^okf-body]: <a id="okf-body" name="okf-body">note</a>\n\n'
      + '[^__proto__]: Another note\n\n[^x"onclick="bad]: Last note');
    assert(body.querySelectorAll("ol li").length === 3, "all labels should resolve");
    assert(!body.querySelector('[name], [onclick], [id="okf-body"], [id="__proto__"]'), body.innerHTML);
    assert(Array.from(body.querySelectorAll("[id]")).every(el => /^okf-footnote-(ref-)?\d+$/.test(el.id)), body.innerHTML);
  });

  check("A_footnote_definition_that_looks_like_a_link_reference_definition_is_a_footnote", () => {
    const body = renderBody("Claim.[^policy]\n\n[^policy]: /policies/rev.md");
    assert(body.querySelector("sup a")?.textContent === "1", body.innerHTML);
    assert(body.querySelector("ol li")?.textContent.includes("/policies/rev.md"), body.innerHTML);
  });
};
