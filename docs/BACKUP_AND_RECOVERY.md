# Backup and recovery

How GameDev Interview Assistant protects your data, how to back it up and restore it, and what happens after
a crash or a failed upgrade. Applies to 0.9.0-beta.1.

## What can be backed up

All of your data lives in one folder: `%LOCALAPPDATA%\GameDevInterviewAssistant\`, or `Data\` next to the app in
portable mode. See [Installation](INSTALLATION_GUIDE.md#option-1-portable-zip-available).

| Item | In a backup? |
|---|---|
| `sessions.db`: sessions, transcripts and corrections, suggestions, summaries, prompt profiles and versions, candidate and job profiles, knowledge collections and documents, terminology, mock interviews, preparation reports | Yes |
| `settings.json` | Yes. Restoring it is optional. |
| API keys (`secrets\`, Windows DPAPI) | **Never.** They are encrypted for this Windows account and cannot be used elsewhere. Re-enter them after restoring. |
| Log files | No |
| Raw audio | Never stored, so never backed up |

## Create a backup

**Privacy → Backup and restore**

1. Optionally enter a **password**. The backup is then encrypted, and a lost password cannot be recovered.
2. Click **Create backup…** and choose where to save the `.gdiabackup` file.

The app copies the live database with SQLite's online-backup API. This is consistent even while the app is in use,
and it is tested with the database in WAL mode. The backup records the following in a `manifest.json`:
- the format version;
- the app and database-schema versions;
- the creation time;
- a SHA-256 hash of every file.

With a password, the file is encrypted with AES-256-GCM in 1 MiB authenticated chunks, using a key derived with
PBKDF2-SHA256 (600,000 iterations, random salt). Tampering, truncation or a wrong password is detected and reported.
Nothing is ever uploaded.

## Validate a backup

**Validate backup…** checks a backup without changing anything:
- the file header and format version;
- decryption, if it has a password;
- every file's SHA-256 hash;
- SQLite `integrity_check` on the contained database;
- that the database schema is not newer than this app supports.

It then shows what the backup contains (counts of sessions, profiles and so on). Do this for backups you keep
long-term.

## Restore a backup

1. Stop any running session.
2. Enter the password if the backup has one. Tick **When restoring, also restore settings** if you want the old
   settings back.
3. Click **Restore backup…**. The backup is validated first, and you see a preview of its contents and a
   confirmation. **Restoring replaces all current data.**
4. Before replacing anything, the app writes a safety copy of your current data to
   `backups\pre-restore-<date>.gdiabackup` in the data folder.
5. The database is restored through the SQLite backup API, and the app restarts.

If a restore fails, your previous data is in the safety copy. The error message names the path. You can restore
that copy the same way. A backup from an **older** version is upgraded at the next start, with its own
pre-migration copy (see below). A backup from a **newer** version is refused.

## Automatic protection

| Situation | What the app does |
|---|---|
| Database upgrade at startup (new schema version) | Before migrating, writes `sessions.pre-v<N>-<timestamp>.bak` next to the database (SQLite backup API). Each migration runs in a transaction. A failed migration rolls back, and the app shows an error that says your data was **not deleted** and where the copy is. The app never deletes or recreates a database because a migration failed. |
| Crash or power loss during a session | At the next start, sessions without an end time are marked **Interrupted** and a message says how many. Transcript lines and completed suggestions saved before the crash are kept. **Recording is never resumed automatically.** You can review, export or delete interrupted sessions in Session History. |
| Stop pressed while lines are still being transcribed | Final lines that were already transcribed are written to the history, including ones still queued (fixed in 0.9.0-beta.1). |
| A second copy of the app is started | Refused with a message (one instance per Windows user), so two copies never share and recover the same database. |
| Settings writes | Debounced (about 400 ms), written to a temporary file and moved into place, and flushed on exit. |
| Busy database | WAL journal mode. Statements that find the database locked are retried by Microsoft.Data.Sqlite for up to its 30-second command timeout. |
| Integrity | **Diagnostics → Check database integrity** runs SQLite `integrity_check` and lists table sizes. |

## Deleting data

**Privacy** has **Delete all sessions…**, **Delete profiles & knowledge data…**, **Clear diagnostic logs**,
**Clear temporary files** and **Delete stored API keys…**. Deletions compact the database (`VACUUM`), so deleted
text is not left in free pages. No software can guarantee forensic erasure: copies may remain on SSDs (wear
levelling), in Windows File History, in cloud-synced folders or in your own backups. Uninstalling the app asks
whether to delete the data folder; the default is to keep it.

## Moving to another PC

1. On the old PC, **Create backup…** (a password is recommended if the file travels).
2. Install the app on the new PC, then **Restore backup…** with **also restore settings** ticked.
3. Re-enter API keys on **AI Providers** and **Transcription**.

Related: [Privacy and security](PRIVACY_AND_SECURITY.md) · [Troubleshooting](TROUBLESHOOTING.md)
