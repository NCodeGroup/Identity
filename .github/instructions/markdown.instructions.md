---
description: "NCode.Identity Markdown conventions — how the prose of the repository's Markdown files and the documentation site's pages fills its lines, and how a page's code block includes part of a file."
applyTo: "**/*.md,docs/site/**/*.mdx"
---

# Markdown

- ✅ **Prose fills its lines to 120 columns, as a doc comment does.** A paragraph, list item or blockquote fills each
  line with as many whole words as fit within 120 columns and keeps its prefix on every line: a list item's marker and
  continuation indent, a blockquote's `> `. A link `[text](target)` and a backtick code span each count as one word,
  together with any punctuation joined to them, so a link longer than the room a line has sits alone on its line. A
  heading, a table row, a fenced or indented code block, an HTML line, a link reference definition, a callout's
  `[!NOTE]` line, the front matter, a hard break (two trailing spaces) and a metadata line of a decision record's
  header, such as `- **Status:** Accepted`, which `build/adr-index.ps1` reads whole, and an `import` or `export` line of
  a page of the documentation site, an `.mdx` file under `docs/site/`, which MDX reads as JavaScript, keep their lines;
  outside them, only a line that holds such a link alone runs past 120 columns. The `doc comment fill` stage of
  [`build/dod.ps1`](../../build/dod.ps1) runs [`build/doc-comment-fill.ps1`](../../build/doc-comment-fill.ps1) over the
  whole tree, which fails a paragraph when a line runs past 120 columns or leaves room for the next line's first word;
  `-Fix` reflows the paragraphs it reports. The script exits 1 when it lists a paragraph and throws on a `-Path` that
  names no file, so a Done-when reads its exit code or counts the lines it prints, as
  [`powershell.instructions.md`](powershell.instructions.md) says. See
  [ADR-1515](../../docs/decisions/1515-comments-and-markdown-prose-fill-their-lines-to-120-columns-and-the-definition-of-done-checks-every-paragraph.md).
- 👁 **A change refills each paragraph it edits, and only those.** A name or a sentence that lengthens or shortens a
  line refills its whole paragraph, so no line keeps room for the next line's first word; a paragraph the change does
  not edit keeps its lines. A step that renames a name or a link across Markdown files, such as citations retargeted to
  another repository, refills each paragraph the rename edits in the same step, and its Done-when compares each file
  with the text the step gives for it, the rename applied and each paragraph it edits refilled, so a review finds no
  paragraph left to refill. The files the project template owns, which `AGENTS.md` lists, keep the template's layout,
  and the check skips them, as it skips `frontend/AGENTS.md`, which `turbo` writes, and every file in a `vendor` folder.
- 👁 **A block that includes part of a file starts at text that is on one line of that file.** The documentation site's
  build, which `./build/dod.ps1` doesn't run, fails when a code block's `from="…"` text is on more than one line of the
  file its `file=` names, so where the block's first line repeats there, start the block at a comment of its own above
  that line.
