# Task 6 report: setting up two-step for yourself

Commit: b20a213 `feat(0.30.0): people set up two-step sign-in and recovery codes` (branch feature/security-0.30.0, nothing pushed).

## Implemented
- `Features/TwoStepEndpoints.cs`: `TwoStepNotice` enum; `TwoStepUser` (Verify with clock hint 2-10 steps away, UseRecoveryCode, Clear, Secret with re-protect on read, ProtectSecret, EventKey); `TwoStepEndpoints.MapTwoStepEndpoints` (GET state, authenticator/start, authenticator/confirm, recovery-codes, off), mapped in `Program.cs` after `MapAuthEndpoints`.
- Setup token = `ITimeLimitedDataProtector` (purpose `TwoStep.Setup`, 10 minutes) over `{userId:N}:{base64 secret}`; a token made for another person, junk or expired is refused with "This setup has expired. Start again." Nothing is saved before the first code is confirmed.
- Codes only when the person had none; replacing the authenticator keeps the existing codes.
- `off`: refused while `TwoStepRules.RequiredAsync` ("Your organization requires two-step sign-in."), then password via `CheckPasswordSignInAsync(lockoutOnFailure: true)`, then a TOTP or recovery code (wrong codes count toward lockout via `AccessFailedAsync`, as `recovery-codes` does too).
- Notices: `EmailOutbox.TwoStepNoticeAsync` (system, ignoreToggles/ignoreEnabled, keepActor, no token); `EmailTemplates.TwoStepChanged` with five texts; keys `twostep.on/off/reset/codes/passkey`; `.invalid` addresses skipped by `QueueAsync`.
- Activity events `TwoStepEnabled`, `TwoStepDisabled`, `RecoveryCodesReplaced`. English + Arabic for every new text in `Localization/ar.json`.
- Service accounts are refused (start/confirm).

## Files
New: `Features/TwoStepEndpoints.cs`, `Tests/TwoStepSetupTests.cs`. Changed: `EmailOutbox.cs`, `EmailTemplates.cs`, `Program.cs`, `Localization/ar.json`, `Core/Auditing/AuditScope.cs`, `Core/Data/CmmsDbContext.cs`, `Tests/SubscriptionGatePathTests.cs`.

## Tests / TDD
- RED: with the map line commented out, `TwoStepSetupTests`: 11 failed (405), 2 non-SQL unit tests passed. GREEN after mapping: 13/13.
- Brief tests all present: Setup_needs_a_working_code, Setup_gives_ten_codes_once, Secret_is_stored_protected, Expired_setup_token_refused, Turning_off_refused_while_required, Turning_off_clears_everything, Notices_go_to_the_person, Person_without_email_sets_up_fine, Read_only_organization_can_set_up. Extra: New_codes_replace_the_old_ones, Notices_follow_the_persons_language, clock-hint/used-once unit test, recovery-codes keyed-only unit test; two path rows in SubscriptionGatePathTests.
- Pre-commit run: TwoStepSetupTests, TwoStepRuleTests, ArabicCoverageTests, KeyRingTests, SubscriptionGateTests, SubscriptionGatePathTests (+ ActivityReviewTests, ActivityFixTests): 83 passed, 0 failed, 0 skipped.

## Rules
- R5: `SubscriptionGate.Allowed` already exempts `StartsWithSegments("/api/auth")` (SubscriptionGate.cs:44), so `/api/auth/me/two-step/...` works in read-only/setup stage with no gate change. `Read_only_organization_can_set_up` proves it and that `PUT /api/settings/security/two-step` gets 423.
- R14: `TwoStepEndpoints.cs:94` `RecoveryCodes.TryUse(..., keys.RecoveryCodeKey)` with the default `allowLegacy: false`; test shows a legacy hash is not honoured.
- R17: `TwoStepEndpoints.cs:44-52` `TwoStepUser.Secret` mirrors `OperatorAuth.UnprotectSecret` (DangerousUnprotect, re-protect on `requiresMigration` on the tracked user; callers save).
- R18: `TwoStepEndpoints.cs:37-38` and `:46`: base64 (non-URL) of `CreateProtector(KeyRingProtection.UserTotpPurpose).Protect(bytes)`, exactly how `KeyRingProtection.RevokePlainKeysAsync` reads it (`Again(UserTotpPurpose, value, base64Url: false)`); test unprotects it with that purpose.

## Self-review
- A code is never accepted twice, so back-to-back actions need distinct 30 s steps (tests use steps -1, 0, +1); same as the console.
- Beyond the brief: `AuditScope.IsSensitive` now also masks names ending in `Hashes` (the generic change log would otherwise have recorded `RecoveryCodeHashes`) and `LastTotpStep` is ignored by the change log (noise on every sign-in). Both in Core, no migration.

## Concerns
- Web activity labels for `TwoStepEnabled`, `TwoStepDisabled`, `RecoveryCodesReplaced` (web `activity.ts`, en/ar.json) are not added: no web part in this task (Task 9). `TwoStepUser.Clear` leaves passkeys to Task 8.
- `twostep.reset`/`twostep.passkey` templates exist but nothing sends them yet (Tasks 8/12).

## R22 follow-up: replacing the authenticator needs proof
- Change: `POST /api/auth/me/two-step/authenticator/start` takes an optional body `{ code?, recoveryCode? }`; when `TwoStepEnabledAt` is set it is required (no body, or a wrong code, is 400 "That code didn't work."; wrong attempts count toward lockout via `CodeRightAsync`). A recovery code is spent; the code's step is saved. First-time setup is unchanged.
- Tests added: `Replacing_the_authenticator_needs_the_current_code` (no code and wrong code refused, secret unchanged, failure counted; right code starts; confirm swaps the secret and the old secret's code stops working) and `Replacing_with_a_recovery_code_uses_it_up`. `Setup_gives_ten_codes_once` now passes a current code when replacing.
- Command: `WT=<worktree> cmx-test "FullyQualifiedName~TwoStepSetupTests"` -> see result below.
Result: Passed! Failed 0, Passed 15, Skipped 0, Total 15.


## Fix round 1
1. Lockout: `/off` (and `recovery-codes`, `authenticator/start`) check `IsLockedOutAsync` first (429 "Too many failed attempts. Try again in a few minutes."). `/off` checks the password with `users.CheckPasswordAsync` + `AccessFailedAsync` on failure (no more `CheckPasswordSignInAsync`, which reset the count), and resets the count only after password and code are both right (`recovery-codes` and `start` reset after their code is right). Test `Right_password_and_wrong_codes_still_lock_the_person_out`: 8 x right password + wrong code locks out; 9th is 429; `recovery-codes` is 429 too.
2. Confirm: if the stored secret already equals the token's, answer 200 `recoveryCodes: null` without an activity entry or e-mail. Race safety: `ConcurrencyStamp` is renewed before the save; a concurrent second save throws `DbUpdateConcurrencyException`, which is answered "already done" if the stored secret is the token's, else "Something changed while this was happening. Try again." (new text, Arabic added). Tests `Confirming_twice_with_the_same_code_is_already_done` (one activity entry, one e-mail) and `Two_confirms_at_once_leave_working_recovery_codes` (two parallel confirms; exactly one returns codes; their keyed hashes are the stored ones; one activity entry). Deviation: the new secret's first code is verified with `lastStep = null`, not `user.LastTotpStep`, because that step belongs to the old secret (a fresh secret has no replay); a repeat is covered by the "already done" check.
3. `Refuse` now uses `Translator.T(text)`. The language comes from the request's Accept-Language (as for every endpoint), so test `Refusals_are_in_the_persons_language` sends it and gets "لم ينجح هذا الرمز.".
4. Setup token now carries `userId:secret:state`, state = first 16 hex of SHA-256 of the stored protected secret ("" when none). Confirm refuses ("expired") when it differs. Test `A_setup_token_from_before_two_step_was_turned_on_stops_working`.

Command: `WT=<worktree> cmx-test "FullyQualifiedName~TwoStepSetupTests|FullyQualifiedName~ArabicCoverageTests"`
Output: Passed! Failed 0, Passed 28, Skipped 0, Total 28.
