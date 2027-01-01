/** The fields a form or a page posts, with the value each one holds, for a test to compare. */
export function fieldsOf(root: ParentNode): Record<string, string> {
  return Object.fromEntries(
    Array.from(root.querySelectorAll('input')).map((input) => [input.name, input.value]),
  );
}
