# RWS App Store Manager - v18.20.212

Three builds ship from this one release (identical feature set, distinct
version numbers so the App Store never sees a collision):

| Build | Version number | Min studio | Max studio | Checksum (SHA-256) |
|-------|----------------|------------|------------|--------------------|
| Studio 2022 | `17.20.212.0` | `17.0` | `17.9` | `0dbe6f08ad900f95f363a87cbaa7685a4744be32ac887078bdf0e09537062af3` |
| Studio 2024 | `18.20.212.0` | `18.0` | `18.9` | `f42f74b68852a29d328fe73ac1fb3ccbba4c5fa254423122f8a39a495339e36a` |
| Studio 2026 | `19.20.212.0` | `19.0` | `19.9` | `8a7ea15ef6e2be60531c04c2eb22609322023033cc9cbfb37264f2bc6a4c1ac5` |

---

## Changelog

Paste everything between the two rules into the Changelog tab, as it is.

---

New:
- Browse EverTM: a spreadsheet-like window to search, filter, sort, edit and delete its translation units.
- Export EverTM to TMX can now filter by project, client, subject, document, user and dates
- Exported TMX files can have one code per language.
- A memory bank can be marked approved, and then Quick Add and Add segments write to a file for the open project instead.
- Prompt caching now works for Claude through a custom OpenAI-compatible provider, such as Cortecs.
- The EverTM Matches pane has a "?" that opens its Help page
- EverTM's window opens from the EverTM Matches pane: Options > EverTM window (import, export, rebuild).

Fixed: 8 fixes.

Full changelog: https://supervertaler.com/changelog/trados/#v18.20.212

Supervertaler missing after the update? See https://docs.supervertaler.com/trados/troubleshooting/#the-installer-finishes-but-the-plugin-never-appears

---
