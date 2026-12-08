/**
 * Help 2 (0.44.0): where `/settings/<sub>` sends the person when `<sub>` is not one of the tabs they can see (empty, unknown, or a tab their
 * role hides): the organization tab, which everyone sees, so the address always names the tab on the screen. `null` keeps the address.
 */
export function settingsTabRedirect(sub: string | undefined, values: string[]): string | null {
  return sub && values.includes(sub) ? null : '/settings/organization';
}
