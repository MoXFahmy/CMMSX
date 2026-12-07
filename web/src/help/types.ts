export type Lang = 'en' | 'ar';
export type Bi = { en: string; ar: string };
export type Role = 'technician' | 'engineer' | 'storekeeper' | 'admin' | 'requester';
export type PathRole = Exclude<Role, 'requester'>;
export type Kind = 'start' | 'learn' | 'task';
export type Device = 'phone' | 'desktop';
export type Note = 'info' | 'tip' | 'warning';
export type CaptureUser = 'admin' | 'engineer' | 'technician' | 'storekeeper' | 'requester' | 'none';
export type Action =
  | ['goto', string] | ['click', string] | ['fill', string, string | Bi] | ['select', string, string | Bi] | ['check', string]
  | ['press', string] | ['wait', string] | ['gone', string] | ['scroll', string] | ['offline', boolean] | ['sign', string] | ['scan', string]
  | ['tab', string] | ['open', string] | ['back'];
export type Crop = 'main' | 'page' | 'drawer' | 'modal' | `region:${string}`;
export type CaptureShot = { id: string; do: Action[]; crop?: Crop };
export type Capture = { user: CaptureUser; fixtures?: Record<string, string>; start: string; shots: CaptureShot[]; script?: string };
export type GuideStepFile = { text: Bi; anchor?: string; shot: string | null; noShot?: string; note?: Note };
export type GuideFile = {
  schema: 1; id: string; kind: Kind; device: Device; module: string; roles: Role[]; since: string;
  routes: string[]; permissions: string[]; offline?: boolean; doItNow?: string;
  title: Bi; summary: Bi; keywords: { en: string[]; ar: string[] }; steps: GuideStepFile[]; related: string[]; capture: Capture;
};
export type Box = [number, number, number, number];
export type ShotEntry = { file: string; w: number; h: number; scale: number; boxes: Record<string, Box>; raw: string };
export type Manifest = { version: string; frozenAt: string; shots: Record<string, ShotEntry> };
export type ShotRef = { url: string | null; w: number; h: number; scale: number; boxes: Record<string, Box> };
export type Guide = Omit<GuideFile, 'title' | 'summary' | 'keywords' | 'steps' | 'capture' | 'schema'> & {
  title: string; summary: string; keywords: string[]; other: { title: string; keywords: string[] };
  steps: { text: string; anchor?: string; note?: Note; shot: ShotRef | null; noShot?: string }[];
};
export type ModuleFile = { key: string; icon: string; title: Bi; text: Bi; anyOf?: string[] };
export type ModuleText = { key: string; icon: string; title: string; text: string; anyOf?: string[]; other: { title: string } };
export type WhatsNewFile = { version: string; date: string; items: { roles: Role[]; title: Bi; text: Bi; guide?: string }[] };
export type WhatsNewRelease = { version: string; date: string; items: { roles: Role[]; title: string; text: string; guide?: string }[] };
export type HelpContent = { lang: Lang; guides: Guide[]; modules: ModuleText[]; paths: Record<PathRole, string[]>; synonyms: string[][]; whatsNew: WhatsNewRelease[] };
export type AllowEntry = { screen: string; reason: string };
