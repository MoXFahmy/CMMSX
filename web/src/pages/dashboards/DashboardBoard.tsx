import { Grid } from '@mantine/core';
import { Widget } from './widgets';
import { visibleWidgets, type WidgetView } from './dashboards';

/** A dashboard's widgets in their order: full ones on a row of their own, half ones two by two (one column on a phone). Each widget fetches its own data. */
export function DashboardBoard({ widgets }: { widgets: WidgetView[] }) {
  return (
    <Grid gutter="lg">
      {visibleWidgets(widgets).map((w) => (
        <Grid.Col key={w.id} span={{ base: 12, md: w.width === 'full' ? 12 : 6 }} style={{ minWidth: 0 }}><Widget w={w} /></Grid.Col>
      ))}
    </Grid>
  );
}
