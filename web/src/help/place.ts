import { createContext, useContext } from 'react';

/**
 * Where the help pages live: `/help` in the full app, `/tech/help` on the phone (D1), and the device Do it now and the pictures are for.
 * The phone's pages and help sheet set PHONE around the shared parts (the drawer's body, the guide, What's new, the start card), so their
 * links stay inside the technician view.
 */
export type HelpPlace = { base: '/help' | '/tech/help'; device: 'desktop' | 'phone' };
export const DESKTOP: HelpPlace = { base: '/help', device: 'desktop' };
export const PHONE: HelpPlace = { base: '/tech/help', device: 'phone' };

export const HelpPlaceContext = createContext<HelpPlace>(DESKTOP);
export const useHelpPlace = (): HelpPlace => useContext(HelpPlaceContext);
