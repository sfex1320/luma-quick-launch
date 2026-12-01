/** Presentation only: preserve the stored name and launch identity. */
export function displayEntryName(name: string, kind: string): string {
  return kind === 'app' && name.length > 4 ? name.replace(/\.lnk$/i, '') : name;
}
