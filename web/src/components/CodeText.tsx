import { Text, type TextProps } from '@mantine/core';
import type { ReactNode } from 'react';

/** A code (work order, request, asset, part or PO number, a reading): IBM Plex Mono, tabular figures, always left-to-right even inside Arabic text. */
export function CodeText({ children, className, ...rest }: { children: ReactNode; className?: string } & Omit<TextProps, 'children' | 'className'>) {
  return <Text component="span" dir="ltr" className={className ? `cmx-code ${className}` : 'cmx-code'} inherit {...rest}>{children}</Text>;
}
