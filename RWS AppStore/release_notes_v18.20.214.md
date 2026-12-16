# RWS App Store Manager - v18.20.214

Three builds ship from this one release (identical feature set, distinct
version numbers so the App Store never sees a collision):

| Build | Version number | Min studio | Max studio | Checksum (SHA-256) |
|-------|----------------|------------|------------|--------------------|
| Studio 2022 | `17.20.214.0` | `17.0` | `17.9` | `d7f7478bc141840e050e32a68024c3c950cff56dcdc7571d7eb122c47b24515c` |
| Studio 2024 | `18.20.214.0` | `18.0` | `18.9` | `64d133de86a3f6d5ab61012ad98e7acf5a8ad672aa185086bdfbd578f64ac32f` |
| Studio 2026 | `19.20.214.0` | `19.0` | `19.9` | `e9b34fb626dba04208f498788924ec2e8ecdb337d1f1d9ee42862ae61c5cb277` |

---

## Changelog

Paste everything between the two rules into the Changelog tab, as it is.

---

New:
- Project instructions: a file in the Studio project folder that every AI task in the project follows, above the memory bank.
- Revise and Proofread now tell the AI where each translation came from, and can send it the translation memory's matches.
- The MCP batch tools `export_target`, `analyze_files`, `pretranslate` and `update_tm` can name the project to run on.

Changed:
- Clipboard Mode now copies the memory bank with every request, as a run sends it.
- Revise works in Clipboard Mode in a document merged from several files.
- Clipboard Mode's TM search can be stopped.
- A request that already holds the whole document no longer sends it a second time.
- Headings in prompts now sit under the section they belong to.
- Clipboard Mode replies are shorter, most of all for long sentences.

Fixed: 7 fixes.

Full changelog: https://supervertaler.com/changelog/trados/#v18.20.214

Supervertaler missing after the update? See https://docs.supervertaler.com/trados/troubleshooting/#the-installer-finishes-but-the-plugin-never-appears

---
