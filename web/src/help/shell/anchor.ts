/** The list-row form of a help anchor: the attribute only on the first row (the scanner reads this call, so keep its shape). */
export const helpFirst = (index: number, anchor: string): { 'data-help'?: string } => (index === 0 ? { 'data-help': anchor } : {});
