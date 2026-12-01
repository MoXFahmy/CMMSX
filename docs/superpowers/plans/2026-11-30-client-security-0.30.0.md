# CMX 0.30.0 Client Security Controls Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give each client organization two-step sign-in (authenticator, recovery codes, web passkeys), allowed networks, sign-in alerts,
session limits, a security page with quarterly access reviews, a monthly export, a deletion certificate and a public trust page, and close
the security carry-overs, without changing anything for an organization until its administrator sets it up.

**Architecture:** One sign-in gate (`SignInGate`) owns every path to a client session: password or passkey → a 5-minute pending ticket →
second step → CMX's existing `UserSession` (the 0.29.4 console pattern). A single master key (`Security:MasterKey`, from a Secrets Manager
secret replicated to Ireland) derives the recovery-code hash key and the data-protection key-ring wrapping key. New organization rules live in
`SecuritySettings` (JSON) and are saved by their own endpoints so older pages can't reset them. Part 2 (governance) reads the same data.

**Tech Stack:** ASP.NET Core 10 minimal APIs, ASP.NET Core Identity 10 (built-in passkeys, store schema v3), EF Core 10 / SQL Server,
xUnit + `SkippableFact` + `ApiFixture`, React 19 + Mantine 8 + react-query + Vitest (no DOM), `qrcode` (already a dependency), AWS
CloudFormation (`infra/aws/cmms.yml`, `infra/aws/dr.yml`).

**Spec:** `docs/superpowers/specs/2026-11-30-client-security-0.30.0-design.md` (approved 30 Nov 2026). Section numbers below (§6.1 …) refer
to it. Read it before any task.

## Global Constraints

- Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/security-0.30.0`, branch `feature/security-0.30.0`. Helpers in
  `H=/Users/mohamedfahmy/Projects/cmx-helpers`. Server tests: `WT=$WT $H/cmx-test "FullyQualifiedName~<TestClass>"`. Migrations:
  `WT=$WT $H/cmx-ef <Name>`. Web tests: `WT=$WT $H/cmx-web <file-or-filter>` (Docker; the Mac has no Node). Web production build: commit first, then
  `BRANCH=feature/security-0.30.0 $H/cmx-web-build` (builds the committed head in a Linux clone). Never run `npm` on the Mac. Run one SQL-backed command at a time (the `cmmsx-sql-1`
  container runs out of memory); if tests stall, drop only leftover `CmmsTest_%` databases.
- Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Merging, releasing, pushing and deploying happen only in
  Task 24 (the controller session, under the owner's 30 Nov go-ahead for 0.30.0); implementer subagents never merge, push or release.
- Never print, log or commit the database password, the signing key, `Security:MasterKey`, tokens, TOTP secrets, recovery codes or
  visitors' IP addresses. Logs carry ids only (no e-mail addresses, no names).
- Keep the owner's e-mail and personal data out of code, docs, tests and logs (the local Google Drive path contains it: refer to the Drive
  folder as "Drive `01 CMMS/1000 CMX`").
- **Nothing changes for an organization until its administrator sets it up:** every new setting defaults to today's behaviour (D1).
- Every person-facing text exists in English and Arabic: server text through `Translator.T(...)` with its Arabic in
  `server/FourC.Cmms.Api/Localization/ar.json`; web text in `web/src/locales/en.json` and `ar.json`. `ArabicCoverageTests` and the web's
  `alignment.test.ts` / `locales.test.ts` stay green. The console (`/operator`) stays English only.
- Server tests are `[SkippableFact]` starting with `Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");` and use the
  helpers in `Loop.cs` (`OrgAsync`, `UserAsync`, `Ok`, `Bad`, `DbAsync`, `RowsAsync`).
- New client endpoints for personal security live under `/api/auth/me/…` (exempt from the read-only subscription gate like today's
  `/api/auth/*`). New organization rules live under `/api/settings/security/…` with `RequirePermission(Permissions.SettingsManage)`.
- Every security action writes an activity entry with `AuditLog.Event(...)`; each new event name gets an English and Arabic label wherever
  existing events such as `DeviceSignedOut` get theirs (0.29.2 made activity lines bilingual).
- Groups (§6.1): **Administrators** = `users.manage` or `settings.manage`; **Approvers** = `purchasing.approve` or
  `purchasing.approveRequests`; **Buyers** = `purchasing.create`; **Everyone**. Allowed networks cover **office users** = `Seats.Classify`
  returns `UserType.Office` (D8).
- Exact values from the spec: pending ticket 5 minutes; TOTP RFC 6238 SHA-1, 6 digits, 30 s, ±1 step, never twice; 10 recovery codes
  `XXXX-XXXX`; identity lockout 8 tries / 10 minutes (unchanged); idle options 15, 30, 60, 120, 240, 480, 720 minutes (default 720);
  maximum session options none, 8, 12, 24, 72, 168, 720 hours (default none); new-country window 90 days; known devices pruned after 180
  days unused; device cookie `cmx.device` 400 days; link-e-mail cap 50 per organization per day (`Mail:LinkEmailsPerOrgPerDay`); reset
  cooldown 5 minutes; SES alarms bounce ≥ 5 %, complaint ≥ 0.1 %; access review due 3 months after the last sign-off; monthly export on the
  1st (organization time zone), kept 7 days; Ireland export copies expire after 30 days; inactive = no sign-in for 90 days, invitation unused
  for 30 days; API keys older than 90 days flagged.
- UI follows the Control Room look from 0.29.3 (existing Settings components, `PageHeader`, Mantine). Print pages follow the existing
  `*/print` routes (browser Save as PDF); no server-made PDFs.
- Rulings made during the build go to a decisions log in Drive `01 CMMS/1000 CMX`, named `CMX 0.30.0 decisions made during the build.md`
  (rulings R1…, each with "cost if wrong"); the controller session writes it.

## Review Focus

1. **A phone whose clock is off.** A code from two steps away is refused with the normal "That code didn't work" message plus a hint to
   check the phone's time; the attempt counts toward lockout once. Test in Task 7.
2. **The same code sent twice** (double tap, two tabs). The first succeeds and signs in; the second is refused without ending the first
   session. Test in Task 7.
3. **An administrator saving allowed networks when CMX can't see their address** (no viewer header). Saving is refused with "CMX can't tell
   your address, so this list can't be saved safely" instead of locking everyone out. Test in Task 10.
4. **People without an e-mail address** (shared workshop accounts). Two-step setup, admin resets, sign-in alerts and reminders work and
   simply send no e-mail; nothing throws. Tests in Tasks 6 and 11.
5. **A read-only organization** (subscription ended, 14-day window). People can still sign in with two-step, set it up, use recovery codes
   and sign out devices; administrators can't change organization rules (the gate refuses, as for any change). Test in Task 6.

---

### Task 0: Baseline

**Files:** none changed.

- [ ] **Step 1:** Nothing to install on the Mac: web and mobile run in Docker inside the gate and the `cmx-web` helpers.
- [ ] **Step 2:** Run `WT=$WT BRANCH=feature/security-0.30.0 bash $H/gate.sh`, then read `$H/gate.log`.
  Expected: `SERVER_EXIT=0`, `WEB_EXIT=0`, `BASH-N-OK`, `SHELLCHECK-OK`, `ACTIONLINT-OK`, security check passing. Record the server and web
  test counts as R1. If the server run crashes from memory, re-run the server part alone once and record that.

---

## Part 1: sign-in

### Task 1: Schema for 0.30.0

One migration for the whole release (re-made after the rebase onto 0.29.7 if the snapshot conflicts).

**Files:**
- Modify: `server/FourC.Cmms.Core/Identity/Identity.cs` (`AppUser`), `server/FourC.Cmms.Core/Identity/UserSession.cs`,
  `server/FourC.Cmms.Core/Tenancy/Tenant.cs` (`Tenant`, `SecuritySettings`, `TenantSettings`),
  `server/FourC.Cmms.Core/Notifications/OutboundEmail.cs`, `server/FourC.Cmms.Core/Platform/Operators.cs` (`ClientDeletion`),
  `server/FourC.Cmms.Core/Data/CmmsDbContext.cs`, `server/FourC.Cmms.Api/Program.cs` (Identity store schema version)
- Create: `server/FourC.Cmms.Core/Identity/KnownDevice.cs`, `server/FourC.Cmms.Core/Identity/AccessReview.cs`,
  `server/FourC.Cmms.Core/Data/Migrations/<timestamp>_ClientSecurity030.cs` (generated)
- Test: `server/FourC.Cmms.Tests/ClientSecuritySchemaTests.cs`

**Interfaces (Produces):**
- `AppUser`: `string? ProtectedTotpSecret` (max 500), `DateTimeOffset? TwoStepEnabledAt`, `long? LastTotpStep`,
  `List<string> RecoveryCodeHashes` (mapped like `Operator.RecoveryCodeHashes`), `bool MustChangePassword`, `DateTimeOffset? TwoStepNudgedAt`.
- `UserSession`: `string? Country` (max 2), `DateTimeOffset? NotAfter`, `bool AppSession`.
- `KnownDevice : Entity, ITenantOwned` — `Guid TenantId, Guid UserId, string DeviceKeyHash (64), string DeviceName (120),
  DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, string? LastCountry (2)`; unique index `(UserId, DeviceKeyHash)`; DbSet `KnownDevices`.
- `[Flags] enum TwoStepGroups { None = 0, Administrators = 1, Approvers = 2, Buyers = 4, Everyone = 8 }` in `Tenant.cs`.
- `SecuritySettings` adds: `TwoStepGroups RequireTwoStepFor`, `List<string> AllowedNetworks = []`, `bool NetworksCoverApiKeys`,
  `int? IdleMinutes`, `int? MaxSessionHours`, `bool SignInAlerts`, `DateOnly? AccessReviewReminderSentFor`.
- `TenantSettings.MonthlyExport` (bool); `Tenant.LastMonthlyExportFor` (`DateOnly?`, first day of the month done).
- `enum AccessReviewDecision { Keep = 1, Changed = 2, Deactivated = 3 }`; `AccessReview : Entity, ITenantOwned` — `Guid TenantId,
  DateTimeOffset StartedAt, Guid StartedById, string StartedByName, DateTimeOffset? SignedOffAt, Guid? SignedOffById, string? SignedOffByName,
  string Rows (JSON), string? Snapshot, string? Fingerprint (64), string? VerificationCode (19), int PeopleCount`; unique filtered index on
  `VerificationCode`; DbSet `AccessReviews`.
- `OutboundEmail.ProtectedToken` (`string?`, max 1000). `ClientDeletion.CertificateCode` (`string?`, 19, unique filtered).
- Identity store schema pinned to version 3 so the passkeys table exists (`o.Stores.SchemaVersion = IdentitySchemaVersions.Version3` in
  `AddIdentityCore`); confirm the generated migration creates the passkeys table and no other Identity change.

- [ ] **Step 1: Write the failing tests** in `ClientSecuritySchemaTests`:
  - `New_settings_default_to_todays_behaviour`: a fresh `SecuritySettings` has `RequireTwoStepFor == None`, empty `AllowedNetworks`,
    `IdleMinutes == null`, `MaxSessionHours == null`, `SignInAlerts == false`; `new TenantSettings().MonthlyExport == false`.
  - `Old_settings_json_reads_with_new_defaults`: deserialising the JSON of a 0.29.6 `TenantSettings` (no new keys) gives the defaults above.
  - `Schema_has_the_new_tables` (SkippableFact): `DbAsync` can add and read back a `KnownDevice`, an `AccessReview`, an `AppUser` with two
    recovery hashes, and the passkeys table exists (query `INFORMATION_SCHEMA.TABLES`).
- [ ] **Step 2:** Run `WT=$WT $H/cmx-test "FullyQualifiedName~ClientSecuritySchemaTests"`. Expected: FAIL (compile errors on the new members).
- [ ] **Step 3:** Add the members and mappings above; run `WT=$WT $H/cmx-ef ClientSecurity030`; read the migration and check it only adds.
- [ ] **Step 4:** Run the tests again. Expected: PASS. Also run `FullyQualifiedName~TenantSettingsTests|FullyQualifiedName~OperatorAuthTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): schema for client security controls`.

### Task 2: Master key, shared two-step primitives, keyed recovery codes

**Files:**
- Move: `server/FourC.Cmms.Api/Features/Console/Totp.cs` → `server/FourC.Cmms.Api/Infrastructure/TwoStep/Totp.cs` (keep `Totp`,
  `Base32`); split `RecoveryCodes` into `Infrastructure/TwoStep/RecoveryCodes.cs`; namespace `FourC.Cmms.Api.Infrastructure`.
- Create: `server/FourC.Cmms.Api/Infrastructure/TwoStep/SecurityKeys.cs`
- Modify: `Features/Console/OperatorAuth.cs`, `Features/Console/ConsoleOperatorEndpoints.cs` (operator sign-in and the new endpoint),
  `Program.cs` (register `SecurityKeys`), `server/FourC.Cmms.Tests/TestSettings.cs` (a fixed test master key),
  `web/src/operator/*` (banner + "Make new recovery codes"), `infra/aws/cmms.yml` (secret, task secret, execution-role read),
  `deploy/aws/bootstrap.yml` (only if the deploy role lacks what creating a replicated secret needs)
- Test: `server/FourC.Cmms.Tests/TotpTests.cs` (existing; update usings), `server/FourC.Cmms.Tests/SecurityKeyTests.cs`,
  `server/FourC.Cmms.Tests/OperatorAuthTests.cs` (add), `web/src/operator/session.test.ts` (add)

**Interfaces (Produces):**
- `public sealed class SecurityKeys` — `static SecurityKeys FromConfig(IConfiguration config)` reading `Security:MasterKey` (when set,
  at least 32 characters, else start-up fails naming the setting); `bool Configured`; `byte[] RecoveryCodeKey` (HKDF-SHA-256 of the master
  key, info `"cmx/recovery-codes/v2"`; when not configured, of the constant `"cmx-unconfigured"`, with a start-up warning outside
  Development); `byte[]? KeyRingKey` (info `"cmx/key-ring/v1"`; null when not configured). Registered as a singleton.
- `Totp.Uri(string issuer, string account, byte[] secret)` (issuer now a parameter; the console passes `"CMX Console"`, clients `"CMX"`).
- `RecoveryCodes.New(byte[] key) -> (string[] Codes, List<string> Hashes)`; `RecoveryCodes.Hash(string code, byte[] key) -> string`
  (`"v2:" + hex(HMAC-SHA-256)` of today's normalisation); `RecoveryCodes.LegacyHash(string code)` (today's SHA-256 hex);
  `RecoveryCodes.TryUse(List<string> hashes, string? code, byte[] key) -> bool` (matches `v2:` entries by key and un-prefixed ones by
  legacy hash, constant-time as today); `RecoveryCodes.HasLegacy(IEnumerable<string> hashes) -> bool`.
- Console: `POST /api/operator/auth/me/recovery-codes` `{ code }` (current authenticator code) → `{ codes: string[] }`; the operator's
  `/api/operator/auth/me` answer gains `recoveryCodesOutdated: bool`.
- AWS: secret `SecurityKeySecret` (`AWS::SecretsManager::Secret`, `DeletionPolicy: Retain`, `UpdateReplacePolicy: Retain`,
  `GenerateSecretString` with `GenerateStringKey: masterKey`, length 64, no punctuation, `ReplicaRegions` = the Ireland region the stack
  already replicates files to); task secret `Security__MasterKey` ← `${SecurityKeySecret}:masterKey::`.

- [ ] **Step 1: Write the failing tests:**
  - `SecurityKeyTests.Short_master_key_stops_the_start` (message names `Security:MasterKey`); `Derived_keys_differ_and_are_stable`
    (same master → same keys; recovery key ≠ key-ring key); `Unconfigured_has_no_key_ring_key`.
  - `TotpTests` adds `Recovery_codes_are_keyed` (`Hash(code, keyA) != Hash(code, keyB)`, both start with `"v2:"`),
    `Legacy_hashes_still_work_once` (a list with `LegacyHash(c)` lets `TryUse(list, c, key)` succeed once, then false),
    `Typed_variants_match` (lower case, no dash, spaces).
  - `OperatorAuthTests.Old_codes_flag_the_operator` (an operator seeded with legacy hashes gets `recoveryCodesOutdated == true`; after
    `POST /api/operator/auth/me/recovery-codes` with a valid code it is false and the old codes no longer work);
    `New_codes_need_the_authenticator_code` (wrong code → 400, codes unchanged).
- [ ] **Step 2:** Run `FullyQualifiedName~SecurityKeyTests|FullyQualifiedName~TotpTests|FullyQualifiedName~OperatorAuthTests`. Expected: FAIL.
- [ ] **Step 3:** Implement as in Interfaces; operator setup and reset write `v2:` hashes; operator sign-in passes `SecurityKeys.RecoveryCodeKey`.
- [ ] **Step 4:** Web: the console shell shows a banner "Your recovery codes use an old format. Make new ones." with a button that asks for
  an authenticator code and shows the new codes once (reuse the setup page's code list). Pure helper `needsNewCodes(me)` in
  `web/src/operator/session.ts` with a test.
- [ ] **Step 5:** Infra: add the secret, the task secret and `secretsmanager:GetSecretValue` on it for the execution role. Run `$H/cmx-lint`.
  Expected: clean. Check `deploy/aws/bootstrap.yml` grants the deploy role what creating a replicated secret needs; if not, add it and record
  R2 ("owner re-runs bootstrap before deploying 0.30.0").
- [ ] **Step 6:** Run the Step 2 tests and `WT=$WT $H/cmx-web src/operator`. Expected: PASS.
- [ ] **Step 7:** Commit `feat(0.30.0): master key, shared two-step code, keyed recovery codes`.

### Task 3: Key ring encrypted outside the database

**Files:**
- Create: `server/FourC.Cmms.Api/Infrastructure/TwoStep/KeyRingProtection.cs`
- Modify: `Program.cs` (data-protection registration), `Features/Console/OperatorAuth.cs` (re-protect on read)
- Test: `server/FourC.Cmms.Tests/KeyRingTests.cs`

**Interfaces:**
- Consumes: `SecurityKeys.KeyRingKey`.
- Produces: `KeyRingEncryptor : IXmlEncryptor` and `KeyRingDecryptor : IXmlDecryptor` (AES-256-GCM, random 12-byte nonce, XML element
  `<cmxEncryptedKey v="1" nonce=".." tag="..">base64</cmxEncryptedKey>`); `static IDataProtectionBuilder ProtectKeysWithMasterKey(this
  IDataProtectionBuilder b, SecurityKeys keys)` (no-op when not configured); `static Task EnsureEncryptedDefaultKeyAsync(IServiceProvider sp)`
  run at start-up: if configured and the current default key's XML isn't encrypted, create a new key activating now (once).
- `OperatorAuth.UnprotectSecret` re-protects and saves the operator's secret when the protector reports it needs migration.

- [ ] **Step 1: Write the failing tests** in `KeyRingTests`: `Encryptor_round_trips` (decrypt(encrypt(x)) == x; ciphertext lacks the
  plain key text); `Wrong_master_key_cannot_decrypt` (throws `CryptographicException`); `Start_up_adds_an_encrypted_default_key`
  (SkippableFact with the fixture's master key: the `DataProtectionKeys` table has a row containing `cmxEncryptedKey`);
  `Values_protected_before_still_open` (protect with an unencrypted ring, then unprotect after the encrypted key is added).
- [ ] **Step 2:** Run `FullyQualifiedName~KeyRingTests`. Expected: FAIL.
- [ ] **Step 3:** Implement and register; leave existing keys untouched.
- [ ] **Step 4:** Run `FullyQualifiedName~KeyRingTests|FullyQualifiedName~OperatorAuthTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): data-protection key ring encrypted with the master key`.

### Task 4: Link e-mails without stored tokens; cap, cooldown and alarms

**Files:**
- Modify: `server/FourC.Cmms.Api/Features/EmailOutbox.cs`, `Features/EmailSenderService.cs`, `Features/AuthEndpoints.cs`
  (forgot-password, resend-confirmation, register), `Features/PasswordLinks.cs`, `Features/Console/OperatorAuth.cs`,
  the `ClientSecurity030` migration (one SQL statement, Step 3), `infra/aws/cmms.yml` (alarms)
- Create: `server/FourC.Cmms.Api/Features/LinkMail.cs`
- Test: `server/FourC.Cmms.Tests/LinkMailTests.cs`

**Interfaces (Produces):**
- `public const string LinkMail.TokenSlot = "{{cmx-link-token}}"`; link e-mails are built with the slot in the URL and the token stored
  data-protected (purpose `"OutboundEmail.LinkToken"`) in `OutboundEmail.ProtectedToken`. The sender fills the slot in a copy at send time;
  when the row becomes Sent or Failed, `ProtectedToken` is set to null and the stored bodies keep only the slot (`ForgetKeyText` covers
  `user.invite`, `user.invite.self`, `user.reset`, `signup.confirm` and `operator.setup`).
- Event keys: anonymous triggers use `user.reset`, `user.invite.self` (Forgot password for a person who never set a password) and
  `signup.confirm`; administrators' and the console's invitations keep `user.invite`.
- `static Task<bool> LinkMail.AllowedAsync(CmmsDbContext db, Guid tenantId, DateTimeOffset now, IConfiguration config, CancellationToken ct)`:
  false when the organization queued ≥ `Mail:LinkEmailsPerOrgPerDay` (default 50) rows with the three anonymous keys in the last 24 hours;
  logs `LinkEmailCapReached {TenantId}` (warning).
- `static Task<bool> PasswordLinks.CoolingDownAsync(CmmsDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct)`: true when a
  link was created for the person less than 5 minutes ago (uses `PasswordLink.CreatedAt`).
- AWS: `AWS::Logs::MetricFilter` on the app log group for `LinkEmailCapReached` → metric `CMX/LinkEmailCapReached`, alarm ≥ 1 in 1 hour;
  two `AWS::CloudWatch::Alarm` on `AWS/SES` `Reputation.BounceRate` ≥ 0.05 and `Reputation.ComplaintRate` ≥ 0.001; all to `AlertTopic`.

- [ ] **Step 1: Write the failing tests** in `LinkMailTests`:
  - `Queued_link_email_holds_no_token` (after Forgot password, the row's bodies contain the slot and not the token; the recorded sent message
    in `fx.Emails` has a working link whose token sets a password).
  - `Sent_row_forgets_the_token` (`ProtectedToken == null` after sending; bodies still hold only the slot).
  - `Old_sent_rows_lose_their_tokens` (a seeded Sent `user.reset` row with `token=abc` in its body is blanked by the migration's SQL, run
    through `DbAsync`).
  - `Cap_stops_anonymous_link_emails_quietly` (with `Mail:LinkEmailsPerOrgPerDay = 2`: three Forgot-password requests for three people all
    answer 200 `{ ok: true }`; only two rows exist).
  - `Admin_invitations_are_not_capped` (cap 2: an administrator invites 3 people → 3 `user.invite` rows).
  - `Second_reset_within_5_minutes_sends_nothing` (two Forgot-password requests for one person → one row, both 200).
  - `Admin_resend_ignores_the_cooldown` (resend invitation twice → two rows).
- [ ] **Step 2:** Run `FullyQualifiedName~LinkMailTests`. Expected: FAIL.
- [ ] **Step 3:** Implement. Add to the migration's `Up`: `UPDATE OutboundEmails SET HtmlBody = N'', TextBody = N'' WHERE EventKey IN
  (N'user.invite', N'user.reset', N'signup.confirm', N'operator.setup') AND Status <> <the Pending value>`.
- [ ] **Step 4:** Add the alarms; run `$H/cmx-lint`. Expected: clean.
- [ ] **Step 5:** Run `FullyQualifiedName~LinkMailTests|FullyQualifiedName~PasswordLinkTests|FullyQualifiedName~SignUpConfirmationTests|FullyQualifiedName~OperatorAuthTests`.
  Expected: PASS.
- [ ] **Step 6:** Commit `feat(0.30.0): no raw tokens in stored e-mails; link-email cap, reset cooldown, SES alarms`.

### Task 5: Who must use two-step

**Files:**
- Create: `server/FourC.Cmms.Api/Features/TwoStepRules.cs`, `web/src/pages/settings/TwoStepRule.tsx`, `web/src/pages/settings/twoStepRule.ts`,
  `web/src/components/TwoStepNudge.tsx`
- Modify: `Features/SecurityEndpoints.cs` (new routes), `Features/AuthEndpoints.cs` (`/auth/me` gains `twoStep`),
  `web/src/pages/settings/SecuritySettings.tsx`, `web/src/api/types.ts`, `web/src/components/AppLayout.tsx` (nudge), locales
- Test: `server/FourC.Cmms.Tests/TwoStepRuleTests.cs`, `web/src/pages/settings/twoStepRule.test.ts`

**Interfaces (Produces):**
- `static bool TwoStepRules.Covers(TwoStepGroups groups, IReadOnlySet<string> permissions)`;
  `static Task<bool> TwoStepRules.RequiredAsync(CmmsDbContext db, PermissionService perms, AppUser user, CancellationToken ct)` (false for
  service accounts); `static Task<(int Asked, int Already)> TwoStepRules.PreviewAsync(CmmsDbContext db, TwoStepGroups groups, CancellationToken ct)`
  (active people covered; `Asked` = those without `TwoStepEnabledAt`).
- `GET /api/settings/security/two-step` → `{ requireFor: string[], asked, already }`; `PUT` same path `{ requireFor: string[] }` (values
  `administrators`, `approvers`, `buyers`, `everyone`) → same shape, activity diff `security.requireTwoStepFor`;
  `POST /api/settings/security/two-step/preview` `{ requireFor }` → `{ asked, already }`.
- `/api/auth/me` adds `twoStep: { enabled: bool, required: bool, nudge: bool }`; `nudge` is true when the person has `settings.manage`,
  the organization requires nobody, and `TwoStepNudgedAt` is null or older than 7 days. `POST /api/auth/me/two-step/nudge-seen` sets it now.

- [ ] **Step 1: Write the failing tests** in `TwoStepRuleTests`: `Groups_follow_permissions_not_role_names` (a custom role holding only
  `purchasing.create` is covered by Buyers, not Administrators); `Everyone_covers_requesters`; `Service_accounts_never_covered`;
  `Preview_counts_people_without_two_step`; `Saving_logs_each_change`; `Nudge_weekly_only_for_settings_admins_while_nobody_required`.
  Web `twoStepRule.test.ts`: `toGroups(['administrators','everyone'])` collapses to `['everyone']`; labels exist in both locales.
- [ ] **Step 2:** Run `FullyQualifiedName~TwoStepRuleTests` and `WT=$WT $H/cmx-web src/pages/settings/twoStepRule.test.ts`. Expected: FAIL.
- [ ] **Step 3:** Implement the server, the settings section (four ticks, the preview count before saving, §6.1 wording) and the nudge banner
  (dismiss calls `nudge-seen`; links to Settings › Security).
- [ ] **Step 4:** Run the Step 2 tests plus `FullyQualifiedName~PasswordRuleTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): organizations choose who must use two-step sign-in`.

### Task 6: Setting up two-step for yourself

**Files:**
- Create: `server/FourC.Cmms.Api/Features/TwoStepEndpoints.cs`
- Modify: `Features/EmailTemplates.cs` (five notices), `Features/EmailOutbox.cs`, `Program.cs` (map), server `ar.json`
- Test: `server/FourC.Cmms.Tests/TwoStepSetupTests.cs`

**Interfaces (Produces):**
- `GET /api/auth/me/two-step` → `{ enabled, required, authenticator: bool, recoveryCodesLeft: int, passkeys: [] }` (passkeys filled by Task 8).
- `POST /api/auth/me/two-step/authenticator/start` → `{ setupToken, secret, uri }` (secret Base32; `setupToken` = the secret protected by
  `ITimeLimitedDataProtector` purpose `"TwoStep.Setup"` + the user id, 10 minutes); `POST .../authenticator/confirm` `{ setupToken, code }` →
  `{ recoveryCodes: string[] | null }` (codes only when the person had none).
- `POST /api/auth/me/two-step/recovery-codes` `{ code }` → `{ recoveryCodes }`; `POST /api/auth/me/two-step/off` `{ password, code }`
  (refused while required: "Your organization requires two-step sign-in.").
- `static class TwoStepUser` (in `TwoStepEndpoints.cs`): `bool Verify(AppUser u, string? code, IDataProtectionProvider dp, DateTimeOffset now, out bool clockHint)`
  (updates `LastTotpStep`; `clockHint` when the code matches a step 2–10 away), `bool UseRecoveryCode(AppUser u, string? code, SecurityKeys keys)`,
  `void Clear(AppUser u)` (secret, codes, enabled-at, last step; passkeys are removed by Task 8's `ClearPasskeysAsync`). Used by Tasks 7, 8,
  12 and 13.
- `enum TwoStepNotice { TurnedOn, TurnedOff, ResetByAdmin, CodesReplaced, PasskeyAdded }`;
  `Task EmailOutbox.TwoStepNoticeAsync(CmmsDbContext db, Tenant tenant, AppUser user, TwoStepNotice kind, string? actorName, CancellationToken ct)`
  (system e-mail in the person's language; nothing for undeliverable addresses).
- Activity events: `TwoStepEnabled`, `TwoStepDisabled`, `RecoveryCodesReplaced`.

- [ ] **Step 1: Write the failing tests** in `TwoStepSetupTests`: `Setup_needs_a_working_code` (wrong code → 400, nothing saved);
  `Setup_gives_ten_codes_once` (10 codes matching `^[A-Z0-9]{4}-[A-Z0-9]{4}$`; a second confirm returns null codes);
  `Secret_is_stored_protected` (the DB value ≠ the Base32 secret); `Expired_setup_token_refused`; `Turning_off_refused_while_required`;
  `Turning_off_clears_everything`; `Notices_go_to_the_person` (`RowsAsync` shows `twostep.on`, then `twostep.codes`);
  `Person_without_email_sets_up_fine` (Review Focus 4: an account with an `.invalid` address sets up; no rows);
  `Read_only_organization_can_set_up` (Review Focus 5: tenant state ReadOnly → setup succeeds; `PUT /api/settings/security/two-step` is
  refused by the gate).
- [ ] **Step 2:** Run `FullyQualifiedName~TwoStepSetupTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~TwoStepSetupTests|FullyQualifiedName~ArabicCoverageTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): people set up two-step sign-in and recovery codes`.

### Task 7: The sign-in gate

**Files:**
- Create: `server/FourC.Cmms.Api/Features/SignInGate.cs`
- Modify: `Features/AuthEndpoints.cs` (login, renew-password, register and confirm-email call the gate; `CompleteSignInAsync` moves into
  the gate as `CompleteAsync`), `Program.cs` (the pending cookie scheme)
- Test: `server/FourC.Cmms.Tests/SignInGateTests.cs`, `server/FourC.Cmms.Tests/SignInPathGuardTests.cs`

**Interfaces:**
- Consumes: `TwoStepRules.RequiredAsync`, `TwoStepUser.Verify` / `UseRecoveryCode`, `Sessions.StartAsync`.
- Produces:
  - Cookie scheme `SignInGate.PendingScheme = "TwoStepPending"`, cookie `cmx.2step`, path `/api/auth/two-step`, 5 minutes, HttpOnly,
    SameSite Strict, secure like the app cookie. Claims: user id, password-check time (UTC ticks), security stamp, `remember`,
    `technician`, `endOthers`, `verified`, `setup`, `newPassword`.
  - `record SignInOptions(bool RememberMe, bool Technician, bool EndOtherSessions)`; `enum FirstStep { Password, Passkey, EmailLink }`.
  - `static Task<IResult> SignInGate.AfterFirstStepAsync(HttpContext http, AppUser user, SignInOptions opts, FirstStep how, CancellationToken ct)`:
    chooses `CompleteAsync`, `403 { code: "two-step", methods }` or `403 { code: "two-step-setup" }` and issues the ticket. `methods` ⊆
    `["authenticator", "recovery", "passkey"]` (no `passkey` in the Android app).
  - `static Task<IResult> SignInGate.CompleteAsync(HttpContext http, AppUser user, SignInOptions opts, CancellationToken ct)` (today's
    `CompleteSignInAsync`; Task 11's alerts and Task 12's limits hook in here).
  - `POST /api/auth/two-step` `{ code?, recoveryCode? }`; `POST /api/auth/two-step/finish` `{ endOtherSessions }` (only with a `verified`
    ticket); `POST /api/auth/two-step/setup/start` and `/setup/confirm` (same shapes as Task 6, on the ticket; confirm returns codes and
    marks the ticket verified).
  - `/auth/login` order stays: guard → user → standing → password → suspended → sign-up pending → (Task 10: networks) → renew-first
    (expired, below the rules, or `MustChangePassword` → code `password-reset-by-admin`) → `AfterFirstStepAsync`. `/auth/renew-password`
    saves the new password, clears `MustChangePassword`, then calls `AfterFirstStepAsync` (two-step still asked).
  - Activity: `RecoveryCodeUsed`, `TwoStepFailed` (one per wrong code; never the code).

- [ ] **Step 1: Write the failing tests** in `SignInGateTests`:
  - `No_two_step_signs_in_as_before` (200, `/auth/me` OK).
  - `Two_step_person_gets_a_ticket_not_a_session` (403 `two-step`; `/auth/me` 401; then the right code → 200 and `/auth/me` 200).
  - `Recovery_code_signs_in_once` (a second use is refused; activity has `RecoveryCodeUsed`).
  - `Required_person_must_set_up_first` (403 `two-step-setup`; setup confirm returns 10 codes; `finish` → 200).
  - `Ticket_expires_after_5_minutes` (a ticket issued 6 minutes ago → 401).
  - `Ticket_from_before_a_password_change_refused` (security stamp changed → refused).
  - `Wrong_codes_lock_the_person` (8 wrong codes → 429 "Too many failed attempts…").
  - `Clock_far_off_is_refused_with_a_hint` (Review Focus 1: a code for step −2 → 400 with `hint: "check-time"`).
  - `Same_code_twice` (Review Focus 2: the second post of the same code → 400; the first session still answers `/auth/me` 200).
  - `One_session_question_comes_after_the_code` (one session per person on, another device signed in: code → 409 `other-session`;
    `finish` `{ endOtherSessions: true }` → 200 without a code).
  - `Renewing_an_expired_password_still_asks_two_step`.
  - `Admin_reset_password_forces_renewal` (`MustChangePassword` → 403 `password-reset-by-admin`; renewal clears it).
  - `Phone_sign_in_same_rule` (user agent `4CCMMS-Android/0.30.0`, technician + remember: 403 `two-step` with no `passkey` method; after the
    code the session lasts 30 days as today).
  - `SignInPathGuardTests.Only_the_gate_starts_app_sessions`: scans `server/FourC.Cmms.Api/**/*.cs` for `SignInAsync(`,
    `SignInWithClaimsAsync(`, `PasskeySignInAsync(` and `Sessions.StartAsync(`; allowed only in `Features/SignInGate.cs`,
    `Infrastructure/Sessions.cs` (adopting old cookies) and the operator scheme's own sign-in under `Features/Console/`.
- [ ] **Step 2:** Run `FullyQualifiedName~SignInGateTests|FullyQualifiedName~SignInPathGuardTests`. Expected: FAIL.
- [ ] **Step 3:** Implement the gate and route every path through it.
- [ ] **Step 4:** Run `FullyQualifiedName~SignInGateTests|FullyQualifiedName~SignInPathGuardTests|FullyQualifiedName~SessionRuleTests|FullyQualifiedName~SessionRenewTests|FullyQualifiedName~PasswordRuleTests|FullyQualifiedName~SignUpConfirmationTests|FullyQualifiedName~SubscriptionGateTests|FullyQualifiedName~AbuseLimitTests|FullyQualifiedName~DeviceTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): one sign-in gate with the second step`.

### Task 8: Passkeys on the web

**Files:**
- Create: `server/FourC.Cmms.Api/Features/PasskeyEndpoints.cs`, `server/FourC.Cmms.Tests/SoftPasskey.cs` (test authenticator)
- Modify: `Program.cs` (`IdentityPasskeyOptions`), `Features/SignInGate.cs` (`FirstStep.Passkey`, the `newPassword` ticket),
  `Features/TwoStepEndpoints.cs` (list passkeys; `ClearPasskeysAsync`)
- Test: `server/FourC.Cmms.Tests/PasskeyTests.cs`

**Interfaces (Produces):**
- `IdentityPasskeyOptions`: `ServerDomain` = host of `App:PublicUrl` (the request host when unset), `UserVerificationRequirement = "required"`,
  `ResidentKeyRequirement = "preferred"`.
- `POST /api/auth/me/passkeys/options` → creation options JSON; `POST /api/auth/me/passkeys` `{ credentialJson, name }` (name 1–60
  characters) → `{ id, name, createdAt }`; `PUT /api/auth/me/passkeys/{id}` `{ name }`; `DELETE /api/auth/me/passkeys/{id}`. Store the name
  in Identity's passkey record if it has a name field; otherwise add a `PasskeyNames` table to the `ClientSecurity030` migration (record which
  as a ruling).
- `POST /api/auth/passkey/options` `{ email }` (anonymous, the sign-in rate limit) → request options JSON (for an unknown or inactive
  address, options for discoverable credentials, so nothing is revealed); `POST /api/auth/passkey` `{ credentialJson, rememberMe }` → standing,
  networks (Task 10), then: password expired or `MustChangePassword` → 403 `{ code: "new-password" }` with a `newPassword` ticket; otherwise
  `CompleteAsync`. `POST /api/auth/two-step/new-password` `{ password }` (organization rules apply) → then `CompleteAsync`.
- `static Task SignInGate.ClearPasskeysAsync(UserManager<AppUser> users, AppUser user)`; activity `PasskeyAdded`, `PasskeyRemoved`,
  `SignedInWithPasskey`; notice `PasskeyAdded`.
- A passkey counts as two-step for people who aren't required to use it (§6.2); a required person still needs the authenticator (Task 6
  refuses turning it off).

- [ ] **Step 1: Write the failing tests** in `PasskeyTests` (with `SoftPasskey`: an ECDSA P-256 key answering creation and request options
  with "none" attestation for origin `https://<ServerDomain>`): `Register_then_sign_in`; `Passkey_sign_in_skips_the_code_step`;
  `Wrong_origin_refused`; `Unknown_email_reveals_nothing` (options for an unknown address have the same shape as for a known person without
  passkeys); `Expired_password_asks_for_a_new_one_without_the_old` (403 `new-password`; then 200; `PasswordChangedAt` updated);
  `Suspended_organization_refused`; `Removing_a_passkey_stops_it`; `Turning_two_step_off_removes_passkeys`.
- [ ] **Step 2:** Run `FullyQualifiedName~PasskeyTests`. Expected: FAIL.
- [ ] **Step 3:** Implement with `SignInManager.MakePasskeyCreationOptionsAsync`, `PerformPasskeyAttestationAsync`,
  `UserManager.AddOrUpdatePasskeyAsync`, `MakePasskeyRequestOptionsAsync` and `PerformPasskeyAssertionAsync` (not `PasskeySignInAsync`: the
  gate signs in).
- [ ] **Step 4:** Run `FullyQualifiedName~PasskeyTests|FullyQualifiedName~SignInGateTests|FullyQualifiedName~SignInPathGuardTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): passkeys on the web`.

### Task 9: Sign-in and account pages (web and phone)

**Files:**
- Create: `web/src/pages/auth/twoStep.ts` (+ `twoStep.test.ts`), `web/src/pages/auth/webauthn.ts` (+ test),
  `web/src/pages/auth/TwoStepForm.tsx`, `web/src/pages/auth/TwoStepSetup.tsx`, `web/src/pages/auth/PasskeyButton.tsx`,
  `web/src/pages/account/AccountTwoStepPage.tsx`
- Modify: `web/src/pages/auth/signIn.ts` (+ test), `web/src/pages/AuthPages.tsx` (login page steps), `web/src/App.tsx` (route
  `/account/two-step`), `web/src/components/AppLayout.tsx` (menu item next to Devices), `web/src/tech/TechApp.tsx` (link in settings),
  locales

**Interfaces:**
- Consumes: the Task 6, 7 and 8 endpoints.
- Produces: `SignInStep` adds `'two-step' | 'two-step-setup' | 'new-password'` and keeps the old values; `methodsOf(body)` →
  `('authenticator' | 'recovery' | 'passkey')[]`; `normaliseCode(input: string): string` (digits only, at most 6);
  `looksLikeRecoveryCode(input: string): boolean`; `passkeysOffered(userAgent: string, host: string, publicHost: string | null, hasWebAuthn: boolean): boolean`
  (false in the Android app or on another host); `codesFile(codes: string[], orgName: string): string` (the .txt download: one code per
  line, dated); `webauthn.ts`: `toCreateOptions(json)`, `toRequestOptions(json)`, `credentialToJson(cred)` (base64url both ways; use
  `PublicKeyCredential.parse*OptionsFromJSON` when the browser has it).

- [ ] **Step 1: Write the failing tests:** `signIn.test.ts` maps 403 `two-step`, `two-step-setup`, `new-password` and
  `password-reset-by-admin` (→ `'renew'`); `twoStep.test.ts`: `normaliseCode(' 123 456 ') === '123456'`, `looksLikeRecoveryCode('abcd-2345')`,
  `passkeysOffered` false for `4CCMMS-Android/0.30.0` and for the CloudFront host, `codesFile` has 10 code lines; `webauthn.test.ts`
  round-trips base64url.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web src/pages/auth`. Expected: FAIL.
- [ ] **Step 3:** Implement the pages. The login page continues on the same card: a code box with a "Use a recovery code" switch; setup with
  the QR code (`qrcode`), the secret as text and, on phones, an "Open in authenticator app" link to the `otpauth://` address; codes shown
  once with Copy and Download; "Sign in with a passkey" after the e-mail, on the web only. The account page lists methods and passkeys (add,
  rename, remove), makes new codes, and turns two-step off (hidden while required). Messages come from the server's `title`. The
  other-session question reuses today's dialog and calls `/auth/two-step/finish`.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web` (whole web suite) and the committed head's build (`BRANCH=feature/security-0.30.0 $H/cmx-web-build`). Expected: PASS, build OK.
- [ ] **Step 5:** Commit `feat(0.30.0): two-step sign-in and account pages`.

### Task 10: Allowed networks

**Files:**
- Create: `server/FourC.Cmms.Api/Features/OrgNetworks.cs`, `web/src/pages/settings/NetworksRule.tsx`, `web/src/pages/settings/networks.ts`
  (+ test)
- Modify: `Features/SecurityEndpoints.cs`, `Features/SignInGate.cs` and `Features/PasskeyEndpoints.cs` (check after the first step),
  `Infrastructure/ApiKeyAuth.cs` (API keys when ticked), `Program.cs` (`app.UseOrgNetworks()` after `UseApiKeyRules`),
  `web/src/api/client.ts` and `web/src/tech/api.ts` (the header), `web/src/pages/settings/SecuritySettings.tsx`, locales
- Test: `server/FourC.Cmms.Tests/OrgNetworkTests.cs`

**Interfaces (Produces):**
- `static Task<IReadOnlyList<IPNetwork>> OrgNetworks.ForTenantAsync(CmmsDbContext db, IMemoryCache cache, Guid tenantId, CancellationToken ct)`
  (cached 60 s, cleared on save); `static Task<bool> OrgNetworks.RefusedAsync(HttpContext http, CmmsDbContext db, AppUser user, CancellationToken ct)`
  (true when the list isn't empty, the person is an office user and their address isn't in it; an unknown address counts as outside).
- At sign-in: 403 `{ code: "network" }`, title "Sign-in to this organization isn't allowed from your network. Ask your administrator.";
  on later requests: 403 with header `X-Network-Refused: 1`; the session isn't ended. Activity `SignInRefusedNetwork` (no address).
- `GET /api/settings/security/networks` → `{ ranges: string[], coverApiKeys: bool, yourAddress: string | null }`; `PUT`
  `{ ranges, coverApiKeys }`. Validation: each part by the `NetworkAllowList.Parse` rules (the bad part named); private, loopback,
  link-local and unique-local ranges refused ("Use public address ranges only."); the saver's own address must be inside a non-empty list;
  an unknown saver address can't save a non-empty list (Review Focus 3).

- [ ] **Step 1: Write the failing tests** in `OrgNetworkTests` (requests carry the viewer header named by `Abuse:ViewerAddressHeader`):
  `Empty_list_changes_nothing`; `Office_user_outside_refused_after_password` (a wrong password from outside still answers "Invalid email or
  password."); `Technician_outside_allowed` (roles within Technician + Viewer); `Office_user_on_phone_outside_refused` (Android user agent:
  D8); `Signed_in_request_from_outside_refused_not_ended` (403 + header; back inside → 200); `Role_change_applies_on_next_request`;
  `Api_keys_only_when_ticked`; `Saving_without_own_address_refused`; `Saving_private_range_refused`; `Unknown_address_cannot_save_a_list`;
  `Passkey_sign_in_obeys_networks`. Web `networks.test.ts`: `parseRanges` splits on commas and new lines and trims; `isPrivate('10.0.0.0/8')`.
- [ ] **Step 2:** Run `FullyQualifiedName~OrgNetworkTests` and `WT=$WT $H/cmx-web src/pages/settings/networks.test.ts`. Expected: FAIL.
- [ ] **Step 3:** Implement the server, the middleware and the settings section (shows "Your address now: …", the D8 explanation and the API
  keys tick). The web turns `X-Network-Refused` into a full-page message with a sign-out button.
- [ ] **Step 4:** Run the Step 2 tests plus `FullyQualifiedName~ApiKeyRuleTests|FullyQualifiedName~VisitorAddressTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): allowed networks for office users`.

### Task 11: Sign-in alerts

**Files:**
- Create: `server/FourC.Cmms.Api/Features/SignInAlerts.cs`, `server/FourC.Cmms.Api/Infrastructure/VisitorCountry.cs`,
  `web/src/pages/settings/AlertsRule.tsx`
- Modify: `Features/SignInGate.cs` (`CompleteAsync` records), `Infrastructure/Sessions.cs` (`StartAsync` takes the country),
  `Features/DeviceEndpoints.cs` (country in the list), `Features/AnonymiseEndpoints.cs` (delete known devices), `Features/Housekeeping.cs`
  and `PlatformJobs.cs` (daily prune), `Features/EmailTemplates.cs`, `Features/SecurityEndpoints.cs`, `infra/aws/cmms.yml` (origin request
  policy header `CloudFront-Viewer-Country`; env `Abuse__ViewerCountryHeader: CloudFront-Viewer-Country`),
  `web/src/components/DevicesModal.tsx`, `SecuritySettings.tsx`, locales
- Test: `server/FourC.Cmms.Tests/SignInAlertTests.cs`

**Interfaces (Produces):**
- `static string? VisitorCountry.Of(HttpContext http, IConfiguration config)` (two capital letters, or null).
- `Sessions.StartAsync(CmmsDbContext db, Guid userId, Guid tenantId, string? userAgent, TimeSpan lifetime, string? country, CancellationToken ct)`
  (today's parameters plus `country`, stored on the session).
- `const string SignInAlerts.DeviceCookie = "cmx.device"` (32 random bytes, Base64Url; HttpOnly, Secure, SameSite Lax, 400 days);
  `static Task SignInAlerts.RecordAsync(HttpContext http, CmmsDbContext db, EmailOutbox mail, AppUser user, UserSession session, CancellationToken ct)`:
  always records the device (its hash) and the country; e-mails only when the organization has `SignInAlerts` on, the person already had a
  known device, and the device is new or the country isn't among the countries of the person's sessions in the last 90 days.
- `PUT /api/settings/security/alerts` `{ on: bool }`. E-mail event `signin.alert` (system, the person's language) with the time (organization
  time zone), device name, country name (`RegionInfo` in the reader's culture; if the runtime has no Arabic names, fall back to the English
  name and record a ruling) and a link to the devices dialog. Activity `NewDeviceSignIn`.
- `static Task<int> Housekeeping.TrimKnownDevicesAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)` (unused for 180 days).

- [ ] **Step 1: Write the failing tests** in `SignInAlertTests`: `First_device_is_silent`; `Known_device_same_country_silent`;
  `New_device_alerts_when_on`; `New_country_alerts_on_known_device`; `Alerts_off_records_but_sends_nothing`;
  `Turning_on_does_not_alert_for_known_devices`; `No_address_stored` (no session or device column holds the viewer address);
  `Arabic_alert_names_the_country_in_arabic` ("EG"); `Person_without_email_alerts_nothing` (Review Focus 4);
  `Prune_removes_devices_unused_180_days`; `Anonymise_removes_devices`; `Devices_list_shows_country`.
- [ ] **Step 2:** Run `FullyQualifiedName~SignInAlertTests`. Expected: FAIL.
- [ ] **Step 3:** Implement; add the header and env to `cmms.yml`; run `$H/cmx-lint`.
- [ ] **Step 4:** Run `FullyQualifiedName~SignInAlertTests|FullyQualifiedName~DeviceTests|FullyQualifiedName~AnonymiseTests|FullyQualifiedName~HousekeepingTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): sign-in alerts for a new device or country`.

### Task 12: Session limits, sign out everywhere, forcing someone out

**Files:**
- Create: `web/src/pages/settings/SessionsRule.tsx`, `web/src/components/ForceOutModal.tsx`, `web/src/pages/settings/sessions.ts` (+ test)
- Modify: `Infrastructure/Sessions.cs`, `Features/SignInGate.cs`, `Features/DeviceEndpoints.cs`, `Features/SecurityEndpoints.cs`,
  `Program.cs` (the cookie's expiry follows the session), `web/src/components/DevicesModal.tsx`, `web/src/pages/settings/SettingsPage.tsx`
  (user row action), `web/src/api/client.ts`, `web/src/pages/AuthPages.tsx` (message), locales
- Test: `server/FourC.Cmms.Tests/SessionLimitTests.cs`

**Interfaces (Produces):**
- `PUT /api/settings/security/sessions` `{ idleMinutes: int | null, maxSessionHours: int | null }` (only the listed values; null = today).
- `Sessions.StartAsync(CmmsDbContext db, Guid userId, Guid tenantId, string? userAgent, TimeSpan lifetime, string? country, SessionLimits limits, CancellationToken ct)`
  (Task 11's signature plus `limits`) with `record SessionLimits(TimeSpan? Idle, TimeSpan? Max)`; sets `AppSession = IsAndroidApp(userAgent)` and, for other sessions,
  `NotAfter = now + Max`. Browser sessions (the technician view included) use `Idle` as their sliding lifetime when it is set.
- `Sessions.ValidateAsync` refuses non-app sessions past `NotAfter` or idle longer than `Idle`, with header `X-Session-Ended: idle|max`;
  the last use is written at most every `min(10 min, Idle / 10)`.
- `POST /api/auth/me/devices/sign-out-everywhere` (every session including this one; sets `SignedOutBefore`).
- `POST /api/users/{userId}/sign-out-everywhere` `{ resetTwoStep: bool, mustChangePassword: bool }` (`users.manage` and `UserAccessRules`;
  `resetTwoStep` on yourself is refused: "Ask another administrator to reset your two-step sign-in."). Activity `SignedOutEverywhere` and
  `TwoStepReset`; notice `ResetByAdmin`.

- [ ] **Step 1: Write the failing tests** in `SessionLimitTests`: `Defaults_are_todays`; `Idle_limit_ends_browser_session` (`LastSeenAt`
  moved back past the limit → 401 + `X-Session-Ended: idle`); `Max_length_ends_browser_session`; `Technician_view_in_browser_is_limited`;
  `Android_app_keeps_30_days`; `Only_listed_values_accepted`; `Sign_out_everywhere_ends_this_one_too`;
  `Admin_force_out_with_reset_and_new_password` (sessions revoked; two-step cleared; the next password sign-in → 403
  `password-reset-by-admin`; a notice row); `Admin_cannot_reset_own_two_step`; `Limited_admin_cannot_force_out_people_outside_access`.
  Web `sessions.test.ts`: the option lists match the spec's values; `endedMessage('idle', 30)`'s key exists in both locales.
- [ ] **Step 2:** Run `FullyQualifiedName~SessionLimitTests` and the web test. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~SessionLimitTests|FullyQualifiedName~SessionRuleTests|FullyQualifiedName~SessionRenewTests|FullyQualifiedName~DeviceTests|FullyQualifiedName~SignInGateTests`
  and `WT=$WT $H/cmx-web`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): session limits and signing people out`.

### Task 13: Recovery through the console

**Files:**
- Modify: `Features/Console/ConsoleClientEndpoints.cs`, `web/src/operator/ClientPage.tsx`, `docs/CLIENT_CONSOLE.md`
- Test: `server/FourC.Cmms.Tests/ConsoleClientTests.cs` (add)

**Interfaces (Produces):**
- `POST /api/operator/clients/{clientId}/admins/{userId}/reset-two-step` (Owner only; the person must be one of the client's administrators
  by the Administrators group rule) → clears two-step and passkeys, revokes sessions; operator log `ResetClientAdminTwoStep`; client activity
  `TwoStepReset` with source `CWorks support`; notice `ResetByAdmin` with the actor "CWorks support".
- `POST /api/operator/clients/{clientId}/clear-networks` (Owner) → empties `AllowedNetworks`; operator log and client activity
  `SettingsChanged` (`security.allowedNetworks`).

- [ ] **Step 1: Write the failing tests:** `Owner_resets_a_client_admins_two_step`; `Support_cannot_reset_or_clear` (403);
  `Reset_refused_for_non_admin_person` (404); `Owner_clears_networks`; both actions appear in the operator log and the client's activity.
- [ ] **Step 2:** Run `FullyQualifiedName~ConsoleClientTests`. Expected: FAIL.
- [ ] **Step 3:** Implement; the client page shows both buttons (Owner only) with confirmation dialogs; document both in `CLIENT_CONSOLE.md`
  ("A client's administrator lost their phone", "A client locked itself out").
- [ ] **Step 4:** Run `FullyQualifiedName~ConsoleClientTests|FullyQualifiedName~OperatorAuthTests` and `WT=$WT $H/cmx-web src/operator`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): CWorks can recover a locked-out client`.

---

## Part 2: governance

### Task 14: The security page

**Files:**
- Create: `server/FourC.Cmms.Api/Features/SecurityOverview.cs`, `web/src/pages/settings/SecurityOverview.tsx`,
  `web/src/pages/settings/securityOverview.ts` (+ test)
- Modify: `Features/SecurityEndpoints.cs`, `web/src/pages/settings/SecuritySettings.tsx` (tabs Overview · Rules · Access reviews; the rule
  sections from Tasks 5, 10, 11 and 12 under Rules), locales
- Test: `server/FourC.Cmms.Tests/SecurityOverviewTests.cs`

**Interfaces (Produces):**
- `GET /api/settings/security/overview` (`settings.manage` and access to every site; limited administrators get 403 "Only administrators
  who see every site can open this page.") → `{ twoStep: { people, using, missingByGroup: { group: string, people: PersonRef[] }[] },
  administrators: { id, name, twoStep, lastSignInAt }[], apiKeys: { id, name, prefix, serviceAccount, createdAt, lastUsedAt, expiresAt, old: bool }[],
  inactive: { id, name, lastSignInAt, invitedAt, kind: "no-sign-in" | "invitation" }[], signedInWithoutTwoStep: PersonRef[],
  accessReview: { lastSignedOffAt, dueOn, overdue } }` with `PersonRef = { id, name }`.
- `POST /api/settings/security/sign-out-uncovered` → revokes the sessions of the people in `signedInWithoutTwoStep`; one activity entry each.
- **Deactivate** in the inactive list uses the existing user update endpoint.

- [ ] **Step 1: Write the failing tests:** `Overview_counts_two_step_coverage`; `Old_api_keys_flagged_after_90_days`;
  `Inactive_after_90_days_or_unused_invitation_after_30`; `Signed_in_without_required_two_step_listed_and_signed_out`;
  `Limited_admin_refused`. Web `securityOverview.test.ts`: `dueText` for overdue, due and never reviewed.
- [ ] **Step 2:** Run `FullyQualifiedName~SecurityOverviewTests` and the web test. Expected: FAIL.
- [ ] **Step 3:** Implement; the overview links to the trust page (`/trust`, Task 19).
- [ ] **Step 4:** Run the Step 2 tests and `WT=$WT $H/cmx-web`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): security page`.

### Task 15: Access reviews (server)

**Files:**
- Create: `server/FourC.Cmms.Api/Features/AccessReviews.cs`, `server/FourC.Cmms.Api/Features/TrustEndpoints.cs` (the verify part),
  `server/FourC.Cmms.Api/Infrastructure/VerificationCodes.cs`
- Modify: `Features/PlatformJobs.cs` (daily reminders), `Features/EmailTemplates.cs`, `Program.cs` (map), `Infrastructure/AbuseLimits.cs`
  (a `Verify` policy if no existing one fits)
- Test: `server/FourC.Cmms.Tests/AccessReviewTests.cs`

**Interfaces (Produces):**
- `static string VerificationCodes.New()` → `XXXX-XXXX-XXXX-XXXX` from the recovery-code alphabet.
- Under `/api/settings/security/access-reviews` (`users.manage` and access to every site): `GET /` (list); `POST /` (start; an open review
  is returned instead of a second); `GET /{id}`; `PUT /{id}/rows/{personId}` `{ decision: "keep" | "changed" | "deactivate", note }`
  (`deactivate` deactivates at once; refused for yourself); `POST /{id}/sign-off` (every row decided, else 400 saying how many are left);
  `GET /{id}/json`.
- Row: `{ personId, kind: "person" | "service-account", name, email, type: "office" | "technician" | "requester", roles: string[],
  sites: string[], branches: string[], twoStep: string[], lastSignInAt, createdAt, keys: { prefix, createdAt, lastUsedAt, expiresAt, readOnly }[],
  decision, note }`.
- Sign-off: `Snapshot` = the rows plus `{ organization, reviewer, startedAt, signedOffAt, cmxVersion }`, serialised with
  `JsonSerializerDefaults.Web`, no indentation, rows ordered by name then id; `Fingerprint` = lower-case hex SHA-256 of the snapshot's UTF-8
  bytes; `VerificationCode = VerificationCodes.New()`. The JSON download is `{ snapshot, fingerprint, verificationCode }`.
- `GET /api/trust/verify?code=` (anonymous, rate-limited per address) → `{ kind: "access-review", organization, signedOffBy, signedOffAt,
  people, fingerprint }` or (Task 18) `{ kind: "deletion", … }`; 404 for anything else.
- `static Task AccessReviews.RemindAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)`: for organizations with a signed-off
  review whose due date (last sign-off + 3 months, in the organization's date) is today or past and `AccessReviewReminderSentFor` isn't that
  due date → system e-mail `access.review.due` to active people with `settings.manage`, then set the marker.

- [ ] **Step 1: Write the failing tests:** `Review_lists_people_and_service_accounts`; `Deactivate_applies_at_once`;
  `Cannot_deactivate_yourself`; `Sign_off_needs_every_row`; `Signed_off_snapshot_fingerprint_matches_download`;
  `Verify_page_confirms_and_hides_nothing_else` (only the listed fields); `Unknown_code_404`; `Verify_is_rate_limited`;
  `No_reminder_before_first_review`; `Reminder_once_when_due` (organization time zone `Africa/Cairo` against UTC near midnight);
  `Limited_admin_refused`; `Second_start_returns_the_open_review`.
- [ ] **Step 2:** Run `FullyQualifiedName~AccessReviewTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~AccessReviewTests|FullyQualifiedName~PlatformJobTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): quarterly access reviews and the verify endpoint`.

### Task 16: Access reviews (web)

**Files:**
- Create: `web/src/pages/settings/AccessReviewsTab.tsx`, `web/src/pages/settings/AccessReviewPage.tsx`,
  `web/src/print/AccessReviewPrintPage.tsx`, `web/src/pages/settings/accessReview.ts` (+ test)
- Modify: `web/src/App.tsx` (route `settings/security/access-reviews/:id` inside the layout and `settings/security/access-reviews/:id/print`
  outside it, like the other print pages), `SecuritySettings.tsx`, locales

**Interfaces:**
- Consumes: the Task 15 endpoints.
- Produces: `progress(rows): { decided: number; total: number }`; `canSignOff(rows): boolean`;
  `printFooter(code: string, fingerprint: string, origin: string): string` (contains `/trust/verify?code=`).

- [ ] **Step 1: Write the failing tests** in `accessReview.test.ts` for the three helpers (and that their labels exist in both languages).
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web src/pages/settings/accessReview.test.ts`. Expected: FAIL.
- [ ] **Step 3:** Implement. The tab lists reviews (start, continue, open). The review page shows the rows with Keep, Changed (opens the
  person) or Deactivate and a note, the progress, and Sign off. A signed-off review offers Download JSON and Print (Save as PDF). The print
  page shows the organization, reviewer, dates, rows, fingerprint and the verify link, in the reader's language and direction.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web` and the committed head's build (`BRANCH=feature/security-0.30.0 $H/cmx-web-build`). Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): access review screens and print page`.

### Task 17: Monthly export and expiring Ireland copies

**Files:**
- Create: `server/FourC.Cmms.Api/Features/MonthlyExports.cs`
- Modify: `Features/OrganizationExports.cs` (tag on upload; the ready e-mail for monthly copies), `Features/OrganizationExportEndpoints.cs`
  (setting), `Features/PlatformJobs.cs` (hourly tick), `server/FourC.Cmms.Core/Files/Attachment.cs` (`IFileStorage` overload),
  `Infrastructure/Infrastructure.cs` (S3 storage sends the tag), `Features/EmailTemplates.cs`, `web/src/pages/settings/DataExportSettings.tsx`,
  `infra/aws/cmms.yml` (task role `s3:PutObjectTagging`; the replication role can replicate tags), `infra/aws/dr.yml` (lifecycle rule), locales
- Test: `server/FourC.Cmms.Tests/MonthlyExportTests.cs`

**Interfaces (Produces):**
- `IFileStorage`: default interface method `Task SaveAsync(string key, Stream content, IReadOnlyDictionary<string, string> tags, CancellationToken ct = default)`
  that calls the existing `SaveAsync` (local and Azure ignore tags); S3 sends them. Export zips use the tag `cmx-kind=export`.
- `PUT /api/settings/data/monthly-export` `{ on: bool }` (the same permission and access rule as starting an export).
- `static Task MonthlyExports.RunAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)`: for organizations with
  `MonthlyExport` on, in state Active, Ending soon or Read-only, not in the 0.29.7 setup stage (`Tenant.SetupSince` null), whose local
  date is in a month after `LastMonthlyExportFor` → request an
  export with `requestedBy: "Monthly"`; a cooldown refusal leaves it for the next tick; success sets `LastMonthlyExportFor` to the month's
  first day.
- When a `"Monthly"` export becomes Ready → system e-mail `export.monthly.ready` to active people with `settings.manage` and access to every
  site, linking to Settings › Data.
- `dr.yml` rule `expire-export-copies-after-30-days`: `TagFilters: [{ Key: cmx-kind, Value: export }]`, `ExpirationInDays: 30`,
  `NoncurrentVersionExpiration: { NoncurrentDays: 1 }`.

- [ ] **Step 1: Write the failing tests:** `Off_by_default_nothing_runs`; `Runs_once_on_the_first_in_local_time` (`Africa/Cairo`:
  31 Jan 22:30 UTC is 1 Feb local → runs; a second tick that day doesn't); `Waits_a_day_after_a_recent_copy`;
  `Suspended_organization_skipped`; `Setup_stage_organization_skipped`; `Ready_email_to_full_access_admins_only`; `Export_zip_saved_with_the_tag` (a recording `IFileStorage`
  sees `cmx-kind=export`).
- [ ] **Step 2:** Run `FullyQualifiedName~MonthlyExportTests`. Expected: FAIL.
- [ ] **Step 3:** Implement; make the infra changes; run `$H/cmx-lint`. Record a ruling: "the owner runs `deploy/aws/setup.sh` once after
  0.30.0 is live, to apply `dr.yml`".
- [ ] **Step 4:** Run `FullyQualifiedName~MonthlyExportTests|FullyQualifiedName~OrganizationExportTests|FullyQualifiedName~StorageTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): monthly export; Ireland export copies expire`.

### Task 18: Deletion certificate

**Files:**
- Create: `web/src/operator/DeletionCertificatePage.tsx`, `web/src/operator/certificate.ts` (+ test)
- Modify: `Features/Console/ConsoleClientEndpoints.cs` (code at deletion; certificate endpoints), `Features/TrustEndpoints.cs` (deletion
  verification), `Features/EmailTemplates.cs`, `web/src/operator/DeletionsPage.tsx`, `web/src/operator/OperatorApp.tsx` (route)
- Test: `server/FourC.Cmms.Tests/ClientDeletionTests.cs` (add)

**Interfaces (Produces):**
- 0.29.7 made deletion run in the background: a `ClientDeletion` row exists from the moment a delete starts, and `CompletedAt` is set when it
  finishes (`DeletedAt` = when it was requested; `DatabaseCopiesGoneBy` / `LondonFileVersionsGoneBy` count from completion). The certificate's
  deletion date is `CompletedAt`; while it is null there is no certificate (404 "The deletion hasn't finished yet.").
- New deletions get `CertificateCode = VerificationCodes.New()` when they complete; older records get one the first time their certificate is
  opened.
- `GET /api/operator/deletions/{id}/certificate` → `{ code, final: bool, clientName, clientId, createdAt, deletedAt, deletedBy: "CWorks",
  counts, exportUsed: bool, skippedExportReason, londonFilesErasedAt, londonVersionsGoneBy, irelandPurgedAt, databaseCopiesGoneBy }`
  (`final` = the Ireland purge has been marked).
- `POST /api/operator/deletions/{id}/certificate/email` `{ to }` (Owner) → platform e-mail `deletion.certificate` (English); the address is
  neither stored nor logged; operator log `EmailedDeletionCertificate` without the address.
- Verify answer: `{ kind: "deletion", clientName, deletedAt, final, irelandPurgedAt, databaseCopiesGoneBy }`.

- [ ] **Step 1: Write the failing tests:** `New_deletion_has_a_certificate_code`; `Unfinished_deletion_has_no_certificate`;
  `Certificate_uses_the_completion_date`; `Old_record_gets_a_code_on_open`;
  `Certificate_provisional_until_purge_marked`; `Email_needs_owner_and_keeps_no_address`; `Verify_shows_deletion_summary`. Web
  `certificate.test.ts`: `statusLine(cert)` for provisional and final.
- [ ] **Step 2:** Run `FullyQualifiedName~ClientDeletionTests` and the web test. Expected: FAIL.
- [ ] **Step 3:** Implement; the print page follows the console's look and carries the verify link.
- [ ] **Step 4:** Run the Step 2 tests and `WT=$WT $H/cmx-web src/operator`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): deletion certificate`.

### Task 19: Public trust page and security.txt

**Files:**
- Create: `web/src/pages/trust/TrustPage.tsx`, `web/src/pages/trust/VerifyPage.tsx`, `web/src/pages/trust/trust.ts` (+ test)
- Modify: `web/src/App.tsx` (public routes `/trust` and `/trust/verify` before the sign-in check, like `/feedback/`),
  `web/src/pages/AuthPages.tsx` (footer link), `Features/TrustEndpoints.cs` (`/api/trust/info`, `/.well-known/security.txt`),
  `infra/aws/cmms.yml` (parameters `SecurityContact` → env `Trust__SecurityContact` and `TrustPagePublished` → env `Trust__Published`),
  `.github/workflows/deploy-aws.yml` (`CMMS_SECURITY_CONTACT` and `CMMS_TRUST_PAGE_PUBLISHED` passed through; the summary says only set or
  not set), locales
- Test: `server/FourC.Cmms.Tests/TrustTests.cs`, `web/src/pages/trust/trust.test.ts`

**Interfaces (Produces):**
- `GET /api/trust/info` (anonymous) → `{ published: bool, securityContact: string | null }`. `published` comes from `Trust:Published`
  (env `Trust__Published` from the GitHub variable `CMMS_TRUST_PAGE_PUBLISHED`, default false, D9). While false, `/trust` shows only "This
  page is coming soon" (both languages) and the sign-in footer and security-page links are hidden; `/trust/verify` works either way. With no
  contact (D10), the page says to contact CWorks.
- `GET /.well-known/security.txt` → `text/plain` with `Contact: mailto:<contact>`, `Expires: <now + 365 days, ISO 8601 UTC>`,
  `Preferred-Languages: en, ar`, `Canonical: <App:PublicUrl>/.well-known/security.txt`, `Policy: <App:PublicUrl>/trust`; 404 when no contact
  is set.
- Trust page sections (§7.5), text under `trust.*` keys in both locales. The facts must match `docs/SECURITY_AND_BACKUPS.md` (regions,
  encryption, backup layers and how long each is kept, recovery targets); check each against it while writing.

- [ ] **Step 1: Write the failing tests:** `Security_txt_lists_contact_and_expiry`; `Security_txt_404_without_contact`;
  `Trust_info_is_anonymous`; `Trust_page_unpublished_by_default` (`published == false`). Web: `trustView(info)` returns `'coming-soon'`
  when unpublished and `'page'` when published; the footer link is hidden when unpublished. Web `trust.test.ts`: every `trust.*` key exists in both locales; `sections()` returns the eight §7.5 sections in
  order.
- [ ] **Step 2:** Run `FullyQualifiedName~TrustTests` and the web test. Expected: FAIL.
- [ ] **Step 3:** Draft the English and Arabic text from the stack's facts; implement the pages (verify page: a code box, then a result card)
  and the endpoints. Record a ruling: "the trust page text awaits the owner's approval; the owner supplies `CMMS_SECURITY_CONTACT`".
- [ ] **Step 4:** Run the Step 2 tests, `WT=$WT $H/cmx-web`, the committed head's build (`BRANCH=feature/security-0.30.0 $H/cmx-web-build`) and `$H/cmx-lint`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(0.30.0): public trust page, verify page and security.txt`.

### Task 20: Left-overs from 0.9.1 and 0.25.0

**Files:** as each item needs (the Settings users list, `AnonymiseEndpoints.cs`, `AuthEndpoints.cs` renew-password, site-settings logging,
`DevicesModal.tsx`, the import's access code, the two comments).
- Test: `server/FourC.Cmms.Tests/SecurityLeftoverTests.cs`; web tests beside the touched files.

- [ ] **Step 1: Write one failing (or proving) test per item:**
  - 0.9.1-2 `Devices_dialog_shows_the_refusal` (web: the modal's error state shows the server's title instead of "No signed-in devices").
  - 0.9.1-3 `Limited_admin_edits_user_whose_deleted_places_were_inside_access`.
  - 0.9.1-5 `Outside_places_labelled_hidden_not_deleted` (expected to pass already; kept as proof).
  - 0.9.1-6 `Import_reveals_no_hidden_asset_numbers` (a limited person's import messages and answers never contain a hidden asset's number;
    if it passes, record the ruling "by design: numbers are loaded for numbering only").
  - 0.9.1-7 `Team_covering_every_site_stays_so_after_limited_edit`.
  - 0.25.0-2 `Renew_password_refused_when_not_expired` (403 "Your password hasn't expired. Use Change password instead.").
  - 0.25.0-3 `Deleted_employee_can_be_anonymised`.
  - 0.25.0-4 `Site_settings_logged_per_setting` (one `site.<key>` change per changed setting); the web shows "Last changed by" on each
    settings page that has a log.
- [ ] **Step 2:** Run `FullyQualifiedName~SecurityLeftoverTests` and the web tests. Expected: the open items FAIL.
- [ ] **Step 3:** Fix each; fix the two out-of-order comments (0.25.0-6); leave the applied migration unchanged.
- [ ] **Step 4:** Run the Step 2 tests plus `FullyQualifiedName~SiteAccessTests|FullyQualifiedName~AnonymiseTests|FullyQualifiedName~SiteSettingsTests|FullyQualifiedName~TeamTests|FullyQualifiedName~ImportAccessTests`.
  Expected: PASS.
- [ ] **Step 5:** Commit `fix(0.30.0): 0.9.1 and 0.25.0 left-overs`.

### Task 21: Documentation and CHANGELOG

**Files:**
- Create: `docs/CLIENT_SECURITY.md`
- Modify: `docs/SECURITY_AND_BACKUPS.md` (the master key secret and its Ireland replica in the rebuild steps and the quarterly rehearsal; the
  key ring; the SES and cap alarms), `docs/CLIENT_CONSOLE.md` (renewing operator recovery codes; Task 13's sections), `docs/DEPLOY_AWS.md`
  (`CMMS_SECURITY_CONTACT`; the one-time `setup.sh`; `bootstrap` if R2 applies), `CHANGELOG.md` (0.30.0)

- [ ] **Step 1:** Write `CLIENT_SECURITY.md` for client administrators and CWorks: each setting, who it covers, its default, the recovery
  table (§6.9), what is stored (a country, never addresses), the access review and how to verify one, monthly copies, the certificate, the
  trust page.
- [ ] **Step 2:** Update the other documents and the CHANGELOG (features, carry-overs, the owner's one-time steps).
- [ ] **Step 3:** Check every setting name, path and value in the docs against the code (`grep` each).
- [ ] **Step 4:** Commit `docs(0.30.0): client security guide, runbooks and changelog`.

### Task 22: Full gate and visual check

**Files:** none in the repo (screenshots go to Drive `01 CMMS/1000 CMX/CMX 0.30.0 security screenshots/`).

- [ ] **Step 1:** `WT=$WT BRANCH=feature/security-0.30.0 bash $H/gate.sh`; read `$H/gate.log`. Expected: every exit 0 and every OK line; server
  and web counts above Task 0's.
- [ ] **Step 2:** Build and start the local Docker stack on this branch (`$H/cmx-web-build`), open it in the in-app browser and check, in
  English, Arabic and at 375 px: setting up two-step; signing in with a code and with a recovery code; required setup at sign-in; the Android
  user-agent flow (code only); the networks refusal page; the idle limit message; forcing someone out; the security overview; an access
  review through its print page and the verify page; the monthly export switch; the deletion certificate in the console; the trust page.
  Check passkeys with the browser's virtual authenticator if the in-app browser has one; otherwise record that the owner checks them after
  release.
- [ ] **Step 3:** Record visual fixes as rulings; fix them with tests where logic changed; re-run the affected tests; commit
  `fix(0.30.0): visual check fixes`.

### Task 23: Rebase onto 0.29.7

The owner's go-ahead (30 Nov): start right after 0.29.7, complete every task automatically, then push and deploy. The build starts once 0.29.7
is merged into local main, so the rebase normally runs **before Task 0** (only docs are on the branch then) and again here only if main moved
during the build.

- [ ] **Step 1:** `git rebase main` in `$WT` whenever local main has commits this branch lacks.
- [ ] **Step 2:** On a model-snapshot conflict: drop this branch's migration and its snapshot changes, take main's snapshot, re-run
  `WT=$WT $H/cmx-ef ClientSecurity030`, re-add Task 4's `UPDATE` statement, and check the migration only adds.
- [ ] **Step 3:** Measure 0.25.0-1 (activity-log rows written per 1,000 imported records) with 0.29.7's import on a restored 4CSQL database
  in the local stack; record the numbers as a ruling.
- [ ] **Step 4:** Run the full gate again; expected as in Task 22 Step 1.
- [ ] **Step 5:** Commit any conflict fixes as `chore(0.30.0): rebase onto 0.29.7`.

### Task 24: Release and deploy (owner's go-ahead of 30 Nov, for 0.30.0 only)

- [ ] **Step 1:** Wait until 0.29.7 is live (tag `v0.29.7` exists locally and `https://cmx.cworks.com.eg` reports release 0.29.7). Never
  release 0.29.7 from this session.
- [ ] **Step 2:** Merge `feature/security-0.30.0` into local main with `--no-ff`; check the merged tree equals the gated branch head; run
  `RELEASE_DRIVE_DIR="<Drive 01 CMMS/1000 CMX/00 Development>" scripts/release.sh 0.30.0`; expected: the release commit, the APK and notes in
  Drive `00 Development/Releases/v0.30.0`.
- [ ] **Step 3:** Before pushing, apply any one-time AWS prerequisites the build recorded (R2 bootstrap, if it applies) in the signed-in AWS
  console; read what each changes first and stop if it would change anything beyond what the rulings name.
- [ ] **Step 4:** Fast-forward `~/Documents/GitHub/CMMSX` from `~/Projects/CMMSX` main and push with GitHub Desktop. Watch CI and the
  "Deploy to AWS" run in the signed-in GitHub tab until both finish; on a failure, diagnose, fix on main with a test, re-run the gate's
  relevant parts and push again.
- [ ] **Step 5:** Confirm `https://cmx.cworks.com.eg` reports release 0.30.0, fetch the tag `v0.30.0` into both copies, then apply
  `infra/aws/dr.yml` through `deploy/aws/setup.sh` in AWS CloudShell (read the change set first: only the export-copy lifecycle rule and, if
  recorded, the secret replica may change).
- [ ] **Step 6:** Sign-in smoke test on the live site with a throwaway test organization is the owner's (no passwords are entered by
  Claude); report what is live, what is hidden (trust page, D9) and what still waits for the owner (trust text approval, security contact).
