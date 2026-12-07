/** The help content plugin's modules (src/build/helpContent.ts), for tsc -b. Load a language through content.ts's loadHelp only. */
declare module 'virtual:cmx-help/en' {
  const c: import('./types').HelpContent;
  export default c;
}
declare module 'virtual:cmx-help/ar' {
  const c: import('./types').HelpContent;
  export default c;
}
/** The newest What's new version, or '' (the only help module the first load may import, D2). */
declare module 'virtual:cmx-help/meta' {
  export const latest: string;
}
