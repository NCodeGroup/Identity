---
description: "NCode.Identity frontend conventions — the TypeScript and TSX files under frontend/."
applyTo: "frontend/**/*.{ts,tsx}"
---

# Frontend conventions

- ✅ **A JSDoc comment fits within 120 columns.** Each paragraph fills its lines with as many whole words as fit, a
  `{@link …}` and a backtick code span counting as one word. Prettier's `printWidth` of 100 governs code and never
  rewraps comments, so the width is held by the author or by `./build/doc-comment-fill.ps1 -Fix`. The `doc comment fill`
  stage of [`build/dod.ps1`](../../build/dod.ps1) checks the paragraphs that a change adds or edits. See
  [ADR-1515](../../docs/decisions/1515-comments-and-markdown-prose-fill-their-lines-to-120-columns-and-the-definition-of-done-checks-the-paragraphs-a-change-touches.md).
- ✅ **A `//` comment fills its lines to 120 columns too.** A paragraph of `//` lines at one indent fills each line with
  as many whole words as fit within 120 columns, like a JSDoc paragraph. Prettier never rewraps a comment, so the
  `doc comment fill` stage of [`build/dod.ps1`](../../build/dod.ps1) checks the `//` paragraphs that a change adds or
  edits, and `./build/doc-comment-fill.ps1 -Fix` reflows them. A line whose text starts with white space or holds two
  spaces in a row keeps its layout, as a sample or an aligned listing does, and so do a directive, such as
  `eslint-disable-next-line` or `@ts-expect-error`, and a `// See ADR-NNNN` citation line. See
  [ADR-1515](../../docs/decisions/1515-comments-and-markdown-prose-fill-their-lines-to-120-columns-and-the-definition-of-done-checks-the-paragraphs-a-change-touches.md).
- 👁 **Every route of the management console has its row in the route table of ADR-1255.** A change that adds a route to
  `frontend/apps/mgmt/src/routes.ts` adds its row to the table in
  [ADR-1255](../../docs/decisions/1255-the-management-consoles-url-is-its-navigation-state-and-every-scopes-surface-has-its-own-address.md)
  in the same change, so the decision record names every address the console answers.
- 👁 **A comment names the repository of another repository's decision record.** A code comment cites another
  repository's decision record as `<owner>/<repo> ADR-NNNN` with a link into that repository on the same line, or cites
  this repository's own record that links it, such as
  [ADR-1516](../../docs/decisions/1516-the-frontends-are-themed-with-ncode-brands-instrument-design-system-taken-from-a-vendored-release.md),
  the record that themes the frontends with NCode Brand's design system, for NCode Brand's rules; a bare `ADR-NNNN`
  names one of this repository's records. [`build/adr-index.ps1`](../../build/adr-index.ps1), which the `adr index`
  stage of [`build/dod.ps1`](../../build/dod.ps1) runs, fails a bare number from 1000 that names no record in
  `docs/decisions/` and leaves unchecked a `<owner>/<repo> ADR-NNNN` citation whose line links into that repository.
