import { createTheme, defaultVariantColorsResolver, type MantineColorsTuple, type VariantColorsResolver } from '@mantine/core';

// Control Room (0.29.3). Index 6 is the tone's strong colour; helpers that name a Mantine colour (red, orange, yellow, teal, green, blue, gray) pick up the tone without code changes.
const action: MantineColorsTuple = ['#E7EEFC', '#C9D8F7', '#A5C0F8', '#7FA6F5', '#5B8DEF', '#3F73E3', '#1F5BD8', '#1949B0', '#153C8E', '#102E70'];
const gray: MantineColorsTuple = ['#F5F7F9', '#ECEFF2', '#E3E8ED', '#D5DBE1', '#B8C2CC', '#8C98A5', '#5F6B78', '#4A5562', '#2A3340', '#14191F'];
// Night palette: 7 = body, 6 = panels and inputs, 4 = borders, 0 = text.
const dark: MantineColorsTuple = ['#E6EBF0', '#C6CFD8', '#9AA6B2', '#7C8896', '#29323D', '#232B35', '#161C23', '#0E1217', '#0A0E12', '#06090C'];
const red: MantineColorsTuple = ['#FCE9E7', '#F8D3CF', '#F0AAA3', '#E8786C', '#E0574A', '#D03A2B', '#C42B1C', '#A8241A', '#8C1D15', '#701710'];
const orange: MantineColorsTuple = ['#FDEEDF', '#FADCBF', '#F5BB84', '#F0A058', '#F08A3C', '#E2741F', '#D9650F', '#B4510A', '#8F4108', '#6B3006'];
const yellow: MantineColorsTuple = ['#FFF9DB', '#FFF3C4', '#FFE98A', '#FFDE50', '#F8D321', '#F5CB0A', '#F2C200', '#C79F00', '#6B5300', '#4A3A00'];
const teal: MantineColorsTuple = ['#DFF1F4', '#BFE3E9', '#8FDDEA', '#5CC9DB', '#3DB8CF', '#1D96AB', '#0B7A8F', '#0A6576', '#085260', '#063E49'];
const green: MantineColorsTuple = ['#E2F2E7', '#C4E5CD', '#86D9A0', '#5CC27C', '#2E9E55', '#25893F', '#1E7B3A', '#1A6A32', '#14562A', '#0F4220'];

// The light variant is the tone's chip (background + text), which also follows night shift through the tokens.
const toneOf: Record<string, string> = { red: 'stopped', orange: 'warning', yellow: 'caution', teal: 'running', cyan: 'running', green: 'done', gray: 'neutral' };

const variantColorResolver: VariantColorsResolver = (input) => {
  const base = defaultVariantColorsResolver(input);
  const tone = input.color ? toneOf[input.color] : undefined;
  if (input.variant === 'light' && tone) {
    return { ...base, background: `var(--cmx-${tone}-bg)`, hover: `var(--cmx-${tone}-bg)`, color: `var(--cmx-${tone}-fg)` };
  }
  // Filled action: the on-action ink (white in light, near-black on the lighter night blue).
  if (input.variant === 'filled' && (input.color === 'action' || input.color === 'blue')) return { ...base, color: 'var(--cmx-on-action)' };
  if (input.variant === 'light' && (input.color === 'action' || input.color === 'blue')) {
    return { ...base, background: 'var(--cmx-selected)', hover: 'var(--cmx-selected)', color: 'var(--cmx-action)' };
  }
  return base;
};

export const theme = createTheme({
  primaryColor: 'action',
  primaryShade: { light: 6, dark: 4 },
  autoContrast: true,
  colors: { action, blue: action, gray, dark, red, orange, yellow, teal, cyan: teal, green },
  variantColorResolver,
  defaultRadius: 4,
  radius: { xs: '2px', sm: '4px', md: '6px', lg: '8px', xl: '12px' },
  fontFamily: '"IBM Plex Sans", "IBM Plex Sans Arabic", system-ui, -apple-system, "Segoe UI", Roboto, "Noto Sans Arabic", sans-serif',
  fontFamilyMonospace: '"IBM Plex Mono", ui-monospace, "SF Mono", Menlo, Consolas, monospace',
  headings: { fontWeight: '600' },
  components: {
    Card: { defaultProps: { withBorder: true, radius: 'md', padding: 'lg' } },
    Paper: { defaultProps: { radius: 'md' } },
    Button: { defaultProps: { radius: 4 } },
    Input: { defaultProps: { radius: 4 } },
    Badge: { defaultProps: { variant: 'light', radius: 4 } },
    // Floating surfaces sit on a 1 px line with at most the xs shadow (Control Room).
    Menu: { defaultProps: { shadow: 'xs' } },
    Popover: { defaultProps: { shadow: 'xs' } },
    Combobox: { defaultProps: { shadow: 'xs' } },
    HoverCard: { defaultProps: { shadow: 'xs' } },
    Modal: { defaultProps: { centered: true, radius: 'md', overlayProps: { blur: 2 } } },
  },
});
