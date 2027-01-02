/** Formats an ISO-8601 instant for display, falling back to the raw value if it is unparseable. */
export function formatInstant(value: string): string {
  const parsed = Date.parse(value);
  return Number.isNaN(parsed) ? value : new Date(parsed).toLocaleString();
}
