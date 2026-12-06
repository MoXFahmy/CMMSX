# Security and backups: runbook

This page is for the owner of CMX and whoever is on call. It says what protects CMX on AWS, what each alarm e-mail means and
what to do about it, and how to get data back. It describes release 0.29.0 and later (client security controls are in [CLIENT_SECURITY.md](CLIENT_SECURITY.md)). How the stacks are deployed is in
[DEPLOY_AWS.md](DEPLOY_AWS.md).

You do not need to be a cloud specialist to follow it. Commands are for **AWS CloudShell** (the `>_` icon in the AWS console
top bar), which is already signed in. In the commands, `<account>` is your 12-digit AWS account number and `<region>` is the
region the app runs in (London, `eu-west-2`, for the live site). To avoid typing the account number, run this first in CloudShell:

```bash
ACCOUNT=$(aws sts get-caller-identity --query Account --output text)
```

**Find it fast**

| I got or I see | Go to |
|---|---|
| An alarm e-mail | [Alarms and e-mails](#3-alarms-and-e-mails) |
| Someone deleted or damaged data | [Restore](#4-restore) |
| The deploy failed or is stuck | [When a deploy fails](#7-when-a-deploy-fails) |
| London is down for good | [Rebuild in Ireland](#5-rebuild-in-ireland) |
| I need to delete a locked backup | [Lifting the lock](#6-lifting-the-lock) |
| First deploy of 0.29.0 | [After the first deploy](#8-one-time-steps-after-the-first-deploy) |
| Every three months | [The quarterly rehearsal](#9-the-quarterly-rehearsal) |
| A client was deleted from the console | [Deleting a client](#11-deleting-a-client-0294) |
| The database is nearly full, or an import says there is no room | [Room in the database](#13-room-in-the-database-and-the-4csql-import-0297) |
| The master key, the key ring, or recovery codes stopped working | [The master key and the key ring](#14-the-master-key-and-the-key-ring-0300) |

## 1. What protects CMX

| Protection | What it does |
|---|---|
| **Web firewall** (AWS WAF, stack `cmms-edge`, N. Virginia) | In front of CloudFront. Blocks known bad addresses, SQL injection and known exploit patterns, and stops floods: more than 300 sign-in, sign-up or e-mail-link requests in 5 minutes from one address, more than 100 requester-answer-link requests, or more than 6,000 requests of any kind. A blocked visitor sees a short page in English and Arabic ("Too many requests from your network"). The managed body-size and cross-site-scripting body rules only count, so uploads, Excel imports and long texts are not blocked. VPN and hosting addresses are counted, not blocked. |
| **Count mode, then block mode** | The firewall starts in `count` (it records what it would block and blocks nothing). After a day or two with no real users caught, set `CMMS_WAF_MODE` to `block` ([DEPLOY_AWS.md](DEPLOY_AWS.md#move-the-web-firewall-to-block)). |
| **Internal load balancer** | The load balancer has no public address. Only CloudFront reaches it, through a CloudFront VPC origin, so nobody can go around the firewall. The app task's security group only admits the load balancer. |
| **Limits in the app** (per visitor address, in memory only; an IPv6 visitor counts by its /64 network, the block one home or server gets) | 20 wrong passwords in 15 minutes (successful sign-ins do not count), 5 sign-ups an hour, 10 e-mail-link resends an hour, 20 link confirmations in 15 minutes, 30 requester answer-link tries in 15 minutes, 30 tries of the public verify page in 15 minutes (0.30.0). A refused request gets "Too many attempts from your network. Try again in N minutes." and a `Retry-After` header. The per-account lockout still applies. API keys keep their own limit. |
| **No addresses stored** | The visitor's address (from CloudFront's `CloudFront-Viewer-Address` header) feeds the limits only, in memory. It is never written to the database, the activity log or the application log. For that reason an alarm e-mail never says which address attacked; the firewall's sampled requests do (see [sign-in attack](#3-alarms-and-e-mails)). |
| **Master key and key ring** (0.30.0) | One secret in Secrets Manager (the master key) sits outside the database. Two keys are derived from it: one for the client recovery codes (stored only as keyed hashes) and one that encrypts the data-protection key ring, which protects the authenticator secrets and the one-time link tokens kept on queued e-mails. A copy of the database alone therefore cannot open them. See [section 14](#14-the-master-key-and-the-key-ring-0300). |
| **Browser security headers** | Every response carries a content security policy, HSTS (over HTTPS), frame protection, `nosniff`, a referrer policy and a permissions policy. Downloads of uploaded files keep their stricter policy, so an upload can never run as a page. The policy is in `server/FourC.Cmms.Api/Infrastructure/SecurityHeaders.cs`; each exception is commented there. If a page suddenly looks broken, the browser's console shows which source the policy refused. **With maps set up (0.42.0)** the hosts in `Maps__Hosts` (OpenFreeMap by default) are added to `img-src` and `connect-src`, and nothing else is widened; with `Maps__StyleUrl` blank the policy is exactly the one before. The map's worker is served from the app's own address (`worker-src 'self'`), and nothing is sent to those hosts except the map requests of the person's browser ([MAPS.md](MAPS.md#the-map-background-and-its-options)). |
| **E-mail check on sign-up** | When switched on (`CMMS_REQUIRE_EMAIL_CONFIRMATION`, and only while e-mail is set up), a new organization's owner cannot sign in until they click the link in the confirmation e-mail (valid 48 hours). The e-mail is sent whatever the e-mail allow-list says, because it goes only to the address that signed up. Organizations never confirmed within **7 days** are deleted with everything in them, once a day; each deletion is logged with the organization's id only. People an administrator adds, imported people, existing organizations and service accounts are never asked. |
| **Deploy-pipeline guard** | GitHub is on the internet, so the pipeline is treated as untrusted for backups. The role CloudFormation deploys with is explicitly denied: deleting recovery points or shortening their life; deleting the Ireland vault or changing any of its settings (access policy, lock, notifications); deleting the Ireland database backup copies; deleting, disabling or rewriting the policy of the Ireland encryption key; bypassing Object Lock; writing, deleting or reconfiguring anything in the Ireland buckets (objects, versions, lifecycle, replication, Object Lock, versioning, ownership, ACLs, policy, encryption, public access); creating, changing or deleting the recovery stack `cmms-dr`; stopping or changing CloudTrail; and writing to the trail bucket. What the pipeline needs keeps working: copying files and exports into Ireland (S3 replication), copying snapshots into the Ireland vault (AWS Backup) and the database's continuous copy (RDS, with the Ireland key). |
| **Permissions boundary** | Every role the pipeline creates under the `/cmms/` path must carry the policy `cmms-boundary-<region>` (the pipeline cannot create a role without it). The boundary repeats the same denies, so the pipeline cannot create a role that escapes the guard. A role inside the boundary also cannot change IAM or pass a role outside `/cmms/`. |
| **CloudTrail** | One multi-region trail, `cmms-trail`, records who did what in the AWS account into the bucket `cmms-trail-<account>` (log validation on; Object Lock governance 90 days; moved to cheaper storage at 90 days; deleted at 365 days). It is created by `setup.sh` in the `cmms-github` stack, outside the pipeline's reach, unless the account already had a multi-region trail. |
| **GuardDuty** | Detectors in London (with S3 protection, runtime monitoring of the app task, and malware scanning of every new upload in the files bucket) and in N. Virginia (basic). Findings of severity 4 or higher are e-mailed to the alarm address. Malware findings only alert; the app still serves the file. GuardDuty does not cover SQL Server databases. |
| **CI security checks** | Every build runs `scripts/security-check.sh`: NuGet and npm packages with a known high or critical flaw (npm only when a fix exists), and leaked secrets (gitleaks). A finding stops the build. A reviewed exception goes in `.github/security-allowlist.txt` with a reason and an expiry date at most 90 days away; the file is empty now. `cfn-lint` and a check that every `/cmms/` role carries the boundary also run in CI. |
| **Image scan** | Before each deploy, Trivy scans the built container; a critical flaw that has a fix stops the deploy. ECR's scan on push stays on. |

## 2. Backups

### Targets

| | London (database or region healthy) | London region lost |
|---|---|---|
| Most data you can lose (RPO) | 5 minutes | about 15 minutes |
| Time to be back (RTO) | 2 hours | 8 hours, from Ireland |

These are targets, not measured results. The [quarterly rehearsal](#9-the-quarterly-rehearsal) is how you find out. The 15-minute
figure holds for the default Ireland method below; with the fallback it is 1 to 2 hours.

### The layers

| Layer | How | Kept | Where |
|---|---|---|---|
| Point-in-time restore | RDS automated backups, to the minute | 35 days | London |
| Continuous copy of the database | RDS cross-Region automated backups, encrypted with the Ireland key. Point-in-time restore also works in Ireland | 7 days | Ireland |
| Daily snapshot | AWS Backup, 01:00 UTC | 35 days | London vault `cmms-app-vault`, copied to Ireland vault `cmms-dr-vault` |
| Monthly snapshot | AWS Backup, 1st of the month, 01:00 UTC | 12 months | both vaults |
| Weekly export | Native SQL Server backup (`.bak`) written by RDS every Sunday from 02:00 UTC, started by the app. File `native/cmms-<date>.bak` | 90 days | bucket `cmms-backups-<account>-eu-west-2` (London), replicated to `cmms-dr-backups-<account>` (Ireland) |
| Files (attachments) | S3 versioning plus replication of every new file and version to Ireland. Replaced and deleted versions expire after 90 days in London and after **1 year** in Ireland | 90 days of old versions (London), 1 year (Ireland) | files bucket (London), `cmms-dr-files-<account>` (Ireland) |
| Infrastructure | Templates and workflow in git | forever | GitHub |

**Which Ireland database method is configured.** By default (`CMMS_IRELAND_DB_COPY` = `replication`) the database reaches
Ireland by RDS cross-Region automated backups, which gives point-in-time restore in Ireland and about 15 minutes of exposure.
If RDS refuses this for the database's edition, set `CMMS_IRELAND_DB_COPY` to `hourly-snapshots` and re-run the deploy. That
switches on a fallback: an hourly AWS Backup snapshot copied at once to the Ireland vault and **kept 7 days there** (2 days in
London). The exposure becomes 1 to 2 hours, and there is no point-in-time restore in Ireland. The daily and monthly snapshots,
the weekly export and the file copies are the same either way.

**Deletions are not copied.** If a file is deleted in London, it stays current in Ireland. Replication copies new files and new
versions only. **Ireland keeps replaced file versions longer** (a year, against London's 90 days): if someone overwrote files
with junk, the junk is copied to Ireland as new versions, and the good ones stay there, replaced but recoverable, for a year.

### Locks

The Ireland vault, its key and the two Ireland buckets are in the stack **`cmms-dr`**, which `setup.sh` creates and updates as
you, the account administrator ([DEPLOY_AWS.md](DEPLOY_AWS.md#1-connect-aws-to-github-once-about-5-minutes)). The deploy pipeline
can read it but cannot change it, and cannot change any setting on what it holds: so a change to `infra/aws/dr.yml` takes effect
only when you **re-run `setup.sh`**, never by running the deploy workflow (which warns when the two differ).

- **Ireland vault** (`cmms-dr-vault`): AWS Backup Vault Lock in **governance mode**, retention between 7 and 400 days. The
  pipeline and anything it creates cannot delete or shorten the copies, nor change the vault's lock or access policy. A console administrator (the root user, or an IAM
  administrator outside the pipeline) can still lift the lock ([section 6](#6-lifting-the-lock)). Whether to move to compliance
  mode (nobody can delete, irreversible) is a decision for later, after a quarter of clean rehearsals.
- **London vault** (`cmms-app-vault`): an access policy lets only the root user delete a recovery point. Snapshots still expire on
  their own schedule.
- **Ireland buckets**: S3 Object Lock, governance mode, default retention 35 days (files) and 90 days (exports); replaced file
  versions are kept a year after they are replaced (exports expire after 90 days, as in London). They have no
  bucket policy on purpose. The pipeline may not add one, nor change their lifecycle, replication, Object Lock, versioning or
  any other setting, nor write or delete anything in them, nor replicate a deletion into them (S3 replication from London
  still copies every new file and version into them; deletions were never copied).
- **Ireland key** (`alias/cmms-dr`): encrypts the Ireland vault and the replicated database backups. Never disable it and never
  schedule its deletion: the copies cannot be read without it. The pipeline cannot do either, nor change the key's policy.

## 3. Alarms and e-mails

All alarms go to the address in `CMMS_ALERT_EMAIL`. Two SNS topics send them: `cmms-alerts` (London) and `cmms-edge-alerts`
(N. Virginia, only for the firewall alarm, the CloudFront error alarm and N. Virginia GuardDuty findings). Each recipient confirms each subscription once,
by the link in the e-mail AWS sends. Until then nothing arrives, so check this first when no alarm has ever reached anyone
(`aws sns list-subscriptions-by-topic --region <region> --topic-arn <arn>` shows `PendingConfirmation` for an unconfirmed one).

Alarms from CloudWatch say the alarm name and why. Backup, restore test and GuardDuty e-mails come through EventBridge and are
raw JSON: look for `state`, `status`, `severity`, `type` and `title`. Alarm names start with the app stack's name (`cmms-app`).

### Alarms

| Alarm | Fires when | What to do |
|---|---|---|
| `cmms-app-site-errors` | More than 10 server errors (5xx) in 5 minutes | Open the site. Look in CloudWatch, log group `/ecs/cmms-app`, for errors. If it began right after a deploy, re-run the previous good deploy (Actions, Deploy to AWS), see [rollback](#7-when-a-deploy-fails). |
| `cmms-app-app-down` | No healthy app task behind the load balancer for 3 minutes (no data counts as down) | ECS, the cluster whose name starts with `cmms-app`, the service, *Tasks* and *Events*: see why the task stopped. `https://<address>/api/health` should answer. Often a bad deploy or a database that is down. The service restarts tasks by itself. |
| `cmms-app-database-busy` | Database CPU above 85% for 15 minutes | Look for a heavy import or report. If it keeps happening, a bigger class (`CMMS_DB_INSTANCE_CLASS`, e.g. `db.t3.small`; a few minutes' restart). |
| `cmms-app-database-disk` | Free database storage below 3 GB (of 20 GB) | Check the size alarm below. More storage is a change to `AllocatedStorage` in `infra/aws/cmms.yml`; in an emergency raise it in the RDS console (Modify) and put the same value in the template so the next deploy does not fight it. |
| `cmms-app-database-size` | The daily size measurement reached 7 GB (7,168 MB) | The free SQL Server Express edition stops at **10 GB**, and then writes fail. You have time, not much. Plan the move to a bigger edition: restore a snapshot into a new instance (minutes of downtime). Attachments are in S3, not in the database, so growth is data, history and logs. From 0.29.7 a client's 4CSQL import is also refused at 9 GB (`Import:DatabaseLimitMb`), before it writes anything; see [section 13](#13-room-in-the-database-and-the-4csql-import-0297). |
| `cmms-app-database-size-not-measured` | **"Database size not measured":** no daily size line (`DatabaseSize mb=`) in the app log for 2 days | The 7 GB alarm is blind until this is fixed. The app measures once a day. Check the app is running, then the log for `Platform job failed: Measuring the database`. Platform jobs are off if the setting `Platform:JobsAutoRun` is false. |
| `cmms-app-sign-in-attack` | More than 50 failed or turned-away sign-ins in 5 minutes (from 0.29.1 the app's refusals, logged as `SignInRefused`, count too, so the alarm stays on while an attack is being turned away) | Someone is guessing passwords (or a shift of people forgot a changed password; wrong passwords, locked accounts and unknown e-mails all count). The per-address limit already turns an address away after 20 wrong tries in 15 minutes. To see the addresses: N. Virginia console, *WAF & Shield*, web ACL `cmms-edge-webacl`, *Sampled requests*. If it is a real attack and the firewall is still in `count`, switch to `block`. |
| `cmms-app-native-export-error` | An export reported `BackupExport status=ERROR` | Sundays only. Read the log line in `/ecs/cmms-app` for the reason. The app tries again every hour that Sunday until it works (or gives up after 3 hours of waiting on one try). Common causes: the option group or its role was changed, the bucket is missing. Fix, then wait for the next try, or restart the service to try at once (an export is due on a Sunday from 02:00 UTC until one has succeeded). On any other day the next Sunday tries again. |
| `cmms-app-native-export-missing` | No successful export in the last calendar week (Monday to Sunday, UTC); fires **the Monday after a missed Sunday** | The week was missed, so the newest `.bak` is more than a week old. Fix the cause as above. The alarm stays on until a week that contains a successful export has ended, so it can still show on the next Monday after you fixed it. The other layers (snapshots, point-in-time) were not affected. |
| `cmms-app-files-replication-failed` | S3 failed to copy one or more uploaded files to Ireland (`cmms-dr-files-<account>`) in 5 minutes | The London copy is fine; the Ireland copy of those files is missing. S3 console, the files bucket (output `FilesBucketName`), *Metrics*, *Replication metrics* shows when. Usual causes: the Ireland bucket was changed or removed by hand, or the replication role (`cmms-app-ReplicationRole-…`) was changed. Fix the cause, then copy the failed files once with an S3 Batch Replication job limited to objects whose replication status is *Failed* (as in [section 8](#8-one-time-steps-after-the-first-deploy), step 1). The alarm stays on until a file copies successfully again (the next upload). |
| `cmms-app-ses-bounce-rate` (0.30.0) | SES's reputation bounce rate is 5 % or more (hourly maximum) | SES is e-mailing addresses that do not exist, often after a client was imported with wrong addresses or someone is using a sign-in page to send to made-up ones. At 10 % AWS can pause sending. SES console, *Reputation metrics*, then find the cause; stop it before the rate climbs. |
| `cmms-app-ses-complaint-rate` (0.30.0) | SES's reputation complaint rate is 0.1 % or more | People mark CMX e-mail as spam. AWS's own warning line. Look at which e-mail it is (SES console, *Reputation metrics*) and at whether a client invited people who did not expect it. |
| `cmms-app-link-email-cap-reached` (0.30.0) | The app logged `LinkEmailCapReached` in the last hour: an organization asked for 50 link e-mails in a day (`Mail:LinkEmailsPerOrgPerDay`) | Someone is using that organization's sign-in page to send password-reset or confirmation e-mails to strangers, or a person keeps pressing Forgot password. The app stops queuing more for that organization for 24 hours and still answers "ok" to the visitor. The log line carries the organization's id only: find it in the console. Invitations sent by an administrator or the console are not counted. |
| `cmms-app-exports-replication-failed` | S3 failed to copy the weekly export (`native/cmms-<date>.bak`) to Ireland (`cmms-dr-backups-<account>`) | The London export is fine; Ireland lacks that week's copy. Same causes and fix as above, on the export bucket (output `BackupsBucketName`). The alarm stays on until the next export copies, a week later, unless you copy the failed one with Batch Replication. |
| `cmms-cloudfront-errors` (N. Virginia, topic `cmms-edge-alerts`; from 0.29.1) | CloudFront answered 5 percent or more of requests with a 5xx error, in 3 of the last 5 minutes | The app or its load balancer is failing for visitors, or an origin is down. Check `cmms-app-site-errors` and open the site yourself. It is created once the app stack reports a `DistributionId`; with no traffic it stays quiet. |
| `cmms-waf-blocking` (N. Virginia, topic `cmms-edge-alerts`) | More than 1,000 requests blocked in 5 minutes | An attack, or a rule catching real users. Check *Sampled requests* on the web ACL. If real users are caught, go back to `count` ([DEPLOY_AWS.md](DEPLOY_AWS.md#move-the-web-firewall-to-block)). In `count` mode nothing is blocked, so this alarm cannot fire; look at the counted requests instead. |

### E-mails that are not alarms

| E-mail | Meaning | What to do |
|---|---|---|
| **AWS Backup job failed** (`Backup Job State Change` or `Copy Job State Change`, state `FAILED`, `ABORTED` or `EXPIRED`) | A snapshot, or its copy to Ireland, did not complete | AWS Backup console, *Jobs* (London for a backup, Ireland for the receiving side of a copy): read the status message. The next daily job tries again; start an on-demand backup from the vault if you cannot wait. If copies to Ireland keep failing, check the Ireland key is enabled and the vault exists. |
| **Restore test result** (`Restore Job State Change`, `COMPLETED`, `FAILED` or `ABORTED`, with times) | The monthly automatic restore test. On the 2nd of each month at 04:00 UTC AWS Backup restores the latest snapshot into a temporary small instance and deletes it after 4 hours | `COMPLETED` is the good news. `FAILED` or `ABORTED`: AWS Backup, *Restore jobs*, read the message, and treat it as a failed backup until proven otherwise. No e-mail by the 3rd is itself a problem. "Checked" means the restore completed and the instance came up; the data inside is not compared. |
| **GuardDuty finding** (severity 4 or higher; London on `cmms-alerts`, N. Virginia on `cmms-edge-alerts`) | GuardDuty saw something unusual: an upload with malware, odd behaviour in the app task, use of stolen keys, a bad address | Open GuardDuty in the region named in the e-mail and read the finding. A malware finding on an upload: find the file (the finding names the object), remove it from CMX, tell the organization. A finding that suggests stolen AWS keys or an unknown login: change the credentials involved at once and look at CloudTrail (*Event history*, or the logs in `cmms-trail-<account>`). |

### A gap to know about

If CloudFront cannot reach the load balancer (a broken VPC origin), the app and its load balancer stay healthy, so none of the
alarms above fires. After any deploy, open the site yourself; the deploy workflow's last step does it for you and fails the run
if the version does not answer.

## 4. Restore

Before you restore, decide what you need: one file, a few records, or the whole database. For a few records, restore into a
**new** instance and copy what you need; replacing the live database loses everything entered since the restore point.

Find the live database and the values a restore needs:

```bash
aws rds describe-db-instances --region <region> \
  --query "DBInstances[?starts_with(DBInstanceIdentifier,'cmms-app')].[DBInstanceIdentifier,DBInstanceStatus,DBInstanceClass]" --output table
aws rds describe-db-instances --region <region> --db-instance-identifier <identifier> \
  --query "DBInstances[0].[DBSubnetGroup.DBSubnetGroupName,VpcSecurityGroups[0].VpcSecurityGroupId,OptionGroupMemberships[0].OptionGroupName]" --output text
```

The three values from the second command are the subnet group, security group and option group that every restore below needs,
so the new instance is private and sits where the app can reach it. Every restore creates a **new** instance; none overwrites
the live one.

### 4.1 A point in time in London

Console: RDS, *Databases*, the database whose name starts with `cmms-app`, *Actions*, *Restore to point in time*. Choose the
time (or *Latest restorable time*), a new name such as `cmms-restore-1`, the subnet group and security group from above, and
*Publicly accessible: No*. Or:

```bash
aws rds restore-db-instance-to-point-in-time --region <region> \
  --source-db-instance-identifier <identifier> --target-db-instance-identifier cmms-restore-1 \
  --restore-time 2026-12-01T09:30:00Z \
  --db-subnet-group-name <subnet-group> --vpc-security-group-ids <security-group> \
  --option-group-name <option-group> --no-publicly-accessible --no-multi-az \
  --copy-tags-to-snapshot --auto-minor-version-upgrade
```

(Use `--use-latest-restorable-time` instead of `--restore-time` for the newest point.) The time is UTC. Restoring takes
roughly 20 to 60 minutes. The flags match the database in `infra/aws/cmms.yml` (private, one zone, tags copied to snapshots,
minor upgrades on, the native-backup option group). A restore keeps the source's storage encryption key, instance class and
master password, but **not** its backup retention or the copy to Ireland; section 4.5 sets those.

### 4.2 A point in time in Ireland

For when the London database or region is gone. The replicated automated backups are in Ireland:

```bash
aws rds describe-db-instance-automated-backups --region eu-west-1 \
  --query "DBInstanceAutomatedBackups[].[DBInstanceIdentifier,Status,RestoreWindow.EarliestTime,RestoreWindow.LatestTime,DBInstanceAutomatedBackupsArn]" --output table
```

`LatestTime` should be within about 15 minutes of now. Console: RDS in Ireland, *Automated backups*, the *Replicated* tab, the
backup, *Actions*, *Restore to point in time*. Or:

```bash
aws rds restore-db-instance-to-point-in-time --region eu-west-1 \
  --source-db-instance-automated-backups-arn <DBInstanceAutomatedBackupsArn> \
  --target-db-instance-identifier cmms-restore-ie --use-latest-restorable-time \
  --db-subnet-group-name <subnet-group> --vpc-security-group-ids <security-group> \
  --option-group-name <option-group> --no-publicly-accessible --no-multi-az \
  --copy-tags-to-snapshot --auto-minor-version-upgrade
```

Use the subnet group, security group and option group of the network the app will run in. Option groups are per region: the
London one is not there, so a restored instance has no native-backup option until you give it the one the stack in that region
made (see [section 5](#5-rebuild-in-ireland)); without it the weekly export fails. This method exists only when
`CMMS_IRELAND_DB_COPY` is `replication`.

### 4.3 A snapshot from the London vault

Console: AWS Backup (London), *Vaults*, `cmms-app-vault`, choose a recovery point (daily ones are kept 35 days, monthly ones 12
months), *Restore*. Give a new instance name, the subnet group, security group and option group from above, and *Publicly
accessible: No*. For the role choose *Default role* (AWS Backup makes it) or the role whose name starts with
`cmms-app-BackupRole`. The same snapshots also show in RDS under *Snapshots*, *Backup service*.

### 4.4 A copy from the Ireland vault

Same as above, in Ireland: AWS Backup (Ireland), *Vaults*, `cmms-dr-vault`, a recovery point, *Restore*. Choose the default
subnet group (or the new stack's) and a security group with no inbound access you do not need. The copy is encrypted with the
Ireland key, which the restore uses by itself. Daily and monthly snapshots are there; on the hourly fallback so are hourly
copies for 7 days.

### 4.5 Put a restored database in service

Any restored instance is a new instance with its own address. The simplest way to give it to the app is to swap names, so the
address the app already uses points at it. The app must be stopped while you do this.

A restore into the same stack (4.1, 4.3, or 4.4 in the app's own region) keeps the database login the stack's secret already
holds, so no password step is needed. A restore into a **different** stack (a rebuild) does not: see [section 5](#5-rebuild-in-ireland),
step 6.

1. Stop the app (no writes while you swap). Take the cluster and service names from the `cmms-app` stack's outputs
   `ClusterName` and `ServiceName`:
   ```bash
   aws ecs update-service --region <region> --cluster <ClusterName> --service <ServiceName> --desired-count 0
   ```
2. Rename the live database out of the way, then the restored one into its place (each takes a few minutes; wait for
   *available* between them):
   ```bash
   aws rds modify-db-instance --region <region> --db-instance-identifier <identifier> --new-db-instance-identifier <identifier>-old --apply-immediately
   aws rds modify-db-instance --region <region> --db-instance-identifier cmms-restore-1 --new-db-instance-identifier <identifier> --apply-immediately
   ```
3. Start the app again:
   ```bash
   aws ecs update-service --region <region> --cluster <ClusterName> --service <ServiceName> --desired-count 1
   ```
4. Check `https://<address>/api/health`, sign in, and look at the newest records.
5. **Put the backup settings back.** A restore starts with RDS's default backup retention and no copy to Ireland, and running
   **Deploy to AWS** does **not** fix that: CloudFormation only changes what the template or its parameters changed, and it does
   not notice that a setting on the database differs. Set them yourself (wait for the instance to be *available* first):
   ```bash
   aws rds modify-db-instance --region <region> --db-instance-identifier <identifier> --backup-retention-period 35 --apply-immediately
   aws rds describe-db-instances --region <region> --db-instance-identifier <identifier> \
     --query "DBInstances[0].[BackupRetentionPeriod,DBInstanceArn,OptionGroupMemberships[0].OptionGroupName,DBSubnetGroup.DBSubnetGroupName]" --output text
   ```
   The first number should read `35`; the option group must be the stack's (it carries the native backup option). Then, only if
   `CMMS_IRELAND_DB_COPY` is `replication`, start the copy to Ireland again. The key is the `cmms-dr` stack's output `DrKeyArn`:
   ```bash
   KEY=$(aws cloudformation describe-stacks --region eu-west-1 --stack-name cmms-dr --query "Stacks[0].Outputs[?OutputKey=='DrKeyArn'].OutputValue" --output text)
   aws rds start-db-instance-automated-backups-replication --region eu-west-1 \
     --source-db-instance-arn <DBInstanceArn from above> --kms-key-id "$KEY" --backup-retention-period 7
   aws rds describe-db-instance-automated-backups --region eu-west-1 \
     --query "DBInstanceAutomatedBackups[].[DBInstanceIdentifier,Status,RestoreWindow.LatestTime]" --output table
   ```
   The new instance should appear in Ireland (a few minutes, then a recent `LatestTime`). On the hourly fallback there is
   nothing to start. The table above lists every setting the template gives the database; the template sets no deletion
   protection and no log exports, so there is nothing else to restore.
6. Keep `<identifier>-old` for a few days, then delete it in the RDS console. Do not delete it before you are sure.

### 4.6 A single file

Files are in the versioned bucket named by the `cmms-app` stack's output `FilesBucketName` (call it `$B`). Ask a developer for
the file's key if you only know the record.

```bash
B=<FilesBucketName>
aws s3api list-object-versions --region <region> --bucket "$B" --prefix "<key>" \
  --query "{Versions:Versions[].[Key,VersionId,LastModified,IsLatest],DeleteMarkers:DeleteMarkers[].[Key,VersionId,LastModified]}"
```

- **A file that was deleted** shows a delete marker as the latest version. Remove the marker and the file is back:
  ```bash
  aws s3api delete-object --region <region> --bucket "$B" --key "<key>" --version-id "<marker VersionId>"
  ```
- **A file that was replaced or damaged:** copy the good version over the current one:
  ```bash
  aws s3api copy-object --region <region> --bucket "$B" --key "<key>" --copy-source "$B/<key>?versionId=<VersionId>"
  ```
  (Old versions are kept 90 days in London.)
- **From the Ireland copy** (London bucket lost, or the versions are gone; Ireland keeps replaced versions for a year):
  ```bash
  aws s3api list-object-versions --region eu-west-1 --bucket "cmms-dr-files-$ACCOUNT" --prefix "<key>"
  aws s3api get-object --region eu-west-1 --bucket "cmms-dr-files-$ACCOUNT" --key "<key>" --version-id "<VersionId>" restored-file
  aws s3 cp restored-file "s3://$B/<key>"
  ```
  The Ireland copy still holds files deleted in London, because deletions are not copied.

### 4.7 A native `.bak` export, into any SQL Server

The newest export is in the London bucket `cmms-backups-<account>-eu-west-2` and in `cmms-dr-backups-<account>` (Ireland), as
`native/cmms-<date>.bak` (the Sunday's date):

```bash
aws s3 ls "s3://cmms-backups-$ACCOUNT-eu-west-2/native/"
aws s3 cp "s3://cmms-backups-$ACCOUNT-eu-west-2/native/cmms-<date>.bak" .
aws s3 ls "s3://cmms-dr-backups-$ACCOUNT/native/" --region eu-west-1
```

Then, on any SQL Server of the same or a newer version than the one in AWS (2022 by default), restore it as usual
(`RESTORE DATABASE cmms FROM DISK = '<path>' WITH MOVE ...`, or the SQL Server Management Studio dialog). The export is a full
copy of the `cmms` database as it was on that Sunday; use it when you want your data outside AWS, in another cloud, or to look
at something without touching the live instance.

To restore it into an RDS SQL Server instance that has the native-backup option (the stack's option group does), a database
administrator runs `exec msdb.dbo.rds_restore_database @restore_db_name='cmms_recovered', @s3_arn_to_restore_from='arn:aws:s3:::cmms-backups-<account>-eu-west-2/native/cmms-<date>.bak'`
and follows it with `exec msdb.dbo.rds_task_status`. The restore target must not already exist, and the Express edition's 10 GB
cap still applies.

## 5. Rebuild in Ireland

For when the London region is lost or unusable for a long time. This is documented, not automated: do it by hand, and rehearse it
([section 9](#9-the-quarterly-rehearsal)). It needs a console administrator, because it uses the root or administrator access the
pipeline does not have.

1. **Make sure the copies are fine.** In Ireland: `cmms-dr-vault` holds recent recovery points; `aws rds describe-db-instance-automated-backups --region eu-west-1`
   (section 4.2) shows a recent `LatestTime` when you use `replication`; the files bucket `cmms-dr-files-<account>` has the files.
   Nothing here depends on London.
2. **Set up the new region.** In CloudShell **in the new region**: `bash setup.sh` (`REGION=eu-west-1 bash setup.sh` also works).
   It creates the `cmms-github` stack there (role `cmms-github-deploy-<region>`, boundary `cmms-boundary-<region>`, template
   bucket) and checks the recovery stack `cmms-dr` in Ireland (no change; it prints its outputs). Set the GitHub variables
   `AWS_REGION` and `AWS_DEPLOY_ROLE_ARN` to the new region's values (the script prints them).
3. **Choose the trail.** `setup.sh` finds the old region's `cmms-trail` and does not create another (it sets `CreateTrail` to
   `false`). The default decision is to **keep the old region's `cmms-github` stack**: its trail keeps the account's history and
   its locked bucket. If the old region is gone for good and its trail no longer logs, a console administrator creates a
   multi-region trail in the new region by hand (a new bucket name: `cmms-trail-<account>` is taken by the old one and the
   template cannot reuse it), and the old logs stay in the old bucket until they expire. The pipeline cannot do either.
4. **Variables for a rebuild into Ireland itself.** RDS cannot copy automated backups into the region they are already in, so set
   `CMMS_IRELAND_DB_COPY` to `hourly-snapshots` for that deploy. (Rebuilding in a third region keeps `replication`.) Check
   `CMMS_DB_MAJOR_ENGINE_VERSION` against the restored engine version.
   **Master key (0.30.0).** Never let the rebuilt stack make a new master key: the restored database holds recovery codes, authenticator
   secrets and link tokens that only the old key opens. The key is a Secrets Manager secret whose description is "CMX master key
   (cmms-app)" (logical name `SecurityKeySecret` in `infra/aws/cmms.yml`), replicated to Ireland by the app stack. Before the deploy
   in step 5: in the Ireland console, Secrets Manager, region `eu-west-1`, open that secret (it shows as a replica), choose
   *Promote to standalone secret*, and copy its ARN into the GitHub variable `CMMS_MASTER_KEY_SECRET_ARN`. The deploy passes it to the
   stack as `MasterKeySecretArn`; the stack then creates no new key and the app reads this one. To find it:
   ```bash
   aws secretsmanager list-secrets --region eu-west-1 --query "SecretList[?Description=='CMX master key (cmms-app)'].[Name,ARN,PrimaryRegion]" --output table
   ```
   A rebuild **in Ireland itself** uses the same step (the secret there is the replica, promoted the same way). A rebuild in a
   third region reads the Ireland secret by its ARN. **This case is untested**: do not rely on it blindly. Watch the first app task start
   and check its log for the master-key warning; if it fails to start or warns, stop and fix before going on. If the secret cannot be found,
   stop: without it every administrator's second step stops working (recovery codes and authenticator secrets cannot be read),
   and the operators' too. Leave `CMMS_MASTER_KEY_SECRET_ARN` set afterwards, so later deploys keep using that secret.
5. **Deploy.** If you use your own domain (`CMMS_DOMAIN`), first **free it from the old distribution**: CloudFront refuses a second
   distribution with the same name, and the old London distribution still holds it (CloudFront is global, so this works while
   London is down). CloudFront console, *Distributions*, the one whose description is `CMX (cmms-app, eu-west-2)`, *Edit*,
   remove the domain from *Alternate domain names*, *Save*, and wait until it shows *Deployed*. If you cannot edit it, empty
   `CMMS_DOMAIN` for this deploy and set it back in step 7, once the old distribution no longer holds the name. Then run
   **Deploy to AWS**. It reads `cmms-dr`, deploys `cmms-edge` again (no changes) and creates `cmms-app` in the new region with an
   **empty** database. The first run takes 30 to 40 minutes.
   - The new region gets its own weekly-export bucket, `cmms-backups-<account>-<region>`; the London one is kept.
6. **Bring the data.** Stop the new app (section 4.5, step 1). Restore the Ireland copy as a new instance **inside the new stack's
   network** (section 4.2 for the point in time, or 4.4 for a snapshot), using the subnet group, security group and option group
   of the empty instance the stack made (the commands in [section 4](#4-restore) show them). Then swap names (4.5, step 2
   only: leave the app stopped; skip the start in step 3).
   **Reset the database password before starting the app.** The new stack made its own random password for the login
   `cmmsadmin` and keeps it in its secret (stack output `DatabaseSecretArn`); the app reads it from there. The restored copy still
   has the **old** stack's password, so the app could not sign in to it, and a deploy would not change that. Set the restored
   instance's password to the new secret's value (the secret stays the one place the password lives). The commands write it to
   a private temporary file, so it never appears on the screen, in the shell history or on a command line, and delete the file
   straight away. Replace `<identifier>` with the database's name (the one the stack made, which the restored copy now has):
   ```bash
   umask 077
   F=$(mktemp)
   aws secretsmanager get-secret-value --region <new region> --secret-id <DatabaseSecretArn> --query SecretString --output text \
     | python3 -c 'import sys,json; pw=json.load(sys.stdin)["password"]; json.dump({"DBInstanceIdentifier":"<identifier>","MasterUserPassword":pw,"ApplyImmediately":True}, open(sys.argv[1],"w"))' "$F"
   aws rds modify-db-instance --region <new region> --cli-input-json "file://$F"
   rm -f "$F"; unset F
   aws rds wait db-instance-available --region <new region> --db-instance-identifier <identifier>
   ```
   This takes a few minutes. Then start the app with a fresh deployment, so its tasks pick the connection up again:
   ```bash
   aws ecs update-service --region <new region> --cluster <ClusterName> --service <ServiceName> --desired-count 1 --force-new-deployment
   ```
   Put the backup settings back (4.5, step 5; in the new region), then copy the files into the new bucket:
   ```bash
   aws s3 sync "s3://cmms-dr-files-$ACCOUNT" "s3://<new FilesBucketName>" --region eu-west-1
   ```
7. **Point the name at it.** Take the new distribution's address from the `cmms-app` stack output `DistributionDomain`. If you use
   your own domain (`CMMS_DOMAIN`), change its CNAME at your DNS host to that address (the certificate is the same one, in
   N. Virginia); if you emptied `CMMS_DOMAIN` in step 5, set it back and run **Deploy to AWS** again. The old `dxxxxxxxx.cloudfront.net` address stops working with the old stack, so the Android app and printed QR
   labels that use it need the domain; technicians send waiting changes before and sign in again after.
8. **Check** `https://<address>/api/health`, sign in, open the newest records and a few attachments. Run the CMX alarms test
   (section 9, step 1) so you know alarms reach the inbox from the new region, and confirm the two subscription e-mails again if
   `CMMS_ALERT_EMAIL` changed.

## 6. Lifting the lock

Sometimes a lock has to come off: a wrong retention was set, or a copy must be deleted by law. Only a **console administrator**
can do it: the root user, or an IAM administrator who is not the deploy pipeline. The pipeline cannot, by design, and nobody
should add that ability to it.

- **Ireland vault lock.** AWS Backup (Ireland), *Vaults*, `cmms-dr-vault`, delete the vault lock configuration (or
  `aws backup delete-backup-vault-lock-configuration --region eu-west-1 --backup-vault-name cmms-dr-vault`). Governance mode
  allows it. Afterwards a recovery point can be deleted from the vault the usual way. **Put the lock back by hand** as soon as
  you are done; neither the deploy workflow nor re-running `setup.sh` does it, because CloudFormation only applies what changed
  in the template, and the vault belongs to `setup.sh`'s stack `cmms-dr`, which the pipeline cannot touch. The values are the
  ones in `infra/aws/dr.yml` (`MinRetentionDays` 7, `MaxRetentionDays` 400):
  ```bash
  aws backup put-backup-vault-lock-configuration --region eu-west-1 --backup-vault-name cmms-dr-vault \
    --min-retention-days 7 --max-retention-days 400
  aws backup describe-backup-vault --region eu-west-1 --backup-vault-name cmms-dr-vault --query "[Locked,MinRetentionDays,MaxRetentionDays]"
  ```
  The second command must print `true`, `7` and `400`. If the lock itself was wrong, fix `infra/aws/dr.yml` and re-run
  `setup.sh` instead (a deliberate step: the retention is fixed from the first deploy, so do not edit it casually).
- **A London recovery point.** Only the root user can delete one (the vault's access policy). Sign in as root.
- **Object Lock on the Ireland buckets** (`cmms-dr-files-<account>`, `cmms-dr-backups-<account>`). Delete a locked version with
  the bypass flag:
  ```bash
  aws s3api delete-object --region eu-west-1 --bucket cmms-dr-files-$ACCOUNT --key "<key>" --version-id "<VersionId>" --bypass-governance-retention
  ```
  The default retention can be changed with `aws s3api put-object-lock-configuration`. Object Lock stays on the bucket; only
  retention moves.
- **The trail bucket** `cmms-trail-<account>` works the same way (governance retention, bypass flag).

Write down what you lifted and why. Compliance mode, which nobody can lift, is not used.

## 7. When a deploy fails

Every stack is deployed through a change set that is printed in the run's log before it is applied, and CloudFormation rolls a
failed update back by itself (unless the rollback gets stuck: below). The run's log lists the failed events and their reasons.
The workflow waits up to 3 hours for each stack, printing its status every 5 minutes. If a stack is still busy after that, the
run fails with "is still ... after 180 minutes": nothing is wrong yet, CloudFormation carries on by itself; watch the stack in
the CloudFormation console and run the workflow again once it has finished.

**A stack stuck in `UPDATE_ROLLBACK_FAILED` (`cmms-app` or `cmms-edge`).** Rolling back sometimes needs to remove the
permissions boundary from a role that had none before 0.29.0 (the app's two task roles). The guard refuses that, so the rollback
cannot finish. The run says so and prints the exact stack and resources. Two ways out, the same thing:

1. **Actions, Deploy to AWS, Run workflow**, branch `main`: set `continue_rollback_stack` to the stack (`cmms-app` or
   `cmms-edge`) and `resources_to_skip` to the logical resource ids printed in the failed run, comma-separated
   (for the roles: `TaskRole,TaskExecutionRole`). It runs *continue update rollback* and deploys nothing.
2. Or in CloudShell, the command the failed run printed:
   ```bash
   aws cloudformation continue-update-rollback --region <region> --stack-name cmms-app \
     --role-arn arn:aws:iam::<account>:role/cmms-cfn-exec-<region> --resources-to-skip TaskRole TaskExecutionRole
   ```
   (`cmms-edge` is in `us-east-1`; the execution role is the one of the app's region.)

The skipped role simply keeps its boundary. When the stack reads `UPDATE_ROLLBACK_COMPLETE`, fix the cause the log named and
run **Deploy to AWS** again with `continue_rollback_stack` back on `none`.

The recovery stack `cmms-dr` is not deployed by the workflow and the pipeline may not touch it, so it never gets stuck there. If
`setup.sh` leaves it in a failed state, a console administrator handles it in the CloudFormation console (Ireland), as for any
stack, then re-runs `setup.sh`.

**The load balancer switch.** 0.29.0 replaces the public load balancer with an internal one and points CloudFront at it through
a VPC origin, in one deploy. Expect **up to about 20 minutes of errors** (CloudFront switches first, and each edge answers 503
until the app's new task is healthy behind the new load balancer); pick a quiet hour (section 10, step 1). If the deploy fails, CloudFormation rolls back by itself and the public load balancer is back; that needs nothing
from you. If the deploy succeeds but the site misbehaves, do not re-run an old 0.28.x commit: its template would take the
permissions boundary off the app's roles, which the guard refuses, and leave the stack stuck. Deploy the last good 0.29.x commit
instead, or have a developer fix forward (to go back to a public load balancer the template has to change, keeping the boundary).
There is no do-it-yourself revert to 0.28.x: once 0.29.0 has been applied, the boundary on the app's roles cannot be removed by the
pipeline, and an older template tries to remove it.

**A failed first deployment of `cmms-edge`** (ROLLBACK_COMPLETE) is removed and started again by the workflow. **`cmms-dr`**'s
first creation is `setup.sh`'s: if it fails, CloudFormation removes the key, vault and buckets it had just made (they are empty
then; once created they are kept even when the stack is deleted), and the next `setup.sh` run removes the failed stack and
creates it again. **`cmms-app`** in ROLLBACK_COMPLETE after a failed
first deployment is removed and started again by the workflow; its fixed-name backup bucket, vault and option group go with it
because they were new in that deploy.

**An unused option group.** After a rolled-back deploy or a change of `CMMS_DB_MAJOR_ENGINE_VERSION`, an RDS option group (name
starts with `cmms-app-optiongroup`) can be left over. It is harmless and costs nothing. To remove it: RDS, *Option groups*,
select it, *Delete*, or `aws rds delete-option-group --region <region> --option-group-name <name>`. RDS refuses while an
instance or a snapshot still uses it; then leave it.

**The setup stack (`cmms-github`) failed on its first run** and shows `ROLLBACK_COMPLETE`: delete the stack in CloudFormation and
run `setup.sh` again. If CloudTrail had already delivered logs into `cmms-trail-<account>` before the failure, that bucket is
not empty and is locked, so it stays behind and the retry fails on its name. A console administrator removes it (delete the object
versions with `--bypass-governance-retention`, then delete the bucket), or creates a multi-region trail by hand, which makes
`setup.sh` skip creating its own.

**Teardown, then `setup.sh` again in the same region.** The trail bucket `cmms-trail-<account>` is kept when the stack is deleted
(it holds the logs). A second `setup.sh` then fails on that name. Either a console administrator removes the old bucket as above,
or creates the trail by hand and lets `setup.sh` find it.

**`CreateTrail` is `false`** when the account already had a multi-region trail that was logging. CMX then uses that trail and the
guard still stops the pipeline from changing **any** trail in the account (stop, update, delete, event selectors). It does **not**
protect the **bucket** that trail writes to: that bucket belongs to whoever set it up, and CMX's guard only covers
`cmms-trail-<account>`. Check that bucket's protection yourself (versioning, Object Lock, who can delete in it).

## 8. One-time steps after the first deploy

1. **Copy the existing files to Ireland.** Replication copies only files uploaded after it was switched on. Files already in the
   bucket need one **S3 Batch Replication** job, run once by a console administrator: S3, the files bucket (output `FilesBucketName`),
   *Management*, *Replication rules*, the rule `to-ireland`, then the option to replicate existing objects (create the batch
   job; let the console make its role). It copies every current object once. Check that the count in `cmms-dr-files-<account>`
   matches afterwards.
2. **Confirm the WAF metric names.** The `cmms-waf-blocking` alarm only fires if the firewall's metric has exactly the dimensions
   it looks for. Run:
   ```bash
   aws cloudwatch list-metrics --region us-east-1 --namespace AWS/WAFV2 --dimensions Name=WebACL,Value=cmms-edge-webacl
   ```
   It should list `WebACL` and `Rule` only. If a `Region` dimension appears, the alarm would never fire: tell a developer.
3. **Watch the app task's memory.** GuardDuty's runtime agent starts inside the app's task, which has 512 CPU units and 1,024 MB.
   After the first day, open CloudWatch, *ECS*, the service's `MemoryUtilization`. Steady use under about 80% is fine. If it
   is near the top, ask for more memory in `infra/aws/cmms.yml` (`Memory: "2048"`).
4. **See the first copies arrive.** After the first 01:00 UTC: a recovery point in `cmms-dr-vault` (Ireland); after the first
   Sunday 02:00 UTC: `native/cmms-<date>.bak` in both export buckets; with `replication`, the Ireland automated backup with a
   `LatestTime` within about 15 minutes (section 4.2), or on the fallback an hourly copy no older than 2 hours.
5. **Test the inbox once.** Section 9, step 1.

## 9. The quarterly rehearsal

Every three months, with the date and result written in the table below. It takes about two hours. The point is to find out
that a restore works before the day you need it.

1. **Alarms reach a person.** Set one alarm into the alarm state on purpose and check the e-mail arrives, in both regions:
   ```bash
   aws cloudwatch set-alarm-state --region <region> --alarm-name cmms-app-site-errors --state-value ALARM --state-reason "rehearsal"
   aws cloudwatch set-alarm-state --region us-east-1 --alarm-name cmms-waf-blocking --state-value ALARM --state-reason "rehearsal"
   ```
   Both alarms return to normal by themselves on the next check. Also check `aws sns list-subscriptions-by-topic --region <region> --topic-arn <arn>` for each topic (`us-east-1` for `cmms-edge-alerts`)
   shows no `PendingConfirmation`.
2. **The Ireland vault is current.** The newest recovery point in `cmms-dr-vault` is less than a day and a half old and the
   vault is locked:
   ```bash
   aws backup list-recovery-points-by-backup-vault --region eu-west-1 --backup-vault-name cmms-dr-vault \
     --query "sort_by(RecoveryPoints,&CreationDate)[-1].[CreationDate,Status]"
   aws backup describe-backup-vault --region eu-west-1 --backup-vault-name cmms-dr-vault --query "[Locked,MinRetentionDays,MaxRetentionDays]"
   ```
3. **Restore from Ireland.** Restore the newest Ireland recovery point (or the replicated backup) into a temporary instance
   (section 4.4 or 4.2). Time it from the start: this is your real RTO. When it shows *available*, delete the temporary instance
   in the RDS console (it is yours; the live database is not involved). Do the same for a London point-in-time restore
   (section 4.1) at least once a year.
4. **A file, both ways.** Delete a test file in the app, undelete it from the London bucket (4.6). Restore one file from the
   Ireland bucket.
5. **The export.** Download the latest `.bak` from London and from Ireland (4.7); check the sizes are similar and not zero.
   Once a year restore one into a SQL Server and open it.
6. **The restore test e-mail.** Find the last three monthly restore test e-mails; all `COMPLETED`.
7. **The firewall.** Look at *Sampled requests* and the counts per rule. In `block` mode check nothing legitimate is caught.
8. **GuardDuty and CloudTrail.** Open any findings. Check that the trail is logging and that files from this week are in
   `cmms-trail-<account>` (or in your own trail's bucket if `CreateTrail` is `false`).
9. **Size and cost.** Read the last value of the database size measurement against the 10 GB cap and the month's AWS bill
   against the $30 to $50 this release adds.
10. **The master key replica.** In Ireland the master-key secret exists as a replica (Secrets Manager, region `eu-west-1`) and its
    status is *In sync*; `CMMS_MASTER_KEY_SECRET_ARN` is set only after a rebuild (the command in [section 5](#5-rebuild-in-ireland),
    step 4, finds the secret). Never print the secret's value.
    **Rebuild in Ireland, on paper once a year.** Read section 5 (step 4 especially) against the current templates and fix this
    page where it has drifted.
11. **The lock decision.** After a quarter of clean runs, decide whether to stay in governance mode or move to compliance mode.
    Compliance mode cannot be undone; write the decision down either way.

| Date | Who | Restore from Ireland took | Problems | Fixed |
|---|---|---|---|---|
| | | | | |

## 10. What you do, in order

The checklist behind a release of 0.29.0. Detail is in [DEPLOY_AWS.md](DEPLOY_AWS.md).

1. Pick a **quiet hour** for the deploy (up to about 20 minutes of errors while the load balancer switches). **Avoid two
   windows**: not between **00:00 and 02:00 UTC** (the first daily snapshot goes into the new London vault from 01:00 UTC; the
   first deploy takes about 40 minutes and a rollback adds up to about 40 more, so start well before midnight, such as 22:30 UTC) and not on a **Sunday after 02:00 UTC** (the app starts the weekly export into the new
   export bucket as soon as the new version runs). A failed first deploy removes its new vault and export bucket only while
   they are empty; with something in them the rollback cannot finish and a console administrator has to empty them first.
   (With `CMMS_IRELAND_DB_COPY` = `hourly-snapshots` a snapshot lands every hour, so no window is safe: if such a first deploy
   fails after its first hourly snapshot, expect that console administrator step.)
2. **Re-run `setup.sh`** in CloudShell, in the app's region (London). It also creates the recovery stack `cmms-dr` in Ireland.
   The first deploy after merging stops with "Re-run deploy/aws/setup.sh in CloudShell" until you do. Later, a change to
   `infra/aws/dr.yml` (or `deploy/aws/bootstrap.yml`) also needs `setup.sh` again; the deploy workflow never applies it.
3. In GitHub, set **`CMMS_ALERT_EMAIL`** (required). Check whether GuardDuty is already on in London and N. Virginia (set
   `CMMS_CREATE_GUARDDUTY_LONDON` or `CMMS_CREATE_GUARDDUTY_US_EAST` to `false` where a detector already exists), and
   `CMMS_DB_MAJOR_ENGINE_VERSION` against the live database. Leave the firewall on `count` and e-mail confirmation off.
4. **Run the workflow.** Then confirm **both** subscription e-mails (London and N. Virginia).
5. Do the [one-time steps](#8-one-time-steps-after-the-first-deploy) (Batch Replication, metric check, memory).
6. After a day or two, if no real users were caught, set **`CMMS_WAF_MODE` to `block`** and re-run.
7. Once **SES has production access**, set `CMMS_REQUIRE_EMAIL_CONFIRMATION` to `true` and re-run.
8. Put the first rehearsal on the calendar, three months out.

## 11. Deleting a client (0.29.4)

A CWorks owner can delete a suspended client from the console ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#delete-a-client)). This is what
that does to the layers above.

**Erased by a background job (London):** from 0.29.7 the delete answers at once and a worker finishes it in small batches: every
record of the organization in the live database, then every file of its folders in the files bucket (attachments, logo, imports
and its export zips) and its 4CSQL backup in the imports bucket. Its people's sessions end when the delete starts. A restart
resumes the job, and the deletion record is written when it ends. The dates below count from the day it ends. This cannot be
undone from the app.

**Expires on its own:**

| Where | Until it is gone |
|---|---|
| Database copies (RDS automated backups, the daily and monthly snapshots in the London and Ireland vaults, the weekly native `.bak` exports) | About **12 months**: the longest copy is the monthly snapshot. The console counts 365 days (`Operator:DatabaseBackupDays`) and shows the date on the deletion record. A restore from a copy older than the deletion brings the organization back. |
| London file versions (the bucket keeps old versions) | **90 days**. |

**Export copies.** A client's data export zip is stored in its own folder of the files bucket and replicated to Ireland like every other
file. From 0.30.0 each zip is tagged `cmx-kind=export` when it is uploaded, and the Ireland files bucket has the lifecycle rule
`expire-export-copies-after-30-days` (in `infra/aws/dr.yml`): the copy is hidden at 30 days, and its locked version goes when its 35-day
Object Lock ends, so an export copy is gone from Ireland **within 35 days (about five weeks)**. It no longer waits for the client's
deletion or the Ireland purge. Say "within 35 days (about five weeks)", never "30 days", to clients. The rule goes live when
`deploy/aws/setup.sh` is run once after 0.30.0 is live ([section 14](#14-the-master-key-and-the-key-ring-0300)); until then export copies
still stay in Ireland until the purge. Each organization can prepare **one copy every 24 hours** (a copy that failed does not count),
and from 0.30.0 it can also have one made on the 1st of every month ([CLIENT_SECURITY.md](CLIENT_SECURITY.md#monthly-copies-of-your-data)). The
export still holds all attachments, so the monthly copies of a big client are big: they are the reason for the rule.

**Manual: the Ireland file copies.** The recovery bucket in Ireland has Object Lock, and deletions in London are not copied there, so
the deleted client's files stay in Ireland until the AWS administrator runs `deploy/aws/dr-purge-org.sh <organization-id>` in
CloudShell. It does a dry run unless given `--yes`, and removes London's old versions too with `--also-london`. Mark the purge
done on the deletion record afterwards: that is what turns the client's **deletion certificate** from provisional to final (it also needs that no file was left behind; [CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#the-deletion-certificate)). Do the first real run as a dry run on a throwaway organization. Details in
[CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#the-ireland-purge).

**What is kept:** the deletion record (name, dates, counts, who deleted it, no client records) and the operator log, which can
mention the full names of client administrators.

## 12. The client console and the app share an origin

The console (`/operator`) and the client app are served from one address. The same-origin check on changes (a request that did not
come from the app's own pages is refused) blocks **other websites**, not script running inside the app itself. That protection
rests on the content security policy's `script-src 'self'` and on the app serving **no active content that users upload** from its
own origin (uploads download with a stricter policy and never run as pages). Do not loosen the policy or serve user files inline.

### Known hardening still to do

The three items listed here in 0.29.4 were closed in 0.30.0: recovery codes are keyed hashes, the data-protection key ring is
encrypted with a key outside the database, and queued link e-mails no longer keep their link ([section 14](#14-the-master-key-and-the-key-ring-0300)).
What is left:

- The old plain keys stay in a database until about a month after 0.30.0 starts, and operators' recovery codes made before 0.30.0 stay
  in the old format until each operator makes new ones. Database copies made before then still hold them.
- The console's own sign-in is as in 0.29.4: no passkeys, and no "remember this device".

## 13. Room in the database and the 4CSQL import (0.29.7)

The live database is SQL Server **Express**, which stops writing at **10 GB** per database. Three things now sit in front of that
cap, from the earliest to the last:

| Guard | Where | What it does |
|---|---|---|
| `Import:DatabaseLimitMb` = **9,216 MB (9 GB)** | the console, when an import is queued, and again when the import machine starts | A 4CSQL import is **refused before it writes anything** when the database's data size now plus the size its check measured would pass the limit: "This import needs about 0.5 GB; the database has 0.3 GB left under its limit." |
| The 7 GB alarm `cmms-app-database-size` | CloudWatch, from the app's daily size line | An e-mail to `CMMS_ALERT_EMAIL` when the daily measurement reaches 7,168 MB ([alarms](#3-alarms-and-e-mails)). It watches growth of every kind, not only imports. |
| Express's own **10 GB** cap | SQL Server | Writes fail. Do not reach it. |

The limit counts data in use (the pages SQL Server holds data in), not the files' allocated size: free space inside a file is
reused before the file grows. It is a setting, not a constant in the code ([DEPLOY_AWS.md](DEPLOY_AWS.md#import-settings)),
and it should always stay under 10 GB with room for the other clients' growth and the log.

**Page compression (0.29.7).** The migration `ClientDataImport` rebuilds the eight biggest history tables, and every index on
them, with page compression: `WorkOrders`, `AuditEntries`, `WorkOrderStatusChanges`, `WorkOrderTasks`, `WorkOrderLabor`,
`WorkOrderAssets`, `WorkRequests` and `StockTransactions`. Express can only rebuild offline, and all eight run in one transaction
at the new version's start, so each table stays locked until the whole migration commits: **the app pauses for the migration's
length**, for reading too (seconds on today's data). On AWS the new version must answer its health check within the service's
300-second grace period, so that, not the 30-minute command timeout (`Database:MigrationTimeoutMinutes`), is the real limit; size
the eight tables before deploying ([DEPLOY_AWS.md](DEPLOY_AWS.md#before-deploying-0297-size-the-eight-tables)). **A later migration that rebuilds one of these tables must keep the compression**:
a rebuild that forgets it would quietly make the table big again. A test (`Big_tables_are_page_compressed`) fails when one of the
eight is not `PAGE` compressed, so a developer sees it in CI. The 4CSQL importer also writes **one activity-log line per import**
instead of one per record.

**The real figure.** Measured on the Mac with the real backups (30 Nov 2026): one **MEG-size client takes about 0.98 GB** of the
database (978 MB measured by the check; 922 MB was the real growth), EGA about 0.1 GB and KandilGlass about 0.09 GB. The design
had hoped for about 0.5 GB for MEG; compression and the single activity line saved only about 11 % of the uncompressed 1.1 GB.
**Plan with 1 GB per MEG-size client.** With the 9 GB limit, that leaves room for about **8 MEG-size clients** on top of today's
data. **Plan the move to a paid SQL Server edition (restore a snapshot into a bigger instance, as in the 7 GB alarm's advice)
before the database gets near that, not at the limit.** Smaller clients take far less.

**What stays out of the database.** A client's 4CSQL backup is in the imports bucket, never in the database, never copied to
Ireland, deleted after 7 days. The restored copy of it lives only inside the import machine's own SQL Server and goes with the
task.

## 14. The master key and the key ring (0.30.0)

**What it is.** One long random value, the **master key**, lives in AWS Secrets Manager (a secret whose description is "CMX master key
(cmms-app)"; logical name `SecurityKeySecret` in `infra/aws/cmms.yml`). The app reads it as the setting `Security:MasterKey`, from
the task's secrets, never from a plain environment variable. Two keys are derived from it (HKDF-SHA-256, each with its own label):

| Derived key | Protects |
|---|---|
| Recovery-code key | The client people's and the console operators' recovery codes, stored only as keyed hashes (HMAC-SHA-256) |
| Key-ring key | The ASP.NET data-protection key ring in the database (table `DataProtectionKeys`), which in turn protects the authenticator secrets of client people and operators and the one-time link tokens kept on queued e-mails |

There is no separate `Security:KeyRingKey` or `Security:HashKey`. The master key must be at least 32 characters, or the app does not
start and says so.

**It is created and replicated for you.** The app stack generates it once (64 characters), keeps it when the stack is removed or
replaced (`Retain`), and replicates it to Ireland (`eu-west-1`). The task and the execution role may read it. Its value is never in a log, an
output or this documentation; do not open it without a reason.

**What losing it means.** Without the master key every second step of every client and operator stops working: recovery codes cannot
be checked, authenticator secrets cannot be read, and so on. The data itself is not lost. This is why a rebuild in Ireland promotes the
replica ([section 5](#5-rebuild-in-ireland), step 4) and why the rehearsal checks it ([section 9](#9-the-quarterly-rehearsal), item 10).
**Changing** the key does the same: do not rotate it. If it must change, every person makes new recovery codes and sets up the
authenticator app again.

**Turning it on later (deployments outside AWS).** With no master key, the app starts, warns in its log outside development, and
keys recovery codes from a fixed constant, which protects nothing; the key ring stays unencrypted. Setting a master key later is
supported, with two consequences. Client recovery codes made **before** it was set stop verifying (they were keyed with the constant), so
those people make new ones (they can still sign in with the authenticator app). The key ring is encrypted from then on, as below.

**The key ring, step by step.** Keys already in the database stay readable. When 0.30.0 first starts with a master key:

1. The app makes **one encrypted key** that becomes the default **two days later**, so an older version still answering, a rollback
   or a second task starting at the same moment sees nothing change.
2. Once an encrypted key has been the default for **30 days**, at the next start the app protects every stored authenticator secret
   and queued link token again under it, and **revokes the plain keys**. If any value cannot be read or saved, nothing is revoked and
   the app logs a warning with the count (never the values).

Until step 2, a copy of the database still holds the old plain keys: the benefit of the key ring is complete about a month after
the release, and backups made before then keep the old keys until they expire.

**Operators.** Operators whose recovery codes are in the old format see a banner in the console ("Your recovery codes use an old format")
and press **Make new recovery codes**, with a current authenticator code. Old-format codes keep working for sign-in until then
([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#renewing-recovery-codes)).

**Link e-mails.** Invitations, password resets, sign-up confirmations and the console's setup links are stored with a placeholder and
the token **encrypted** in a separate column. The sender fills it in when it sends and erases it once the e-mail is sent or given up.
The 0.30.0 migration blanks the text of link e-mails already sent or failed, since the link in them is a key (pending ones are left to be sent). Strangers can trigger three kinds (forgot
password, resend confirmation, sign-up); each organization may queue **50 a day** of them (`Mail:LinkEmailsPerOrgPerDay`), beyond
which nothing is queued, the visitor still sees "ok", and the `cmms-app-link-email-cap-reached` alarm fires. A person gets one
Forgot-password link per 5 minutes. Invitations from an administrator or the console are not capped.

**One-time step after 0.30.0 is live: run `setup.sh`.** The Ireland rule that expires export copies (`expire-export-copies-after-30-days`
in `infra/aws/dr.yml`) is part of the recovery stack, which the pipeline may not change. In CloudShell, in the app's region, run
`bash setup.sh` once, after reading the change set it prints. It changes only that rule. Until it runs, Ireland keeps export copies as before
(the deploy workflow prints a warning that `dr.yml` differs). `deploy/aws/bootstrap.yml` needs **no change** in 0.30.0: the deploy role
already creates and replicates secrets, and nothing needs the bootstrap step again.

**Verification codes in links.** The public verify page takes its code in the address (`/trust/verify?code=…`). No CloudFront or load
balancer access logs are configured in `infra/aws/cmms.yml`, and the app logs request lines only at warning level, so the code is not
written to those logs; the web firewall's sampled requests (N. Virginia) can show a code for a short time. That is acceptable: a code only confirms a summary
(an organization's name, a date, a count, a fingerprint); it opens nothing. The page is rate-limited per address (30 tries in 15 minutes)
and its answers are never cached.

**Deploy at a quiet hour.** The 0.30.0 database change adds tables and columns, and rebuilds nothing large. The app pauses only for the
length of the migration. A local database that applied an older, unreleased `ClientSecurity030` migration needs that row removed from
`__EFMigrationsHistory` and its tables dropped first (development machines only).

