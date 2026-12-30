# Journal

A private, self-hosted journal you run with Docker. Each day is one card in an
endless feed: pick a day, write with simple formatting (bold, italic, underline,
headings, lists, checklists, quotes, links) and it saves itself as you type.
Entries are stored as Markdown, so they stay portable.

- **Private by design.** Everything a person writes is encrypted in the database
  with a key of their own (see [Encryption](#encryption)). Server backups are
  encrypted again.
- **Signs in with passkeys**, or a username and password plus an authenticator
  app (TOTP). Recovery codes cover a lost device. Optionally, single sign-on
  through an OpenID Connect provider such as [Authelia](#single-sign-on-authelia).
- **Works on phones, tablets and computers.** On an iPhone or iPad, add it to
  the home screen (Safari → Share → Add to Home Screen) and it opens like an
  app: full screen, with its own icon, and a clear message when your server
  can't be reached. No App Store needed.
- **Offline writing.** Writing that can't reach the server yet (a dropped
  connection, a closed tab) is kept on the device, sealed with a key only the
  server can open, and saved once it's back, never over a newer version. If
  the app opens without a connection, you can still write a new entry.
- **Export and import** as Word (.docx), Markdown, plain text, a zip of one
  Markdown file per day (works with Obsidian), or JSON. Every export can be
  imported back. A day has one entry, and entries can
  also cover a range of days (a trip, a busy week) or just a month or a year
  (with a title), for memories without an exact day; imports read date ranges
  as range entries and mark headings with only part of a date for review. Templates show the structure imports read, every entry can be
  reviewed and edited before it's saved (empty entries, repeats and entries
  already in the journal are left out for you), and (with AI on) the AI can find the
  days in a loosely structured document without changing its text.
- **Photos.** Add photos to any entry; they show as a gallery below the text.
  They're made small in the browser first (at most 1600 px, about 300 KB),
  which also removes where they were taken, and stored encrypted like
  everything else. Exports and imports keep them.
- **A calendar beside the journal** on large screens follows along as you
  scroll, highlighting the days on screen and marking the days, months and
  years you wrote about.
- **Search** by words, "exact phrases", `-excluded` words, `*`/`?` wildcards,
  `#tags`, date ranges, stars and ratings, and save searches to run again. Or
  jump to any day from the calendar.
- **Several journals.** Keep journals like Travel or Work side by side, each
  in its own color; an entry can be in any number of them (by hashtag, below), and the journal
  shows all of them or one at a time. New entries can go into a default
  journal, a journal can be private (hidden until you confirm it's you), and
  a journal can email you when you haven't written in it for a while.
- **One entry, several journals.** Put a journal's hashtag, like `#Work`, on
  a line of its own and what's below it goes in that journal. Days that
  already have separate entries can be combined into one, with a preview and
  an undo (Settings → Journals).
- **Favorites and filters.** Star entries, filter the journal to starred
  entries, several tags, or just days or range, month and year entries.
- **Blurring.** Blur a passage or a whole entry so it can't be read at a
  glance; showing it again needs your passkey or password, for 30 minutes.
  With AI on, the AI can suggest parts about health, intimacy, mental health
  or other private matters to blur, and asks first.
- **Optional day ratings** from 1 to 5, encrypted like the writing, color the
  calendars.
- **Links between entries.** Write `[[2019-06-10]]` or `[[Moving house]]` to
  link to another entry; each entry shows the ones that mention it.
- **Trash.** Deleted entries can be restored for 30 days.
- **Optional AI** through any OpenAI-compatible server: a summary of each entry,
  one or two broad theme tags, a **People & places** page of who and where your journal
  mentions, and an **Ask** page for questions about your journal ("When did
  I start running?"), with answers that cite the days they came from. **Each
  person opts in or out in Settings at any time**, and can delete everything the
  AI made.
- **Optional email reminders.** If you haven't written about yesterday (or, if
  you prefer, about today by evening), an email arrives at the time you choose. Each person confirms their own address and
  can turn reminders off at any time, including from a link in every email.
- **Automatic server backups** every day at 2:00 am. The newest 7 are kept, and
  each one is verified before it counts.

## Running it

You need a server with Docker (with Compose and buildx) and git.

```bash
git clone https://github.com/thrawnis/journal.git journal && cd journal
cp .env.example .env
# Fill in .env, generating each secret with the command shown next to it there.
# ENCRYPTION_KEY must be exactly 32 bytes:  openssl rand -base64 32
nano .env
./rebuild.sh
```

Open `http://<server>:3014` and create your account. The first account can
always be created. After that `REGISTRATION_MODE` decides (`first-only` by
default, so the journal stays yours alone).

**Use HTTPS.** Put the app behind a reverse proxy that provides HTTPS, such as
Nginx Proxy Manager, Caddy, Traefik or a Cloudflare Tunnel, and point it at port
3014. Then set `APP_ORIGINS` in `.env` to the address people open, exactly as
the browser shows it (for example `https://journal.example.com`), and run
`./rebuild.sh`.

### Passkeys behind a proxy

Browsers only allow passkeys over HTTPS (or on `localhost`), and the server only
accepts them at the addresses in `APP_ORIGINS`. If passkeys can't be created or
used, the sign-in page and Settings say why, naming the address to add.

- **Nginx Proxy Manager:** add a Proxy Host for your domain, forwarding to
  `http://<docker host>:3014`, with an SSL certificate and "Force SSL" on. Set
  `APP_ORIGINS=https://<that domain>`.
- **Cloudflare Tunnel:** add a public hostname whose service is
  `http://<docker host>:3014` (or `http://frontend:80` if cloudflared runs on
  the same Docker network). Set `APP_ORIGINS=https://<that hostname>`.
- **Both, or several addresses:** list each one, comma-separated:
  `APP_ORIGINS=https://journal.example.com,https://journal.example.net`. Each
  address is a separate site to passkeys, so a passkey made at one works only
  at that one; add a passkey at each (Settings → Security) or use the
  authenticator app. Addresses under one domain can share passkeys with
  `PASSKEY_RP_ID=example.com`.
- A plain `http://` LAN address (like `http://192.168.1.20:3014`) can't use
  passkeys. Sign in there with your password and authenticator app.

`./rebuild.sh` warns when `APP_ORIGINS` has no `https://` address.

### Single sign-on (Authelia)

The journal can sign people in through an OpenID Connect provider such as
Authelia. It's off until `OIDC_ISSUER` is set, and it adds to the usual sign-in
methods rather than replacing them.

1. In Authelia's configuration, add a client. Generate the secret with
   `docker run --rm authelia/authelia:latest authelia crypto hash generate pbkdf2 --random --random.length 72 --random.charset rfc3986`:
   Authelia keeps the digest, and `.env` gets the plain secret it prints.

   ```yaml
   identity_providers:
     oidc:
       clients:
         - client_id: 'journal'
           client_name: 'Journal'
           client_secret: '$pbkdf2-sha512$310000$...'   # the digest
           public: false
           authorization_policy: 'two_factor'
           require_pkce: true
           pkce_challenge_method: 'S256'
           redirect_uris:
             # Each address in APP_ORIGINS, followed by /api/auth/sso/callback
             - 'https://journal.example.com/api/auth/sso/callback'
           scopes: ['openid', 'profile', 'email']
           response_types: ['code']
           grant_types: ['authorization_code']
           token_endpoint_auth_method: 'client_secret_basic'
   ```

2. In `.env`:

   ```bash
   OIDC_ISSUER=https://auth.example.com     # Authelia's address, exactly as it names itself
   OIDC_CLIENT_ID=journal
   OIDC_CLIENT_SECRET=<the plain secret>
   OIDC_NAME=Authelia                       # what the app calls it, in Settings and messages
   OIDC_REQUIRE_MFA=true
   ```

3. `./rebuild.sh`, then sign in as usual and open **Settings → Security →
   Single sign-on → Connect Authelia**. From then on, **SSO** on
   the login page signs you straight in.

How it works:

- **Accounts are connected by hand, never matched.** A journal account is used
  only after its owner connects an Authelia account to it, under Settings →
  Security or when asked after logging in. The journal never matches accounts
  by email or username, and never creates one by itself.
- **The first time someone chooses SSO** with an Authelia account that isn't
  connected, the journal asks: log in to an existing journal account, or
  create a new one (only offered while `REGISTRATION_MODE` allows it; it's a
  full account with its own password and second step). Once they're in, it
  asks whether to connect the two.
- **Authelia's second step counts.** Signing in through Authelia skips the
  journal's own passkey or code step, so with `OIDC_REQUIRE_MFA=true` (the
  default) the journal refuses a sign-in unless Authelia says it checked a
  second factor (the ID token's `amr` claim). Keep `authorization_policy:
  two_factor` on the client.
- **Passwords, passkeys and the authenticator app still work**, and are still
  used to confirm it's you before sensitive changes.
- The journal uses the authorization code flow with PKCE, checks the ID
  token's signature, issuer, audience, expiry and nonce, and keeps only the
  provider's account id (plus the username, encrypted) for each connection.
  If a sign-in fails, the sign-in page says why, such as an address missing from
  `APP_ORIGINS` or from the client's `redirect_uris`.

### Updating

```bash
./rebuild.sh
```

What rebuild.sh does:

- It resets the folder to the latest `main` from GitHub. Local changes are
  discarded; `.env` and `data/` are kept.
- It rebuilds and restarts only if the running containers weren't built from
  that commit. `--force` rebuilds anyway.
- Before restarting, it waits up to 15 minutes for an import or AI work to
  finish. `--ignore-busy` skips the wait.
- `--pull-base-images` also fetches updated base images (security patches).
- It prints exactly one `##DEPLOY_STATUS:UPDATED##` or
  `##DEPLOY_STATUS:NO_CHANGE##` line, for deployment tools.

## Encryption

| What | Protected by |
|---|---|
| Entry text, earlier versions, tag names, AI summaries, AI search data, rejected-tag lists | The person's own data key (AES-256-GCM) |
| Each person's data key; authenticator secrets; the app's internal sign-in keys | The server master key, `ENCRYPTION_KEY` |
| Reminder email address | The person's own data key |
| Passwords, recovery codes, session tokens, email confirmation codes | One-way hashes |
| Server backups | `BACKUP_PASSPHRASE` (GnuPG AES-256), on top of the above |

- A copy of the database or a backup reveals no journal text without
  `ENCRYPTION_KEY`. One person's key opens nothing of anyone else's.
- Every encrypted value is tied to its purpose, so it can't be moved into
  another field.
- Dates, word counts and timestamps are not encrypted, because the feed and the
  calendar need them. Search decrypts in memory.

**Trade-off:** the server holds `ENCRYPTION_KEY`, so it can decrypt journals
while it runs. That is how search, export and AI work. This protects journals
from stolen disks, database copies and backups; it doesn't protect them from
someone who controls the running server. When AI is on for a person, that
person's text is sent to the AI server you configure. Use one you trust, or run
the bundled Ollama.

The browser keeps no journal text: sign-in tokens live in memory only, and the
Ask conversation disappears when the tab closes. Remote images in entries are
never loaded (they could reveal that you opened the entry).

### Keep these safe

Without `ENCRYPTION_KEY`, journals can't be read, by anyone, ever. Without
`BACKUP_PASSPHRASE`, backups can't be opened. Keep a copy of `.env` in a
password manager or somewhere offline, **not next to the backups**.

### Rotating the master key

1. Move the current key to `ENCRYPTION_KEY_PREVIOUS`, and put a new one
   (`openssl rand -base64 32`) in `ENCRYPTION_KEY`.
2. Run `./rebuild.sh --force`. On startup every account key and secret is
   re-wrapped with the new key; the logs say when it's done.
3. Blank `ENCRYPTION_KEY_PREVIOUS` and run `./rebuild.sh --force` again.

Backups taken before the rotation still need the **old** key to restore.

## Backups

Server backups live in `data/backups/`. The `db-backup` container takes them:

- every day at `BACKUP_TIME` (02:00) in `BACKUP_TZ`;
- keeping the newest `BACKUP_KEEP` (7);
- and right away when it starts, if the newest backup is more than a day old
  (for example, the server was off at 2:00).

Each backup is a `pg_dump`, encrypted with `BACKUP_PASSPHRASE`. It is decrypted
and checked before it replaces anything. With no passphrase set, no backup is
taken; it is never written unencrypted.

```bash
docker compose exec db-backup backup-now          # take one now
docker compose logs db-backup                     # see what happened
cat data/backups/last-backup.json                 # the last good backup
```

Set `BACKUP_ALERT_EMAIL` (with the SMTP settings) to be emailed if a backup
fails or none has finished for over a day, and again once backups work. The
backup container reports each attempt in `data/backup-status/`, which the app
reads.

Copy `data/backups/` somewhere off the server too, for example with a nightly
rsync or rclone.

**Restoring** replaces everything in the database:

```bash
docker compose stop api
docker compose run --rm db-backup restore                                   # list backups
docker compose run --rm db-backup restore journal-2026-12-02_0200.dump.gpg  # type RESTORE to confirm
docker compose start api
```

The api must run with the `ENCRYPTION_KEY` it had when the backup was taken.

Each person can also export their own journal under **Settings → Export & import**.

## AI

Set these in `.env`:

- `AI_BASE_URL`, the base of any OpenAI-compatible API, such as
  `https://api.openai.com/v1`, `https://openrouter.ai/api/v1`, an LM Studio or
  vLLM server, or the bundled Ollama;
- `AI_MODEL`, and `AI_API_KEY` if the server needs one.

`AI_EMBEDDING_MODEL` (for example `nomic-embed-text` or
`text-embedding-3-small`) is optional; with it, Ask also finds entries by
meaning, not just by words.

For the bundled Ollama, set `AI_BASE_URL=http://ollama:11434/v1` plus the model
names. rebuild.sh then starts the container and downloads the models.

### How Ask reads your journal

Ask works in steps. First the AI is told what the journal holds (how many
entries in which years, and tag names, never any text) and replies with what it
needs: the best matches for a specific question, or every entry in a period
for overviews, counts and trends, plus dates, keywords and tags. The app
gathers exactly that. If it doesn't fit in one request, the AI reads it in
parts and takes notes, then answers from the notes and from exact counts the
app works out itself. Under each answer, a line says how much was read.

How much fits in one request depends on the model's context size, which the app
asks Ollama (or llama.cpp) for. **Ollama's default is only 4,096 tokens**,
which means many small parts and slower answers. For better answers, give it
more if your hardware allows, for example `OLLAMA_CONTEXT_LENGTH=16384` (or
32768) in Ollama's environment, or `PARAMETER num_ctx 16384` in a Modelfile.
For a cloud service, where the size can't be asked, set `AI_MAX_CONTEXT_CHARS`
(about 3.5 characters a token, roughly half the context: for example `200000`
for a 128k-token model). If a request still turns out too long, Ask retries
in smaller parts on its own.

### Voice notes and dictation

Anyone can record voice notes on an entry (kept encrypted, like photos). To turn
speech into text (a voice note's words, and the editor's microphone), set
`AI_TRANSCRIBE_MODEL` to an OpenAI-compatible `/audio/transcriptions` model:
`whisper-1` on OpenAI, or a local Whisper server such as
[Speaches](https://github.com/speaches-ai/speaches) or LocalAI. Ollama can't
transcribe, so give the transcription server's own address and key with
`AI_TRANSCRIBE_BASE_URL` and `AI_TRANSCRIBE_API_KEY` if it isn't
`AI_BASE_URL`. Like all AI, it's used only for people who turned AI on;
recordings sent for text aren't kept by the app. Without it, the editor's
microphone uses the browser's own speech recognition where there is one, after
telling the person that their browser may send what they say to its maker.

AI is off for each person until they turn it on in **Settings → AI**. There they
can choose summaries, automatic tags and Ask separately, and delete all AI data.
Tags the AI suggested and the person removed are never suggested again.

## Email reminders

These need an email (SMTP) server. Set them up in `.env`:

- `SMTP_HOST` and `SMTP_FROM`, plus usually `SMTP_USERNAME` and `SMTP_PASSWORD`.
  `SMTP_SECURITY` is `starttls` (port 587) by default, or `ssl` (465).
- Any provider works: for example Gmail with an app password, Fastmail,
  Mailgun, SendGrid, Postmark, or your own mail server.
- `SMTP_ALLOW_INVALID_CERT=true` is only for a home mail server with a
  self-signed certificate.
- Links in emails use `APP_URL`, or the first `APP_ORIGINS` address if that's
  blank.

Then run `./rebuild.sh`.

How it works for each person, in **Settings → Reminders**:

1. They enter their address, and get a 6-digit code by email to confirm it.
2. Reminders turn on once it's confirmed. They pick the time, to the minute;
   the default is 9 am, in the time zone under Settings → Profile.
3. At that time (within 5 minutes), if yesterday has no writing, one email is sent. It is sent
   once per day, and only for days after the account was created. People who'd rather be
   reminded the same day choose "Remind me about: the same day": then the email comes at
   that time if today has no writing yet (pick an evening time for this).

More details:

- If the server was off at that hour, the email goes out when it comes back
  that day.
- If sending fails, it's retried every 30 minutes, and the person sees a note
  in Settings.
- Emails never contain journal text: only the date and a link to write about
  it.
- Every email has a link to turn reminders off without signing in. It also
  works with mail apps' own "Unsubscribe" button.
- "Send a test email" checks that the settings work.

If email isn't configured, the Reminders section says so and nothing is sent.

## Server admin commands

The first account is the admin. Its account menu has an **Admin** page with
the accounts (names only, nothing about how anyone uses theirs), backup status,
email and AI checks, who can make accounts, and buttons to unlock an account
or reset its second step or password. The same commands work on the server:

```bash
docker compose exec api dotnet Journal.Api.dll users                     # list accounts
docker compose exec api dotnet Journal.Api.dll reset-mfa <username>      # lost passkey and authenticator
docker compose exec api dotnet Journal.Api.dll reset-password <username> # prints a temporary password
docker compose exec api dotnet Journal.Api.dll unlock <username>         # after too many wrong passwords
```

## Development

- Backend: ASP.NET Core 8, EF Core and PostgreSQL 16, in `backend/`.
  - `dotnet run` (needs Postgres; see `appsettings.Development.json`).
  - Tests: `cd backend.Tests && dotnet test` (the integration tests need Docker).
- Frontend: React 19, TypeScript, Vite and TipTap, in `frontend/`.
  - `npm ci`, then `npm run dev` (http://localhost:3000, with /api proxied to :5000).
  - `npm test`, `npm run lint`, `npm run build`.

See `CLAUDE.md` for the architecture and the rules the code keeps, and
`REQUIREMENTS.md` for what the app must do.
