// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

// Takes a part of AGENTS.md into the instruction file that holds it, word for word, and checks the result.
//
//   node build/move-guide-parts.mjs move <part>
//       Writes each slice of the part over its marker, a line <!-- slice: <name> --> of the part's file, with its
//       relative links rebased, and puts the part's pointer in the slice's place in AGENTS.md.
//   node build/move-guide-parts.mjs check [<part>...]
//       Checks that each part named is word for word in its file, and that AGENTS.md is the base commit's text with the
//       pointers of those parts and no other difference. Line breaks inside a paragraph don't count.
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';

const guide = 'AGENTS.md';
const base = 'bbb47ba5f7626feae5493873a4de8a010eb1b5c4';
const original = execFileSync('git', ['show', `${base}:${guide}`], { encoding: 'utf8' });

const pointerTo = (name) =>
  `[\`${name}.instructions.md\`](.github/instructions/${name}.instructions.md)`;
const ruleFor = (name) => `[\`.claude/rules/${name}.md\`](.claude/rules/${name}.md) points Claude Code at it`;

// cut is the text a part's pointer takes the place of, from its first words up to the words that follow it, or to the
// end of the file. Each slice is a run of that text, in order, and dropped is a heading the part's file writes itself.
const parts = {
  'package-catalog': {
    cut: ['- **Foundation** — `NCode.Identity.Json`', 'The central extensibility model — **service**'],
    pointer:
      'What each package, host, analyzer and web app is for, with the decisions behind it, is in the package catalog, ' +
      `${pointerTo('package-catalog')}. Read it to find the package that holds a capability, before you add, rename or ` +
      'remove a project, an analyzer or a web app, and before you change a file under `brand/`. ' +
      `${ruleFor('package-catalog')}.\n\n`,
    slices: { catalog: ['- **Foundation** — `NCode.Identity.Json`', 'The central extensibility model — **service**'] },
  },
  landing: {
    cut: ['`integrate`: `pull-request` pushes the', '- integrate: pull-request\n'],
    pointer:
      `What each key does, and why this project sets it as it does, is in ${pointerTo('landing')}. Read it before you ` +
      'run a command that lands or watches a pull request, such as `/ship-plan`, `/run-issues` or `/run-feedback`, ' +
      `before you push a plan's branch without one, and before you change a key. ${ruleFor('landing')}.\n\n`,
    slices: {
      keys: ['`integrate`: `pull-request` pushes the', 'Here the `main` ruleset already requires'],
      reasons: ['Here the `main` ruleset already requires', 'No run lands a pull request whose'],
      hold: ['No run lands a pull request whose', '- integrate: pull-request\n'],
    },
  },
  'plan-tools': {
    cut: ['- **VS Code** (session target Local): pick', '- **Worktrees:** each plan lives'],
    pointer:
      'How VS Code, Copilot CLI and Claude Code each run the workflow, with the agent and the model to pick for a ' +
      'stage, and how the Local prompts and the Copilot skills stay two copies of one workflow, are in ' +
      `${pointerTo('plan-tools')}. Read it before you start a plan or take one on in another tool, when a session can't ` +
      'delegate a stage or shows the **Review Migrations** banner, and before you change a file under ' +
      `\`.github/agents/\`, \`.github/prompts/\` or \`.github/skills/\`. ${ruleFor('plan-tools')}.\n\n`,
    slices: { tools: ['- **VS Code** (session target Local): pick', '- **Worktrees:** each plan lives'] },
    replaced: [['imports this file.', 'imports `AGENTS.md`.']],
    also: {
      cut: ['### Local and Copilot customizations\n', '## Landing\n'],
      dropped: '### Local and Copilot customizations\n',
      slices: { customizations: ['**Both session targets are intentionally supported.**', '## Landing\n'] },
    },
  },
  'copilot-cloud-agent': {
    cut: ['A cloud-agent session stops at **59 minutes**', null],
    pointer:
      "A session of GitHub Copilot's cloud agent stops at **59 minutes**, and only the commits it pushed survive. In " +
      `one, read ${pointerTo('copilot-cloud-agent')} before any other work: it says how to size the session, when to ` +
      `start the gate and which tools the runner has. ${ruleFor('copilot-cloud-agent')}, for a change to ` +
      '`.github/workflows/copilot-setup-steps.yml`.\n',
    slices: { sessions: ['A cloud-agent session stops at **59 minutes**', null] },
  },
};

const fileOf = (name) => `.github/instructions/${name}.instructions.md`;

// The start and end of the text from its first words up to the words that follow it, each of which occurs once.
function locate(text, [from, to]) {
  for (const words of [from, to]) {
    if (words !== null && text.split(words).length !== 2) throw new Error(`Not once in ${guide}: ${words}`);
  }
  return [text.indexOf(from), to === null ? text.length : text.indexOf(to)];
}

// A link target relative to the repository root, written from .github/instructions/.
const rebase = (text) => text.replace(/\]\((?!https?:|#)([^)\s]+)\)/g, '](../../$1)');

// The text with the line breaks inside each paragraph and list item written as one space.
const unwrap = (text) => text.trim().replace(/(?<!\n)\n(?!\n|- )[ \t]*/g, ' ');

// Each slice of a part as its file holds it.
function slicesOf(part) {
  const result = {};
  for (const section of [part, part.also].filter(Boolean)) {
    const [start, end] = locate(original, section.cut);
    let rest = original.slice(start, end);
    if (section.dropped) rest = rest.replace(section.dropped, '');
    for (const [name, range] of Object.entries(section.slices)) {
      let text = original.slice(...locate(original, range));
      if (!rest.trimStart().startsWith(text.trim())) throw new Error(`The slice ${name} leaves text out.`);
      rest = rest.trimStart().slice(text.trim().length);
      for (const [from, to] of part.replaced ?? []) if (text.includes(from)) text = text.replace(from, () => to);
      result[name] = rebase(text.trim());
    }
    if (rest.trim() !== '') throw new Error(`No slice holds: ${rest.trim().slice(0, 80)}`);
  }
  return result;
}

// The guide's text with each named part's pointer in the place of its cut.
function withPointers(text, names) {
  for (const name of names) {
    const part = parts[name];
    for (const [cut, pointer] of [[part.cut, part.pointer], ...(part.also ? [[part.also.cut, '']] : [])]) {
      const [start, end] = locate(text, cut);
      text = text.slice(0, start) + pointer + text.slice(end);
    }
  }
  return text;
}

const [mode, ...names] = process.argv.slice(2);
const unknown = names.filter((name) => !(name in parts));
if ((mode !== 'move' && mode !== 'check') || unknown.length > 0 || (mode === 'move' && names.length !== 1)) {
  console.error('Usage: node build/move-guide-parts.mjs move <part> | check [<part>...]');
  console.error(`Parts: ${Object.keys(parts).join(', ')}`);
  process.exit(2);
}

if (mode === 'move') {
  const [name] = names;
  let text = readFileSync(fileOf(name), 'utf8');
  for (const [slice, content] of Object.entries(slicesOf(parts[name]))) {
    const marker = `<!-- slice: ${slice} -->`;
    if (text.split(marker).length !== 2) throw new Error(`${fileOf(name)} doesn't hold ${marker} once.`);
    text = text.replace(marker, () => content);
  }
  const left = withPointers(readFileSync(guide, 'utf8'), names);
  writeFileSync(fileOf(name), text);
  writeFileSync(guide, left);
  console.log(`${name}: ${fileOf(name)} holds its text, and ${guide} points at it.`);
} else {
  const problems = [];
  // Reads every part, so a text to find that AGENTS.md doesn't hold once shows before the first move.
  for (const [name, part] of Object.entries(parts)) {
    const slices = slicesOf(part);
    if (!names.includes(name)) continue;
    if (!existsSync(fileOf(name))) {
      problems.push(`${fileOf(name)} is missing`);
      continue;
    }
    const text = unwrap(readFileSync(fileOf(name), 'utf8'));
    for (const [slice, content] of Object.entries(slices)) {
      if (text.split(unwrap(content)).length !== 2) problems.push(`${fileOf(name)} doesn't hold ${slice} word for word`);
    }
  }
  if (unwrap(readFileSync(guide, 'utf8')) !== unwrap(withPointers(original, names))) {
    problems.push(`${guide} isn't the text of ${base} with the pointers of: ${names.join(', ') || 'no part'}`);
  }
  for (const problem of problems) console.error(problem);
  if (problems.length > 0) process.exit(1);
  console.log(`${guide} and ${names.length} part(s) hold every word of ${base}.`);
}
