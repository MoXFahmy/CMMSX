/** A transfer arrives now, or ships and arrives when the receiving store receives it. */
export type TransferMode = 'now' | 'ship';

/**
 * What a transfer form starts on: serial parts and stores of the same site arrive now, stores of different sites ship. Until both stores are chosen
 * there is nothing to ship, so it stays on "now" (the server's own default).
 */
export function defaultMode(fromSiteId: string | null, toSiteId: string | null, serial: boolean): TransferMode {
  if (serial || fromSiteId === null || toSiteId === null) return 'now';
  return fromSiteId === toSiteId ? 'now' : 'ship';
}

export type ShipmentStatus = 'InTransit' | 'PartlyReceived' | 'Received' | 'Returned' | 'Closed';
export type ShipmentEnd = { id: string; code: string; name: string; siteName: string };
export type ShipmentRow = { id: string; number: string; from: ShipmentEnd | null; to: ShipmentEnd | null; shippedOn: string; status: ShipmentStatus; lines: number; valueInTransit: number };
export type ShipmentLine = {
  id: string; partId: string; partNumber: string; partName: string; unit: string; quantity: number; received: number; sentBack: number; lost: number; inTransit: number;
  unitCost: number; batchNumber?: string | null; expiryDate?: string | null; lossReason?: string | null;
};
export type ShipmentActions = { receive: boolean; sendBack: boolean; closeShort: boolean };
export type ShipmentDetail = {
  id: string; number: string; status: ShipmentStatus; from: ShipmentEnd | null; to: ShipmentEnd | null; shippedOn: string; shippedByName?: string | null; note?: string | null;
  valueInTransit: number; lines: ShipmentLine[]; actions: ShipmentActions;
};
export type DestinationStore = { id: string; code: string; name: string; siteId: string; siteName: string };

/** The receive request: each line with a quantity (what is still in transit unless the person typed another); lines with nothing to receive are left out. */
export function receiveBody(lines: { id: string; inTransit: number }[], typed: Record<string, number | ''>, date: string | null) {
  return {
    date,
    lines: lines.map((l) => ({ lineId: l.id, quantity: Number(typed[l.id] ?? l.inTransit) })).filter((l) => l.quantity > 0),
  };
}

/** The buttons a person gets on a shipment: the server's flags (what they can see of each end), and only with inventory.transact. */
export function shipmentActions(flags: ShipmentActions, canTransact: boolean): ShipmentActions {
  return { receive: canTransact && flags.receive, sendBack: canTransact && flags.sendBack, closeShort: canTransact && flags.closeShort };
}
