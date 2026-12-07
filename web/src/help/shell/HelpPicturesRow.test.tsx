import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml } from '@/test/render';
import { HelpPicturesRow } from './HelpPicturesRow';

const noop = () => {};
const MB = 1048576;

describe('the Sync page\'s help pictures row (F25)', () => {
  it('shows the count kept on this phone with Download now', () => {
    const html = renderHtml(<HelpPicturesRow state={{ have: 12, total: 40, bytes: 1.5 * MB }} saveData={false} onDownload={noop} />);
    expect(html).toContain('Help pictures on this phone: 12 of 40 (1.5 MB)');
    expect(html).toContain('Download now');
    expect(html).toContain('data-help="tech.sync.help-pictures"');
  });

  it('says none are kept yet before the first download', () => {
    expect(renderHtml(<HelpPicturesRow state={null} saveData={false} onDownload={noop} />)).toContain('No help pictures on this phone yet.');
    expect(renderHtml(<HelpPicturesRow state={{ have: 0, total: 0, bytes: 0 }} saveData={false} onDownload={noop} />)).toContain('No help pictures on this phone yet.');
  });

  it('says Data Saver is on in place of Download now', () => {
    const html = renderHtml(<HelpPicturesRow state={{ have: 3, total: 40, bytes: 0.25 * MB }} saveData onDownload={noop} />);
    expect(html).toContain('Help pictures on this phone: 3 of 40 (0.3 MB)');
    expect(html).toContain('Data Saver is on, so pictures are not downloaded.');
    expect(html).not.toContain('Download now');
  });

  it('offers no Download now offline (no onDownload)', () => {
    expect(renderHtml(<HelpPicturesRow state={{ have: 12, total: 40, bytes: 1.5 * MB }} saveData={false} />)).not.toContain('Download now');
  });
});
