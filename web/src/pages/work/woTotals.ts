/**
 * The cost lines of a work order's totals card (0.17.0): labour (staff), parts, other, and contractor when there is any — contractor lines plus
 * company-linked labour, which the server moves out of labour — so the lines always add up to the total.
 */
export function costLines(t: { laborCost: number; partsCost: number; otherCost: number; contractorCost: number; totalCost: number }): { key: string; value: number }[] {
  return [
    { key: 'wo.laborCost', value: t.laborCost }, { key: 'wo.partsCost', value: t.partsCost }, { key: 'wo.otherCost', value: t.otherCost },
    ...(t.contractorCost ? [{ key: 'contractors.cost', value: t.contractorCost }] : []),
  ];
}

/** The planned tool line of the planned-against-actual card (0.41.0): only when tools are planned with a cost. */
export function plannedToolLine(p: { toolCost?: number | null }): { key: string; value: number }[] {
  return (p.toolCost ?? 0) > 0 ? [{ key: 'plan.tools', value: p.toolCost! }] : [];
}

/** What the tool charges on the costs list add up to: the actual side of the tools line (they are inside "other costs" in the totals). */
export const toolActual = (costs: { total: number; toolCheckoutId?: string | null }[]): number =>
  Math.round(costs.filter((c) => !!c.toolCheckoutId).reduce((a, c) => a + c.total, 0) * 100) / 100;
