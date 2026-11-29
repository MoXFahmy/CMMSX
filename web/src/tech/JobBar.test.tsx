import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import '@/i18n';
import { JobBar } from './JobBar';

const bar = (status: Parameters<typeof JobBar>[0]['status']) => renderHtml(<JobBar status={status} onStart={() => {}} onHold={() => {}} onFinish={() => {}} />);
const labels = (html: string) => [...html.matchAll(/<button[\s\S]*?<\/button>/g)].map((m) => m[0].replace(/<[^>]+>/g, ''));

describe('job action bar', () => {
  it('shows hold, start and complete for an open job, without icons and with labels that wrap rather than clip', () => {
    const html = bar('Open');
    expect(labels(html)).toEqual(['Hold', 'Start work', 'Complete']);
    expect(html).not.toContain('mantine-Button-section');
    expect(html.match(/class="[^"]*tech-wrap-label/g)).toHaveLength(3);
  });

  it('shows pause and finish while the work runs, start and complete when held, nothing once done', () => {
    expect(labels(bar('InProgress'))).toEqual(['Pause', 'Finish the job']);
    expect(labels(bar('OnHold'))).toEqual(['Start work', 'Complete']);
    expect(bar('Completed')).not.toContain('<button');
  });
});
