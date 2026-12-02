/**
 * The activity log's keys each settings page owns, for its "Last changed by" line (0.30.0). PUT /settings is shared by several pages, so each
 * page asks only for its own keys: an e-mail change is never shown as the organization page's. The server logs a changed setting as
 * "settings.<key>" and the organization's name as "name".
 */
const own = (...keys: string[]) => keys.map((k) => `settings.${k}`);

/** The Organization card: its name and the fields it saves. */
export const ORGANIZATION_KEYS = ['name', ...own(
  'currency', 'defaultTaxPercent', 'defaultLanguage', 'timeZone', 'terminology', 'terminologyArabic',
  'assetNumberPrefix', 'assetNumberPadding', 'autoNumberAssets', 'workOrderNumberPrefix', 'workRequestNumberPrefix', 'purchaseOrderNumberPrefix',
  'purchaseRequestNumberPrefix', 'restartNumbersYearly',
  'requireCompletionNotes', 'requireLaborToComplete', 'requireAllTasksDone', 'requireReadingSteps', 'requireFailureCodeForBreakdowns', 'commentRequiredFor',
  'autoStartWork', 'autoGeneratePm', 'pmSkipAssetStatuses', 'pmNonWorkingDays', 'pmNoStacking', 'slaTargets', 'workingHours',
  'followUpDefault', 'followUpTemplateId', 'requiredCodes', 'codeCheckEnabled',
)];

export const NOTIFICATION_KEYS = own('emailEnabled', 'disabledEmails', 'emailRecipients');
export const PURCHASING_KEYS = own('purchaseRequestRecipientIds');
export const CONTRACT_KEYS = own('contractAlertRecipientIds');
export const LISTS_KEYS = own('listLabels');
