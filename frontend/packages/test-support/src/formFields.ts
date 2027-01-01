/** The slice of an HTML input that {@link fieldsOf} reads. */
export type FormField = { readonly name: string; readonly value: string };

/**
 * The slice of a DOM node that {@link fieldsOf} searches, which a form, a page or any other element is, so a workspace
 * that type-checks without the DOM library can load this package.
 */
export type FieldRoot = {
  readonly querySelectorAll: (selector: 'input') => Iterable<FormField>;
};

/** The fields a form or a page posts, by name, with the value each one holds, so a test compares them all at once. */
export function fieldsOf(root: FieldRoot): Record<string, string> {
  return Object.fromEntries(
    Array.from(root.querySelectorAll('input'), ({ name, value }) => [name, value]),
  );
}
