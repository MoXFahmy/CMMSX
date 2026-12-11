# Deploying to AWS

The cloud edition runs as one container on **Amazon ECS (Fargate)**, with **RDS for SQL Server** for data and **S3** for
attachments. **CloudFront** serves the app over HTTPS, with a load balancer in between. GitHub Actions builds and deploys
it: once set up, every change pushed to `main` that passes the tests goes live automatically, and you can also deploy on
demand from the Actions tab.

No AWS access keys are stored anywhere. GitHub signs in with a short-lived token that only this repository's `main`
branch can obtain. The app reads its database password from Secrets Manager and reaches S3 through its own IAM role.

Everything is created in **its own VPC and CloudFormation stacks**. Your existing instances, VPCs and databases are not
touched, and deleting the stacks removes only what they created.

## What gets created

In the region you choose:

| Resource | Purpose | Approx. cost / month* |
|---|---|---|
| ECS Fargate service, 1 task (0.5 vCPU, 1 GB) | Web app + API | ~$18 |
| Application Load Balancer (internal, no public address) | Routes CloudFront traffic to the app; CloudFront reaches it through a VPC origin, nobody else can | ~$18 |
| RDS for SQL Server **Express**, db.t3.micro, 20 GB, encrypted | All data; 35 days of point-in-time restore | ~$15–25 |
| Public IPv4 address (the app task) | Charged by AWS per address | ~$4 |
| CloudFront distribution | HTTPS address `https://dxxxxxxxx.cloudfront.net` | ~$1 at test volumes |
| S3 bucket | Attachments; deleted or replaced files kept 90 days | < $1 |
| S3 imports bucket, and the 4CSQL import machine (a Fargate task, 2 vCPU, 8 GB, started per job; 0.29.7) | Clients' 4CSQL backups for 7 days; the machine only exists while a check or import runs | < $1, plus about $0.13 an hour of a run |
| ECR repository, CloudWatch logs (90 days), Secrets Manager secret | Images, logs, database login | ~$2 |
| VPC with 2 public + 2 private subnets (the private ones hold the load balancer), IAM roles | Network and permissions | free |

\* US East list prices; other regions are slightly higher. Roughly **$60–75 a month** for the above. New AWS accounts may
have free-tier credits that cover part of this. Deleting the stacks stops the charges (see the end of this page).

From 0.29.0 two more stacks and some account-wide services are added (see *Security and backups* below), about **$30–50 a
month** more. The parts add up to about $25–45 at today's database size: the web firewall (~$12), GuardDuty (~$3–10), snapshots
and copies in a second region (~$3–8), the continuous database copy (~$2–5), file and export replication, with a year of
replaced file versions kept in Ireland (~$1–3), the replication metrics behind the two "copy to Ireland failed" alarms (~$3: S3
bills them as CloudWatch custom metrics, four per replication rule), CloudTrail and the other alarms (~$1–4). The headline
leaves room for growth and data transfer. VPC origins, private subnets, Object Lock and the e-mail topics cost nothing. The
restore test costs well under $1 a month. All in, expect **about $90–125 a month**.

SQL Server Express is free to license and supports databases up to 10 GB, which is plenty for evaluation. For production,
see the checklist at the end.

## Before you start

- Administrator access to the AWS account (the setup creates IAM roles).
- Choose the region, e.g. `me-central-1` (UAE), `me-south-1` (Bahrain), `eu-central-1` (Frankfurt) or `us-east-1`.
- Admin access to this GitHub repository.

## 1. Connect AWS to GitHub (once, about 5 minutes)

1. Sign in to the AWS console and switch to your chosen region (menu at the top right).
2. Open **CloudShell** (the `>_` icon in the top bar).
3. Run:
   ```bash
   curl -fsSLO https://raw.githubusercontent.com/MoXFahmy/CMMSX/main/deploy/aws/setup.sh
   ```
   ```bash
   bash setup.sh
   ```

The script ([deploy/aws/setup.sh](../deploy/aws/setup.sh)) takes about 5 minutes because it creates two stacks: the Ireland
recovery stack `cmms-dr` (below) and the CloudFormation stack `cmms-github`
([deploy/aws/bootstrap.yml](../deploy/aws/bootstrap.yml)), containing:
- the GitHub sign-in (an OpenID Connect provider, or it reuses yours if the account already has one);
- a role that GitHub Actions may assume only from this repository's `main` branch. That role can push images and
  deploy the `cmms-app` and `cmms-edge` stacks, nothing else (it may read the recovery stack below, never change it);
- the `cmms` image repository;
- the role CloudFormation uses to create the app's resources;
- from 0.29.0: a permissions boundary that every role the app creates must carry, and a guard that stops the deploy pipeline
  from deleting backups, the locked copies in Ireland or the CloudTrail logs (see [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md));
- from 0.29.0: a bucket for the stacks' templates, and a CloudTrail trail (`cmms-trail`, every region, into a locked bucket)
  unless the account already has a multi-region trail that is logging, which is then used instead.

From 0.29.0 it also creates a second stack, **`cmms-dr`, in Ireland (`eu-west-1`)**, from
[infra/aws/dr.yml](../infra/aws/dr.yml): the locked backup vault, its encryption key and the two Object Lock buckets that hold
the copies of the database and the files. Only this script deploys it, as you, the account administrator; the deploy pipeline
can read it but never change it (that is what keeps the copies safe from a compromised pipeline). The script prints its outputs.

The same script can be run again at any time (it is the one-time re-run described under *Security and backups* below), and
it is the only way a change to `deploy/aws/bootstrap.yml` or `infra/aws/dr.yml` reaches AWS. At the end it prints two values.

## 2. Add the two values to GitHub

In GitHub open **Settings → Secrets and variables → Actions → Variables** and add each value as a **New repository
variable**:

| Name | Value |
|---|---|
| `AWS_REGION` | the region, e.g. `me-central-1` |
| `AWS_DEPLOY_ROLE_ARN` | `arn:aws:iam::<account>:role/cmms-github-deploy-<region>`, printed by the script |

These are identifiers, not secrets.

## 3. Deploy

Open **Actions → Deploy to AWS → Run workflow**, choose branch `main`, then **Run workflow**.

- It needs the repository variable `CMMS_ALERT_EMAIL` (the address that gets the alarms); without it the run stops at the first
  step and says so.
- The **first run takes 30–40 minutes**, most of it AWS creating the SQL Server database and the CloudFront distribution.
- Later runs take 5–10 minutes. The workflow waits up to 3 hours for the app's stack (AWS's own wait stops at 60 minutes),
  printing its status every 5 minutes; if it is still busy then, the run says so and CloudFormation carries on by itself.
- When it finishes, the run's summary page shows the web address (`https://dxxxxxxxx.cloudfront.net`). It is also the
  `Url` output of the `cmms-app` stack in the CloudFormation console.

## 4. First sign-in

1. Sign-up is closed (see below), so organizations are created from the client console. **While Amazon SES is in the sandbox,
   mail only reaches verified addresses**: verify the first operator's address in SES first (and, later, every new client
   administrator's address until production access is granted), or the setup link and the invitations fail
   ([Sending e-mail](#sending-e-mail)). Then use the setup link e-mailed to
   `CMMS_OPERATOR_BOOTSTRAP_EMAIL` ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md)), open `/operator`, and create the organization
   there. Its first administrator gets an invitation e-mail. (With `CMMS_ALLOW_REGISTRATION` = `true`, **Create an
   organization** on the sign-in page still works.)
2. To explore with data, use **Load sample data** on the dashboard (or under **Settings → Organization**). It adds
   three sites, about 230 assets and a year of work orders, PM, stock and purchasing history. Do this in a new, empty
   organization so the demo records don't mix with your own. On the smallest database it can take up to a minute.
3. Invite colleagues from **Settings → Users**.

### Public sign-up is closed

Since 0.29.4, nobody can create an organization from the sign-in page: CWorks creates every organization from the client
console ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md)). Set the repository variable `CMMS_OPERATOR_BOOTSTRAP_EMAIL` to your own address
before the deploy to get the first operator's setup link. To open sign-up again (for example for a demo), set
`CMMS_ALLOW_REGISTRATION` = `true` and run the workflow again.

## Settings

Repository variables read by the deployment workflow:

| Variable | Default | Meaning |
|---|---|---|
| `AWS_REGION`, `AWS_DEPLOY_ROLE_ARN` | — | From step 1. The workflow is skipped while these are missing. |
| `CMMS_ALLOW_REGISTRATION` | `false` | Let visitors create new organizations. Closed by default since 0.29.4. |
| `CMMS_OPERATOR_BOOTSTRAP_EMAIL` | empty | Address of the first client-console operator; needs e-mail on (see [CLIENT_CONSOLE.md](CLIENT_CONSOLE.md)) |
| `CMMS_OPERATOR_NOTIFY_EMAIL` | empty | Gets a copy of each client's subscription reminders (30, 14 and 7 days) |
| `CMMS_OPERATOR_ALLOWED_NETWORKS` | empty | Public address ranges (CIDR, comma-separated) allowed to reach the console's API; empty = any address |
| `CMMS_SECURITY_CONTACT` | empty | Trust page (0.30.0): where people report a security problem: an e-mail address, or a `mailto:`, `https://` or `tel:` link (anything else stops the deploy). Empty: the trust page says to contact CWorks and `/.well-known/security.txt` is not there. The deploy summary says only whether it is set |
| `CMMS_TRUST_PAGE_PUBLISHED` | `false` | `true` shows the public trust page at `/trust` and links to it from the sign-in and security pages; `false` shows only "coming soon". `/trust/verify` works either way. Set it only when the text has been approved |
| `CMMS_MASTER_KEY_SECRET_ARN` | empty | **Leave empty** except in a rebuild: the ARN of the promoted Ireland copy of the master key ([SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#5-rebuild-in-ireland), step 4). Empty = the app stack makes the key, once, and keeps it (0.30.0) |
| `CMMS_DB_INSTANCE_CLASS` | `db.t3.micro` | Database size, e.g. `db.t3.small` for more memory. Changing it restarts the database (a few minutes); data is kept. |
| `CMMS_MAIL_DOMAIN` | empty | Domain notification e-mails are sent from, e.g. `example.com` (see *Sending e-mail* below) |
| `CMMS_MAIL_FROM_ADDRESS` | empty | Address they are sent from, on that domain, e.g. `notifications@example.com` |
| `CMMS_MAIL_ALLOWED_ORGS` | empty | Organizations allowed to send e-mail while sign-up is open: short names, comma-separated (`*` = all). With sign-up closed (the default), leave it empty or set `*`: a list would stop ordinary notification e-mails for console-created clients (invitations, resets and reminders are system e-mails and still go out) |
| `CMMS_DOMAIN` | empty | The app's own web address, e.g. `cmms.example.com` (see *Own domain* below) |
| `CMMS_DOMAIN_CERTIFICATE_ARN` | empty | ARN of the ACM certificate for `CMMS_DOMAIN` (and every name in `CMMS_EXTRA_DOMAINS`), requested in **us-east-1** |
| `CMMS_EXTRA_DOMAINS` | empty | Other addresses that open the same app, comma-separated without spaces, e.g. an earlier `CMMS_DOMAIN` that old QR labels and bookmarks use. Only with `CMMS_DOMAIN`; the certificate must cover them (see *Own domain* below) |
| `CMMS_PUSH_SECRET_ARN` | empty | ARN of the Secrets Manager secret holding the Firebase key, for push notifications to the Android app (see *Push notifications* below) |
| `CMMS_ALERT_EMAIL` | none, **required** | Address that receives alarms, backup failures, restore test results and GuardDuty findings (see *Security and backups* below) |
| `CMMS_WAF_MODE` | `count` | `count` = the web firewall only records what it would block; `block` = it blocks. Move to `block` after a day or two |
| `CMMS_REQUIRE_EMAIL_CONFIRMATION` | `false` | New organizations must confirm their owner's e-mail address before use. Set `true` only once SES has production access |
| `CMMS_CREATE_GUARDDUTY_LONDON` | `true` | Create the GuardDuty detector in the app's region. `false` where the account already has one |
| `CMMS_CREATE_GUARDDUTY_US_EAST` | `true` | Create the GuardDuty detector in N. Virginia. `false` where the account already has one |
| `CMMS_DB_MAJOR_ENGINE_VERSION` | `16.00` | Major version of the live SQL Server engine; must match the database (see below) |
| `CMMS_IRELAND_DB_COPY` | `replication` | How the database reaches Ireland: `replication` (RDS cross-Region automated backups) or `hourly-snapshots` (the fallback, hourly copy kept 7 days) |
| `CMMS_LEGACY_VPC_ID` | empty | VPC of a client's 4CSQL database server, for the nightly shadow sync (see *4CSQL shadow sync* below). All four `CMMS_LEGACY_*` variables or none |
| `CMMS_LEGACY_VPC_CIDR` | empty | That VPC's address range, e.g. `172.31.0.0/16` (must not overlap the app's `10.60.0.0/16`) |
| `CMMS_LEGACY_ROUTE_TABLE_ID` | empty | Route table of the subnet the 4CSQL server is in; it gets the route back to the app's network |
| `CMMS_LEGACY_SQL_SG_ID` | empty | Security group of the 4CSQL server; it gets one inbound rule: port 1433 from the import machine |

## Security and backups (0.29.0)

Release 0.29.0 adds a web firewall, an internal load balancer, locked backup copies in a second region, CloudTrail, GuardDuty and
alarms. What they do, what each alarm means and how to restore are in [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md). This
section is what you do to turn it on.

### Four stacks

| Stack | Region | Holds |
|---|---|---|
| `cmms-github` | the app's region | GitHub sign-in, image repository, the CloudFormation role, the permissions boundary and backup guard, the template bucket (`cmms-templates-<account>-<region>`), the CloudTrail trail and its bucket. Created by you with `setup.sh`. |
| `cmms-dr` (new) | `eu-west-1` (Ireland) | The locked backup vault, its encryption key and the two Object Lock buckets for file and database-export copies. Created and updated by you with `setup.sh`, never by the workflow. |
| `cmms-edge` (new) | `us-east-1` (N. Virginia) | The web firewall (CloudFront's firewall must live here), its two alarms (blocked requests, and from 0.29.1 CloudFront 5xx errors) and e-mail topic, the GuardDuty detector for that region |
| `cmms-app` | the app's region | The app, database, files, backup plan, alarms, GuardDuty, and the new load balancer and CloudFront connection |

The workflow reads `cmms-dr`'s outputs, deploys `cmms-edge`, then `cmms-app`, and passes the ids between them. The app's
template is larger than CloudFormation takes in one piece, so the workflow uploads it to the template bucket first.

**A change to `infra/aws/dr.yml` is never deployed by the workflow: re-run `setup.sh`.** The pipeline is not allowed to change
anything in the recovery stack (not even a lifecycle rule or a policy), so that a compromised pipeline cannot reach the copies.
The workflow compares the file with what is deployed and prints a warning when they differ; the deploy itself goes on.

### Upgrading an existing deployment to 0.29.0 (once)

1. **Pick a quiet hour.** The deploy replaces the public load balancer with an internal one and points CloudFront at it. Expect
   **up to about 20 minutes of errors** (503): CloudFront switches to the new load balancer first, and each edge answers 503
   until the app's new task is healthy behind it. Nothing happens to the database. **Avoid two windows**, so that a failed
   first deploy can still remove its new, empty backup vault and export bucket when it rolls back: do not start between
   **00:00 and 02:00 UTC** (the daily snapshot into the new London vault starts at 01:00 UTC, the deploy takes about 40
   minutes, and a rollback adds its own time, up to about another 40 minutes; so a deploy that starts before 00:00 and fails
   late can still be rolling back at 01:00, which is why a start well before midnight, such as 22:30 UTC, is the safer choice), and not on a **Sunday after 02:00 UTC** (the app starts the weekly export into the new bucket as soon as the new
   version runs).
2. **Re-run `setup.sh`** in CloudShell, in the app's region, exactly as in step 1 above. It is safe to run again and changes only
   what 0.29.0 needs: it creates the recovery stack `cmms-dr` in Ireland (a few minutes), lets GitHub deploy `cmms-edge`, adds
   the boundary, the guard, the template bucket and the trail, and prints what it added. **Until you do this, the first deploy
   after merging stops at once with "Re-run deploy/aws/setup.sh in CloudShell"; nothing is changed, run it again afterwards.**
   If setup finds an existing multi-region CloudTrail trail that is logging, it uses that one and does not create another.
3. **Set the repository variables** (Settings, Secrets and variables, Actions, Variables):
   - `CMMS_ALERT_EMAIL`: required.
   - Check GuardDuty in the AWS console in both the app's region and N. Virginia. If a detector already exists in one of them
     (an account can have only one per region), set `CMMS_CREATE_GUARDDUTY_LONDON` or `CMMS_CREATE_GUARDDUTY_US_EAST` to
     `false` for that one, and switch on S3 protection and ECS Fargate runtime monitoring on the existing detector by hand.
   - Check `CMMS_DB_MAJOR_ENGINE_VERSION` against the live database: RDS console, *Databases*, the database whose name starts
     with `cmms-app`, *Configuration*, *Engine version*, e.g. `16.00.4175.1.v1`. The variable is the first two parts,
     `16.00` (SQL Server 2022, the default). If yours is `15.00`, set it, or the deploy fails because the native-backup option
     group does not match.
   - Leave `CMMS_WAF_MODE` on `count` and `CMMS_REQUIRE_EMAIL_CONFIRMATION` on `false` for now.
4. **Run the workflow** (Actions, Deploy to AWS, Run workflow). The run prints each stack's changes before applying them. The
   first run takes about 40 minutes: the VPC origin alone can take 15.
   - If it fails because RDS refuses cross-Region automated backups for this database edition, set `CMMS_IRELAND_DB_COPY` to
     `hourly-snapshots` and run again.
   - If the run ends "stuck in UPDATE_ROLLBACK_FAILED", follow *When a deploy fails* in
     [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#7-when-a-deploy-fails).
5. **Confirm the two subscription e-mails.** AWS sends a "Subscription Confirmation" e-mail to `CMMS_ALERT_EMAIL` for the London
   topic (`cmms-alerts`) and another for the N. Virginia topic (`cmms-edge-alerts`). Click *Confirm subscription* in each.
   Nothing reaches you until you do.
6. **Do the one-time steps** in [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#8-one-time-steps-after-the-first-deploy):
   copy the existing files to Ireland (S3 Batch Replication), check the firewall's metric names, watch the app task's memory.

### Move the web firewall to block

The firewall starts in `count`: it records what each rule would block and blocks nothing. After a day or two, in the N. Virginia
console open *WAF & Shield*, *Web ACLs*, `cmms-edge-webacl`, and look at the sampled requests and the counted requests per rule.
If real people (your own sign-ins, uploads, imports) were caught, tell a developer before going on. If only obvious junk was,
set `CMMS_WAF_MODE` to `block` and run the workflow again; no code changes. If blocking later catches real users, set it back to
`count` and run again.

### Turn on the e-mail check for new organizations

With `CMMS_REQUIRE_EMAIL_CONFIRMATION` on, a new organization's owner gets a link by e-mail and cannot use CMX until they click
it; organizations that never confirm are deleted after 7 days. This needs working e-mail to **strangers**, which the Amazon SES
sandbox does not allow. First check that SES has production access, in the app's region:

```bash
aws sesv2 get-account --region <region> --query ProductionAccessEnabled
```

`true` means go ahead (see *Sending e-mail* below if it is `false`). Then set `CMMS_REQUIRE_EMAIL_CONFIRMATION` to `true` and run
the workflow. Test with a new sign-up using an address you own. With it on while SES is still in the sandbox, people could
sign up, never get the e-mail, and lose their organization after 7 days: leave it off until production access is granted. If
e-mail is not set up at all (`CMMS_MAIL_DOMAIN` empty), the setting has no effect: the app logs a warning when it starts
(*"Auth:RequireEmailConfirmation is true, but this server cannot send e-mail"*) and lets new owners in without a link.

## Client security (0.30.0)

Release 0.30.0 adds two-step sign-in, allowed networks, sign-in alerts, session limits, access reviews, monthly copies, the deletion
certificate and a public trust page ([CLIENT_SECURITY.md](CLIENT_SECURITY.md)). Nothing changes for a client until its administrator
sets it up. What you do:

1. **Before the deploy, nothing new is needed.** The deploy creates the master key (a Secrets Manager secret replicated to Ireland),
   gives the app permission to tag export files, adds the alarms for the SES bounce and complaint rates and for the link-e-mail cap,
   and passes the visitor's country to the app (CloudFront's `CloudFront-Viewer-Country` header; no address is kept). Do not set
   `CMMS_MASTER_KEY_SECRET_ARN`. Pick a **quiet hour**, as for any release; the database change is small.
2. **`deploy/aws/bootstrap.yml` is unchanged in 0.30.0.** The CloudFormation deploy role already has what it needs to create and
   replicate the secret, so **no bootstrap step is needed**. The deploy workflow still warns when `infra/aws/dr.yml` differs from the
   deployed recovery stack.
3. **After 0.30.0 is live, run `setup.sh` once** in CloudShell, in the app's region (`bash setup.sh`), exactly as in
   [step 1](#1-connect-aws-to-github-once-about-5-minutes). It applies one change to the recovery stack `cmms-dr`: the lifecycle rule
   `expire-export-copies-after-30-days`, which makes the Ireland copies of export zips expire (hidden at 30 days, gone with their lock
   at about 35, so say "within 35 days (about five weeks)"). The pipeline may not change that stack, so this step is yours. Until it
   is run, export copies stay in Ireland as before.
4. **The trust page ships hidden.** Until you publish it, `/trust` says "This page is coming soon" and nothing links to it.
   `/trust/verify` and `/api/trust/info` work either way. To publish it:
   1. Read the page text (English and Arabic) and approve it. Have the Arabic read by a native speaker.
   2. Set **`CMMS_SECURITY_CONTACT`** to the address people report problems to, if you have one. Then the page shows it and
      `/.well-known/security.txt` appears (its expiry date is always a year ahead).
   3. Set **`CMMS_TRUST_PAGE_PUBLISHED`** to `true` and run the workflow again. The sign-in page and the security page now link to it.
   4. **Check the backups wording.** The trust page assumes `CMMS_IRELAND_DB_COPY` = `replication` (a continuous copy of the database
      in Ireland, about 15 minutes behind). If the live stack uses `hourly-snapshots`, change the Ireland line and the "about 15
      minutes" target in the page's text before publishing: an hourly copy is one to two hours old and has no point-in-time restore.
5. **Console operators renew their recovery codes** when the banner appears
   ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#renewing-recovery-codes)).
6. **About a month later** the old plain data-protection keys are revoked at the first app start after that (any deploy or restart), once everything is protected under the new
   key ([SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#14-the-master-key-and-the-key-ring-0300)). There is nothing to do; check the log
   for "Revoked … plain data-protection keys" or the warning that they were kept.
7. **Check the SES alarms** `cmms-app-ses-bounce-rate`, `cmms-app-ses-complaint-rate` and `cmms-app-link-email-cap-reached` exist, and
   that the alarm address got the usual subscription confirmation (it is the same topic as before).

A local database that applied an earlier, unreleased `ClientSecurity030` migration needs that row removed from
`__EFMigrationsHistory` and its tables dropped before it will start (development machines only).

## The 4CSQL import (0.29.7)

From 0.29.7 CWorks staff move a client's 4CSQL data in from the console ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#data-import),
[LEGACY_MIGRATION.md](LEGACY_MIGRATION.md#moving-a-client-from-the-console)). It needs no repository variable and no `setup.sh`
re-run: the `cmms-app` template creates what it needs, and the first deploy of 0.29.7 does. (Azure has no console import; use the
command-line importer there.)

### The imports bucket

`cmms-imports-<account>-<region>` (stack output `ImportsBucketName`), in the app's region:

- **Private and encrypted**, HTTPS only. **No copy to Ireland**, no versions, no logging of the files anywhere else.
- Every object is deleted **7 days after upload**, and an unfinished upload after **1 day**. It is kept if the stack is deleted
  (it empties itself) and removed only when the deploy that created it rolls back.
- **CORS:** `PUT` only, from the app's own address (`https://<CMMS_DOMAIN>` and each of `CMMS_EXTRA_DOMAINS` when set, and the
  `dxxxxxxxx.cloudfront.net` address), with `ETag` exposed. The browser sends each 100 MB part straight to S3 with a link the app signs, and reads the part's
  ETag from the answer; without the exposed header an upload cannot finish.
- The app's security policy lets the browser connect to this one bucket address (`Import:Bucket` is set), on every page: the
  console is reached by navigation inside the same app, which keeps the first page's policy, and the bucket accepts only signed
  requests.

### The import machine

One **Fargate task per check or import**, started by the app (`ecs:RunTask`) and gone when the job ends. Task definition
`<stack>-import` (`cmms-app-import`):

| | |
|---|---|
| Size | 2 vCPU, 8 GB, **60 GB** of temporary disk |
| Containers | `sql`: SQL Server 2022 **Express**, `mcr.microsoft.com/mssql/server:2022-CU28-ubuntu-22.04` (pinned at CU28, pulled from Microsoft's registry, memory capped at 3 GB; its `sa` password comes from a secret the stack generates). `importer`: the app's own image started as `legacy-import --job <id>`, so no second image is built. It waits for `sql` to be healthy. |
| Disk | One task volume, `/backup`, shared by both: the importer downloads the backup there and SQL Server restores from it. |
| User | The importer runs as **root** inside its own task, so it can write the file for SQL Server (uid 10001) to read. The container lives for one job and takes no inbound connection. |
| Network | A public IP (to pull the SQL Server image and reach S3), the security group `ImportMachineSecurityGroup` with **no inbound rules**, and the database's security group admits it on 1433. Its own SQL Server is reached only over the task's loopback address, unencrypted (`Encrypt=False`), inside the task. |
| Logs | The app's log group (`/ecs/cmms-app`), streams starting `import` (the importer) and `import-sql` (SQL Server). They carry job ids, stages, timings and counts, never connection strings, passwords, e-mail or IP addresses, record numbers or warnings (the 0.29.0 rule). |
| Cost | About **$0.13 an hour** while it runs. MEG's check and import took about 24 minutes together on the Mac, so a MEG move costs a few cents of compute. |

What each role may do:

| Role | May |
|---|---|
| The app's task role | Sign the browser's upload to the imports bucket and read, delete and finish or abort uploads there (`PutObject`, `GetObject`, `DeleteObject`, `AbortMultipartUpload`, `ListMultipartUploadParts`, and `ListBucket` so an expired backup reads as "not found"). `ecs:RunTask` for the import task definition only, on this cluster. `ecs:StopTask` and `ecs:DescribeTasks` on this cluster's tasks. `iam:PassRole` for the execution role and the machine's task role, to ECS tasks only. |
| The machine's task role (`ImportTaskRole`) | Read the backup: `s3:GetObject` and `s3:ListBucket` on the imports bucket. **Nothing else**: it never deletes (the app does, and the bucket empties itself). |
| The execution role | Shared with the app: pulls the images, writes logs, reads secrets, including the machine's SQL password. |

The permissions boundary in `bootstrap.yml` already allows all of this: **no manual AWS step**.

The machine reports through the `cmms` database's job record: it writes where it is every 30 seconds. The app marks a job failed
when the machine has not started after **15 minutes** ("The import machine didn't start. Try again."), has been silent for **10
minutes**, or has run more than **8 hours**.

### Import settings

None are repository variables. The template sets the ones that need a value; the rest have the defaults shown. To change a
default, a developer adds it to the environment of the app task (and, for those marked "app, machine", of `ImportTaskDefinition`
too) in `infra/aws/cmms.yml`; a setting on only one of them applies to that one only.

| Setting | Where | Value |
|---|---|---|
| `Import__Runner` | app | `Ecs` (start a task per job). Anything else means the local polling service. |
| `Import__Bucket` | app, machine | The imports bucket's name. |
| `Import__Cluster`, `Import__TaskDefinition`, `Import__Subnets`, `Import__SecurityGroup` | app | Where `RunTask` starts the machine. `Import__TaskDefinition` is the task definition's exact revision (its ARN), so during a later deploy the app still on the old version starts the machine of its own version, never a newer one against its older database. |
| `Storage__Region` | app, machine | The stack's region (the bucket's). |
| `Import__MachineSql`, `Import__MachineSqlPassword` | machine | The task's own SQL Server, and its password from the secret. |
| `Import__WorkDir`, `Import__SqlWorkDir` | machine | `/backup`, where the importer writes the backup and where SQL Server reads it. |
| `Import:DatabaseLimitMb` | app, machine | `9216`. The most data an import may take the database to ([SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#13-room-in-the-database-and-the-4csql-import-0297)). |
| `Import:NightStart`, `Import:NightEnd`, `Import:NightTimeZone`, `Import:LargeImportMb` | app, machine | `22:00`, `06:00`, `Africa/Cairo`, `200`: when large imports run. |
| `Import:MaxRunHours` | app | `8`. |
| `Database:MigrationTimeoutMinutes` | app | `30`. How long one command of the startup migration may run. The page compression of the eight history tables (below) runs there. On AWS the 300-second health-check grace period stops a slow start long before this (below), so this matters for a slow local start. |
| `Deletion:AutoRun`, `Deletion:PollMilliseconds` | app | `true`, `60000`. The background client deletion ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#delete-a-client)). Tests set `AutoRun` to false. |

The same release rebuilds eight history tables with **page compression** in its one database migration (`ClientDataImport`,
applied when the new version starts; it also adds the setup stage's and the import jobs' columns and tables). See
[SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#13-room-in-the-database-and-the-4csql-import-0297).

### Before deploying 0.29.7: size the eight tables

SQL Server Express rebuilds a table offline, and all eight rebuilds run in the migration's one transaction, so each table stays
locked until the whole migration commits. **The app pauses for the migration's length**: during the rolling deploy the old
version, still answering, cannot read or write those tables either (their locks block even reads). On today's data that is
seconds. The limit is not the 30-minute command timeout: the service gives a new task **300 seconds**
(`HealthCheckGracePeriodSeconds` in `infra/aws/cmms.yml`) to answer its health check, and the app answers only after the
migration. A migration still running then is stopped by ECS, rolled back, and the deploy fails.

1. **The quick bound.** In CloudWatch, *Logs Insights* on `/ecs/cmms-app`, run
   `fields @timestamp, @message | filter @message like /DatabaseSize/ | sort @timestamp desc | limit 1`. That figure (`mb=`) is the
   whole database's data. **Under about 1,000 MB, the eight tables are smaller still: deploy at any time.**
2. **Over that, size the eight tables.** The database takes connections only from inside the stack's network, so a developer runs
   this from there:
   ```sql
   EXEC sp_spaceused N'dbo.WorkOrders';             EXEC sp_spaceused N'dbo.AuditEntries';
   EXEC sp_spaceused N'dbo.WorkOrderStatusChanges'; EXEC sp_spaceused N'dbo.WorkOrderTasks';
   EXEC sp_spaceused N'dbo.WorkOrderLabor';         EXEC sp_spaceused N'dbo.WorkOrderAssets';
   EXEC sp_spaceused N'dbo.WorkRequests';           EXEC sp_spaceused N'dbo.StockTransactions';
   ```
   and adds up the `data` and `index_size` columns.
3. **If they total more than about 1 GB, plan a quiet hour**: a time nobody works (a weekday evening before 22:00 Cairo time, so
   no large 4CSQL import starts; in the console, no check or import waiting or running), tell the clients CMX pauses for a few
   minutes, and ask a developer first whether the 300-second grace period has to be raised for that deploy. Then start the deploy
   at that hour.

### First deploy of 0.29.7: the checklist

Do this once, before the first client's real move, with **throwaway clients** you delete afterwards. It is the part that could
not be tried on the Mac: the real AWS network, roles and disk. The three test backups (EGA, KandilGlass and MEG, from 4CSQL
6.108.1.1) are the ones the importer was proven on; ask a developer for the files.

1. **Write down the database size** first: the Data import section's "database: x of 9 GB" on any client, or the daily
   `DatabaseSize mb=` line in `/ecs/cmms-app`.
2. **EGA, by day.** Create a throwaway Trial client. Upload EGA's `.bak`, check it, import it (it is small, so it starts at once),
   see the banner as that client's administrator, press **Go live**, then suspend and **Delete without an export** ("rehearsal").
   Watch **Deleting…** finish.
3. **MEG, check by day, import at night.** Create another throwaway Trial client. Upload MEG's `.bak` (2.6 GB), check it by day, and
   queue the import: it waits for 22:00 Cairo time by itself. Next morning read the report and the times, then delete the client
   as above. Put the real run times in [LEGACY_MIGRATION.md](LEGACY_MIGRATION.md#results).
4. **Read the database size again** after the MEG import (about 1 GB more) and again after the delete. Compare with step 1.

While they run, check these, one at a time. Each is a way the first AWS run can fail that the Mac could not show:

- **The log rule.** Open the first `import-sql` log stream (CloudWatch, `/ecs/cmms-app`) and read it against the 0.29.0 rule: no
  connection strings, passwords, e-mail or IP addresses. SQL Server's own startup lines may include the task's **private IP**. If
  they do, tell a developer before the next run.
- **Time to Running.** From the moment the import is queued to the first stage ("Downloading the backup") should be well under the
  app's 15-minute limit for a task that is **Starting** (image pull of the app and the SQL Server images, then SQL Server's start
  and health check, which can take up to about 3 minutes by itself). Read it from ECS (the task's *Created* and *Started* times)
  and the job's history.
- **`/backup` ownership.** The import must reach **Restoring the backup** and pass it. If it fails there with a "permission
  denied" or "operating system error 5", the shared volume's ownership is wrong (the importer writes as root, SQL Server reads as
  uid 10001): tell a developer.
- **The 60 GB disk.** It holds the two images, the downloaded backup (up to 15 GB), the restored 4CSQL database and, for a check,
  the check database. For MEG that is about 2.6 GB of backup, 2.6 GB restored and about 1 GB checked: far below 60 GB. Only a
  backup near the 15 GB limit makes this tight.
- **Another client keeps working.** Open the app in another browser during the MEG import and save a work order. It should not
  feel slower.

If a check or import fails, the job's error is on the client's page; the CloudWatch streams say which stage.

## 4CSQL shadow sync (0.45.0)

From 0.45.0 the import machine can read a client's **live** 4CSQL database every night instead of a backup (see
[LEGACY_MIGRATION.md](LEGACY_MIGRATION.md)). It reads over a VPC peering between the app's network and the network of the
4CSQL database server, which is in the same AWS account and Region.

### The four variables

Set all four as repository variables (**Settings → Secrets and variables → Actions → Variables**), or none. With any of them
empty nothing about the network changes, which is the default.

| Variable | What it is |
|---|---|
| `CMMS_LEGACY_VPC_ID` | The 4CSQL server's VPC |
| `CMMS_LEGACY_VPC_CIDR` | That VPC's address range |
| `CMMS_LEGACY_ROUTE_TABLE_ID` | The route table of the subnet the server is in |
| `CMMS_LEGACY_SQL_SG_ID` | The server's security group |

When all four are set, the next deploy of the `cmms-app` stack creates four things (the stack's logical names in brackets):

1. A VPC peering connection named `cmms-legacy` between the app's VPC and the 4CSQL VPC (`LegacyPeering`). Both VPCs are in the
   same account and Region, so AWS accepts it at once, with no role and no step on the other side.
2. A route to the 4CSQL range through the peering, in the app's public route table (`LegacyRoute`). The import machine runs in
   the two public subnets, and both use that one table.
3. The route back, to the app's `10.60.0.0/16`, in the 4CSQL server's route table (`LegacyReturnRoute`).
4. One inbound rule on the 4CSQL server's security group: TCP 1433 from the import machine's security group only, described
   "CMX import machine (shadow sync)" (`LegacySqlIngress`). Nothing else is opened, and the import machine itself still takes no
   inbound connections.

Nothing on the 4CSQL server's operating system or database changes. The rule and the route are removed again if the variables
are cleared and the stack is deployed.

### Permissions for the saved links

A client's link details (server, port, database, login, password) are kept only in a Secrets Manager secret named
`cmms/legacy-link/<organization id>`, never in the database, a log or an e-mail. The template gives:

- the app (`TaskRole`): `secretsmanager:CreateSecret`, `PutSecretValue`, `DeleteSecret` and `DescribeSecret` on
  `cmms/legacy-link/*` in the app's account and Region. It saves, replaces and deletes a link's secret and never reads one;
- the import machine (`ImportTaskRole`): `secretsmanager:GetSecretValue` on the same names. It is the only reader.

The secrets use the account's default `aws/secretsmanager` key, so no key permission is needed.

### Values found on 8 December 2026

The 4CSQL Database Server is an EC2 instance in this account's default VPC in the app's Region:

| Variable | Value |
|---|---|
| `CMMS_LEGACY_VPC_ID` | `vpc-e19d0489` |
| `CMMS_LEGACY_VPC_CIDR` | `172.31.0.0/16` |
| `CMMS_LEGACY_ROUTE_TABLE_ID` | `rtb-153c767d` |
| `CMMS_LEGACY_SQL_SG_ID` | `sg-00441677c9abf2f78` |

Setting them is the owner's approved infrastructure change. They are already set in GitHub (never in code), so **the first
deploy after 0.45.0 is merged and released creates the peering, the two routes and the inbound rule**. These are new
network resources only; the app's service, the database and the other clients are not touched.

To check after that deploy: the peering shows **Active** under *VPC → Peering connections*, and a test of a client's link from
the console reaches the server. To undo, clear the four variables and deploy again.

## Maps (0.42.0)

Maps need a map background, set by two options of the app in `infra/aws/cmms.yml` (not stack parameters, not secrets):

| Option | Set to now | Meaning |
|---|---|---|
| `Maps__StyleUrl` | `https://tiles.openfreemap.org/styles/liberty` | The MapLibre style address. Blank = maps are not set up and every page keeps the earlier security policy. |
| `Maps__Hosts` | `https://tiles.openfreemap.org` | The `https://` origins (space-separated, no path, no wildcard) the pages may load the style, tiles and fonts from. They join the content security policy. |

- **A bad value stops startup.** If a host is not an `https://` origin, or the style address is not on one of the hosts, the app does not start and its log says so, so the deploy fails instead of users finding a broken map.
- To use another provider (MapTiler, a self-hosted style), change both values and deploy. No code changes, but **a `Maps__Hosts` change needs two cache
  steps**, because the map's worker is cached with the security policy it was first served with: after the deploy, invalidate
  `/tech/maplibre-gl-worker-*` in CloudFront (`aws cloudfront create-invalidation --distribution-id <id> --paths '/tech/maplibre-gl-worker-*'`; the worker
  is only built under `/tech/`), and ship the change with a release that bumps `MAP_CACHE` in `web/public/tech-sw.js`, since phones keep their copy of the
  worker until that name changes ([MAPS.md](MAPS.md#the-map-background-and-its-options)).
- **CloudFront.** The map's worker is built with a content hash in its name under `/tech/` (not `/assets/`). `cmms.yml` has a cache behaviour `/tech/maplibre-gl-worker-*` (CachingOptimized, compressed) so it is cached like the assets. The glyph files under `/map-glyphs/*` keep the default behaviour.
- **Migration.** `Maps0420` is additive and runs on start; existing organizations get maps **off**. Turning them on is each organization's choice ([MAPS.md](MAPS.md)).
- The Android app needs a new version for GPS only.

## Sending e-mail

CMX e-mails requesters, technicians, approvers and suppliers through **Amazon SES**. The app's role is allowed to
send, so no password is stored. Mail comes from your own domain; AWS has to know the domain is yours, and new AWS
accounts may only send to addresses verified one by one (the SES *sandbox*) until you ask for normal sending.

1. In GitHub → **Settings → Secrets and variables → Actions → Variables**, add `CMMS_MAIL_DOMAIN` (e.g. `example.com`)
   and `CMMS_MAIL_FROM_ADDRESS` (e.g. `notifications@example.com`).
2. Deploy: push `main`, or re-run **Deploy to AWS** from the Actions tab.
3. CloudFormation → stack **`cmms-app`** → **Outputs**: `MailDkimRecord1`, `MailDkimRecord2` and `MailDkimRecord3`
   each read `<name> CNAME <value>`. Add the three CNAME records at your DNS host.
4. Wait until **SES → Identities** shows the domain as *Verified* (usually minutes, up to 72 hours).
5. **SES → Account dashboard → Request production access**: mail type *Transactional*, your web address, and a line such
   as "maintenance notifications to our own staff and suppliers; no marketing". AWS usually answers within a day. Until
   then, verify a few test addresses under **SES → Identities → Create identity → Email address** and send only to
   those.
6. **Decide which organizations may send.** While sign-up is open (`CMMS_ALLOW_REGISTRATION` is `true`), anyone could
   create an organization and send mail from your domain, so e-mail works only for organizations listed in
   `CMMS_MAIL_ALLOWED_ORGS` (their short names, shown on **Settings → Notifications** when not yet allowed), then
   deploy again. With sign-up closed (the default), **clear the variable or set it to `*`**: a list of names would leave the
   organizations created in the console without ordinary notification e-mails (invitations, password resets and subscription
   reminders are system e-mails and still go out). `*` allows every organization; use it only with sign-up closed.
7. In CMX, each organization's administrator opens **Settings → Notifications**, sends a test e-mail and switches
   e-mail on. Every organization starts with e-mail **off**.

The **E-mail log** on that page shows each message and, for failures, the reason (SES's message, e.g. an address not
verified while in the sandbox). Failed messages are retried after 1, 5, 30 and 120 minutes.

## Push notifications

From 0.11.0 the Android app can show a notification when a job is assigned to the technician or their request is
approved; tapping a job notification opens the job and tapping a "Request approved" one opens the request in the web
page. Sent and failed notification records are deleted after 30 days; a phone Firebase reports as unreachable (removed app,
invalid token, another project's token) is forgotten and not retried. It needs a Firebase project (free) and the 0.11.0 app or later. Releases build the
app with the project's app file (`google-services.json`); the server needs the project's **service account key** to
send.

1. In the Firebase console → **Project settings → Service accounts → Generate new private key**. A key file
   (`.json`) downloads. Keep it private: it lets anyone send notifications as your project.
2. AWS console, in the app's region → **Secrets Manager → Store a new secret** → *Other type of secret* → **Plaintext**
   tab: paste the whole contents of the key file. Name it, e.g. `cmms/push-key`, and store it.
3. Open the secret and copy its **Secret ARN** (the full one, ending in six random characters).
4. In GitHub → **Settings → Secrets and variables → Actions → Variables**, add `CMMS_PUSH_SECRET_ARN` with that ARN.
5. Deploy: push `main`, or re-run **Deploy to AWS** from the Actions tab.

The app reads the key from the secret when it starts; it never appears in GitHub, the logs or the stack's settings. To
change the key, store a new value in the same secret and restart the service (ECS → cluster → service → *Update* →
*Force new deployment*). With the variable empty, nothing is sent and nothing waits to be sent. The phone asks once for
permission to show notifications; a phone that refused gets none.

Uploads from the phone (videos and documents) can be up to 50 MB. CloudFront and the load balancer accept that; if you
put another proxy in front of the app, let it pass request bodies of 52 MB.

## Day-to-day operations

- **Logs** (kept 90 days): CloudWatch → Log groups → `/ecs/cmms-app` (or ECS → Clusters → the cluster whose name starts with `cmms-app` → its service → *Logs*).
- **Health**: `https://<address>/api/health` returns the deployed commit, e.g. `{"status":"ok","version":"8c761a6…"}`.
- **API reference**: `https://<address>/api/docs`.
- **Database backups**: RDS keeps 35 days of point-in-time restore (RDS → Databases → the database whose name starts with
  `cmms-app` → Actions → Restore to point in time), daily and monthly snapshots are also copied to Ireland, and a weekly `.bak`
  export is kept 90 days. Every way to restore is in [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#4-restore). The database
  login is in Secrets Manager (stack output `DatabaseSecretArn`).
- **Alarms** arrive at `CMMS_ALERT_EMAIL`; what each one means and what to do is in
  [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#3-alarms-and-e-mails).
- **Deleted attachments** stay recoverable for 90 days (and a copy of every file is kept in Ireland, where replaced versions
  are kept a year). In S3, open the bucket
  from the stack output `FilesBucketName` and turn on **Show versions**.
- **Own domain** (e.g. `cmms.example.com`):
  1. In **ACM, region us-east-1** (CloudFront only uses certificates from there), request a public certificate for the
     name with DNS validation, add the validation CNAME it shows at your DNS host, and wait until it is *Issued*.
  2. At your DNS host, add a CNAME for the name pointing at the `dxxxxxxxx.cloudfront.net` address (stack output
     `DistributionDomain`).
  3. Set the repository variables `CMMS_DOMAIN` and `CMMS_DOMAIN_CERTIFICATE_ARN`, then deploy. E-mail links and new QR
     labels use the new address; the `dxxxxxxxx.cloudfront.net` address keeps working, so old labels still open.
  4. The Android app opens a fixed address (`mobile/capacitor.config.ts`, `mobile/www/*.html`): change it and release a
     new version. Sign-ins and offline data on a phone belong to one address, so technicians send their waiting changes
     before updating and sign in once more after.
  5. **Keeping an earlier address** after a move (e.g. `cmx.cworks.com.eg` after the move to `cmx.works` in 0.46.2), so labels,
     bookmarks and older Android apps that use it still open: keep its DNS CNAME to the `dxxxxxxxx.cloudfront.net` address,
     use a certificate that covers **both** names as `CMMS_DOMAIN_CERTIFICATE_ARN`, set `CMMS_EXTRA_DOMAINS` to the earlier
     name, then deploy. Set both variables before the deploy: CloudFront refuses an address its certificate doesn't cover, and
     the stack update then rolls back. The earlier address serves the app as it is, without a redirect; e-mail links, new
     QR labels and passkeys keep using `CMMS_DOMAIN`, passkeys are offered only there, and a person signs in separately on each
     address.
- **Roll back**: re-run an earlier successful run of *Deploy to AWS* from the Actions tab. Each image is tagged with its
  commit. If a newer version changed the database, restore the database to a point before that deployment too.

## Remove everything

1. If GuardDuty runtime monitoring of the app task is on, turn it off first (GuardDuty console, *Runtime monitoring*, ECS Fargate
   agent management). GuardDuty adds a network endpoint to the VPC, and it would block the VPC from being deleted.
2. CloudFormation → delete the stack **`cmms-app`** (10–20 minutes). RDS keeps a final snapshot of the database, and
   the S3 buckets with attachments, database exports and 4CSQL imports (the last empties itself in 7 days), the backup vault with its snapshots, and the native-backup option group
   are kept on purpose. Delete them by hand if you don't need them.
3. CloudFormation (N. Virginia) → delete **`cmms-edge`**. CloudFormation (Ireland) → delete **`cmms-dr`** only if you
   no longer want the locked copies (as the administrator; the pipeline cannot): it keeps its vault, key and buckets anyway, and
   the locks mean only a console administrator can remove them (see *Lifting the lock* in [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#6-lifting-the-lock)).
4. CloudFormation → delete the stack **`cmms-github`**. This removes the image repository and the GitHub roles. The CloudTrail
   bucket `cmms-trail-<account>` stays (it holds the logs); running `setup.sh` again later in the account needs it removed or
   needs a trail created by hand (see *When a deploy fails* in [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#7-when-a-deploy-fails)).
5. In GitHub, delete the repository variables. The *Deploy to AWS* workflow then switches itself off again.

## Troubleshooting

| Symptom | Fix |
|---|---|
| Setup: `CAPABILITY_NAMED_IAM` or access denied | Run CloudShell as a user with administrator access to the account. |
| Deploy: *"Not authorized to perform sts:AssumeRoleWithWebIdentity"* | The workflow ran from a branch other than `main`, or the repository was renamed, or `AWS_REGION` doesn't match the region where you ran the setup. GitHub now puts the owner's and repository's numeric ids in its token (`repo:owner@123/name@456:ref:refs/heads/main`); `setup.sh` looks them up on api.github.com, so a stack created by an older `setup.sh`, or for a private repository it could not look up, accepts only the name-only form. Re-run the current `setup.sh` (with `REPO=owner/name` if renamed). CloudTrail → Event history → `AssumeRoleWithWebIdentity` shows the subject GitHub sent. |
| Deploy fails with *"The maximum number of VPCs has been reached"* | AWS allows 5 VPCs per region by default. Ask for more in **Service Quotas**, or use another region. |
| The first deployment failed | The run's *Show why the deployment failed* step lists the reason. Fix it, then run the workflow again; it removes the failed attempt by itself before retrying. |
| Deploy stops at once with *"Re-run deploy/aws/setup.sh in CloudShell"* | After 0.29.0 the setup has to be run once more (*Upgrading to 0.29.0* above): the workflow needs the recovery stack `cmms-dr` that `setup.sh` creates. Run it, then re-run the workflow. |
| Deploy warns *"infra/aws/dr.yml differs from the deployed recovery stack"* | The recovery stack is only ever deployed by `setup.sh`. Re-run it in CloudShell to apply the change (the deploy itself went on). |
| Deploy stops with *"Set the repository variable CMMS_ALERT_EMAIL"* | Add the variable (the address that gets alarms), then re-run. |
| A stack is *stuck in UPDATE_ROLLBACK_FAILED* | See *When a deploy fails* in [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#7-when-a-deploy-fails). |
| A 4CSQL check or import fails with *"The import machine didn't start. Try again."* | The task was not Running within 15 minutes. In ECS (the cluster's *Tasks*, stopped tasks) read why it stopped: an image that could not be pulled (the task needs its public IP), a secret it could not read, or no capacity. Fix it and run the check again. |
| A 4CSQL job fails with *"The import machine stopped answering."* | Its task died or lost the database for 10 minutes. Whatever was saved stays; run the import again to finish it. |
| *"did not report version … within 15 minutes"* | The app failed to start. Look at the newest stream in the CloudWatch log group `/ecs/cmms-app`; the first lines show why. |

## Before going into production

This setup is designed for evaluation and early customers. Before it holds production data for many customers, plan:

- **Database edition**: Express is limited to 10 GB and one instance. Move to SQL Server Standard with Multi-AZ by restoring
  a snapshot into a new instance.
- **Private networking**: from 0.29.0 the load balancer is internal and only CloudFront's VPC origin reaches it. The app task
  itself still runs in a public subnet (it calls Anthropic, Firebase and SES); moving it to private subnets needs a NAT gateway.
- **Firewall and domain**: from 0.29.0 AWS WAF sits on the CloudFront distribution (start in `count`, then `block`). Add your
  own domain and certificate if you have not.
- **Database certificate**: add the RDS certificate bundle to the image and validate the server certificate
  (`TrustServerCertificate=False`). Today the connection is encrypted but stays inside the VPC unvalidated.
- **Scale-out**: the app runs one task, because the PM scheduler and start-up migrations assume a single instance.
  Running more tasks first needs a distributed lock for the scheduler.
- **Monitoring**: from 0.29.0 alarms cover 5xx errors, app down, database CPU, storage and size, failed sign-ins, backups and
  restore tests. From 0.29.1 the failed sign-ins alarm also counts the attempts the app turns away (`SignInRefused`), so a
  sustained attack keeps it on, and `cmms-cloudfront-errors` (N. Virginia) watches CloudFront's own 5xx rate. That alarm needs the
  distribution's id, which the workflow reads from the app stack's `DistributionId` output before it deploys `cmms-edge`; the
  first deploy of 0.29.1 adds the output and the next deploy creates the alarm (a first-ever deploy has no distribution, so the
  alarm is skipped). Nothing to re-run in `setup.sh`. Response time is not alarmed.
- **Separate environments**: a staging stack that deploys first, with production promoted by approval.
