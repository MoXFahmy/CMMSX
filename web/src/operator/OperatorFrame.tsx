import { Center, Group, Paper, Stack, Text, Title } from '@mantine/core';
import type { ReactNode } from 'react';

/** The card the console's sign-in and setup pages sit in: the Control Room look, English only. */
export function OperatorFrame({ title, subtitle, children }: { title: string; subtitle?: string; children: ReactNode }) {
  return (
    <Center mih="100vh" p="md" style={{ background: 'var(--cmx-canvas)' }}>
      <Stack w="100%" maw={440} gap="lg">
        <Group gap="sm" justify="center"><img src="/favicon.svg" width={40} height={40} alt="" /><Title order={2} fw={600}>CMX Console</Title></Group>
        <Paper withBorder radius={6} p="xl" style={{ background: 'var(--cmx-panel)', borderColor: 'var(--cmx-line)' }}>
          <Stack gap={4} mb="lg"><Title order={3}>{title}</Title>{subtitle && <Text c="dimmed" fz="sm">{subtitle}</Text>}</Stack>
          {children}
        </Paper>
      </Stack>
    </Center>
  );
}
